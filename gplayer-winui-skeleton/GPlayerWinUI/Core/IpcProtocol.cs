using System.IO;

namespace MuseVideoPlayer;

/// <summary>单实例 IPC 协议（纯逻辑，可独立单测）。
/// 第二个进程把命令行文件路径经命名管道发给已运行实例：
/// 一行一个绝对路径（UTF-8，\n 分隔）。管道是本机任意进程可写的入口，
/// 接收端必须按不可信输入校验：只接受本地文件路径（拒绝 URL、UNC
/// 网络路径、相对路径）、文件须存在、扩展名须在可播放表内，
/// 并设数量/长度上限，超限整体丢弃而不是截断执行。</summary>
internal static class IpcProtocol
{
    public const int MaxFiles = 100;
    public const int MaxPathLength = 4096;
    public const int MaxPayloadChars = 256 * 1024;

    /// <summary>发送端编码：只编码已规范化的绝对路径，过滤空项。</summary>
    public static string Encode(IEnumerable<string> paths) =>
        string.Join("\n", paths.Where(p => !string.IsNullOrWhiteSpace(p)));

    /// <summary>接收端校验并解码。exists 注入便于单测（生产传 File.Exists）。
    /// 返回去重后（保留首次出现顺序）的合法本地媒体文件路径。</summary>
    public static List<string> Decode(string? payload, Func<string, bool> exists)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(payload)) return result;
        if (payload.Length > MaxPayloadChars) return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in payload.Split('\n'))
        {
            var path = rawLine.TrimEnd('\r').Trim();
            if (path.Length == 0) continue;
            if (!IsLocalMediaPath(path, exists)) continue;
            if (seen.Add(path)) result.Add(path);
            if (result.Count >= MaxFiles) break;
        }
        return result;
    }

    /// <summary>单条路径校验：本地绝对路径 + 存在 + 媒体扩展名。
    /// 拒绝 UNC（\\server\share）、URL（://）、相对路径与过长路径；
    /// 含换行/空字符的路径直接拒绝（防协议注入）。</summary>
    public static bool IsLocalMediaPath(string? path, Func<string, bool> exists)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.Length > MaxPathLength) return false;
        if (path.IndexOfAny(new[] { '\n', '\r', '\0' }) >= 0) return false;
        if (path.Contains("://")) return false;
        // UNC 与设备路径（\\?\、\\.\）一律拒绝：只接受普通本地盘符路径
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        // 绝对路径：Windows 盘符路径（C:\…）或系统认定的 rooted 路径；
        // 相对路径拒绝（发送端应先规范化为绝对路径）
        var isDrivePath = path.Length >= 3 &&
            char.IsAsciiLetter(path[0]) && path[1] == ':' &&
            (path[2] == '\\' || path[2] == '/');
        if (!isDrivePath && !Path.IsPathRooted(path)) return false;
        if (!MediaExtensions.IsMediaExtension(path)) return false;
        return exists(path);
    }

    /// <summary>命令行参数过滤（首实例与第二实例共用）：
    /// 转绝对路径、只留存在的媒体文件、去重保序、上限 MaxFiles。
    /// 相对路径在此规范化，之后经管道发送/接收校验时已是绝对路径。</summary>
    public static List<string> FilterCommandLineFiles(
        IEnumerable<string> args, Func<string, bool> exists)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var arg in args)
        {
            if (string.IsNullOrWhiteSpace(arg)) continue;
            string full;
            try { full = Path.GetFullPath(arg.Trim()); }
            catch { continue; /* 非法路径字符等，跳过该参数 */ }
            if (!IsLocalMediaPath(full, exists)) continue;
            if (seen.Add(full)) result.Add(full);
            if (result.Count >= MaxFiles) break;
        }
        return result;
    }
}
