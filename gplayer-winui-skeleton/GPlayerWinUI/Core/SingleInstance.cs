using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace MuseVideoPlayer;

/// <summary>单实例：命名 Mutex 判定首实例，命名管道把第二进程的
/// 命令行文件路径传给首实例并激活其窗口（协议与校验见 IpcProtocol）。
/// 管道按当前用户 SID 命名且 ACL 只允许当前用户读写，
/// 接收内容仍按不可信输入校验（本地路径/存在/扩展名/数量上限）。</summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\MuseVideoPlayer.SingleInstance.v1";

    private Mutex? _mutex;
    private CancellationTokenSource? _serverCts;

    public bool IsFirstInstance { get; private init; }

    private static string PipeName
    {
        get
        {
            // 管道名在整机命名空间内，按用户 SID 区分，避免多用户会话互相抢占
            string id;
            try { id = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName; }
            catch { id = Environment.UserName; }
            var safe = new string(id.Select(c =>
                char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
            return "MuseVideoPlayer.SingleInstance.v1." + safe;
        }
    }

    public static SingleInstance Acquire()
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                return new SingleInstance { IsFirstInstance = false };
            }
            return new SingleInstance { IsFirstInstance = true, _mutex = mutex };
        }
        catch (AbandonedMutexException)
        {
            // 上一实例异常退出未释放：所有权已转移到本进程，按首实例运行
            return new SingleInstance { IsFirstInstance = true };
        }
        catch
        {
            // Mutex 创建失败（极端环境）时宁可多开，也不阻止启动
            return new SingleInstance { IsFirstInstance = true };
        }
    }

    /// <summary>首实例启动管道服务：每收到一次连接，校验路径后回调
    /// （回调在后台线程，调用方负责切回 UI 线程）。空载荷=仅激活窗口。</summary>
    public void StartServer(Action<List<string>> onFiles)
    {
        _serverCts = new CancellationTokenSource();
        var token = _serverCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var server = CreateServerStream();
                    await server.WaitForConnectionAsync(token);
                    var payload = await ReadPayloadAsync(server, token);
                    // 校验在 IpcProtocol：只接受存在的本地媒体文件；
                    // 回调异常不退出服务循环（IPC 超时/异常保护）
                    try { onFiles(IpcProtocol.Decode(payload, File.Exists)); }
                    catch { /* UI 侧处理失败不拖垮管道服务 */ }
                }
                catch (OperationCanceledException) { break; }
                catch
                {
                    // 单次连接异常（对方断开/管道被占用等）不退出服务，
                    // 稍等重试，避免忙循环
                    try { await Task.Delay(200, token); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }, token);
    }

    private static NamedPipeServerStream CreateServerStream()
    {
        try
        {
            var security = new PipeSecurity();
            var user = WindowsIdentity.GetCurrent().User;
            if (user != null)
                security.AddAccessRule(new PipeAccessRule(
                    user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
            // .NET Core 起带 ACL 的创建走 NamedPipeServerStreamAcl
            return NamedPipeServerStreamAcl.Create(
                PipeName, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
                4096, 0, security);
        }
        catch
        {
            // ACL 设置失败时退回默认 ACL，协议校验仍在
            return new NamedPipeServerStream(
                PipeName, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }
    }

    private static async Task<string> ReadPayloadAsync(
        NamedPipeServerStream server, CancellationToken token)
    {
        // 读上限 + 超时：防止恶意/异常客户端无限灌数据或挂住服务循环
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var reader = new StreamReader(server, Encoding.UTF8,
            detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        var buffer = new char[IpcProtocol.MaxPayloadChars + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await reader.ReadAsync(
                buffer.AsMemory(total, buffer.Length - total), timeout.Token);
            if (read == 0) break;
            total += read;
        }
        // 超限载荷整体丢弃（Decode 对超限也返回空，双保险）
        return total > IpcProtocol.MaxPayloadChars
            ? "" : new string(buffer, 0, total);
    }

    /// <summary>第二实例：把文件路径发给首实例（无文件时发空载荷仅激活窗口）。
    /// 首实例可能刚创建 Mutex 还没开始监听，重试约 3 秒；最终失败也返回
    /// false，由调用方决定退出（保持单实例，不另开窗口）。</summary>
    // IPC 超时预算：连接单次 250ms、写入 2 秒、总预算约 4 秒，
    // 首实例卡死/管道被占时第二实例不无限等待
    internal const int IpcConnectTimeoutMs = 250;
    internal const int IpcWriteTimeoutMs = 2000;
    internal const int IpcTotalBudgetMs = 4000;

    public static bool SendToFirstInstance(IReadOnlyList<string> files)
    {
        var payload = Encoding.UTF8.GetBytes(IpcProtocol.Encode(files));
        var deadline = DateTime.UtcNow.AddMilliseconds(IpcTotalBudgetMs);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                client.Connect(timeout: IpcConnectTimeoutMs);
                if (payload.Length > 0)
                {
                    using var writeTimeout =
                        new CancellationTokenSource(IpcWriteTimeoutMs);
                    client.WriteAsync(payload, 0, payload.Length,
                        writeTimeout.Token).GetAwaiter().GetResult();
                    client.Flush();
                }
                return true;
            }
            catch
            {
                Thread.Sleep(200);
            }
        }
        return false;
    }

    public void Dispose()
    {
        _serverCts?.Cancel();
        _serverCts?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { /* 未持有时忽略 */ }
        _mutex?.Dispose();
    }
}
