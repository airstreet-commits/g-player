using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace GPlayerWinUI;

/// <summary>自定义入口（DISABLE_XAML_GENERATED_MAIN）：App 构造/InitializeComponent
/// 阶段的崩溃（如 publish 缺 resources.pri）发生在生成的 Main 里，
/// UnhandledException 钩子来不及注册就会静默退出、双击无反应。
/// 这里在 Application.Start 外层兜底，把异常写进 %AppData%\G-Player\crash.log。</summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        CrashLog.Write("startup", "Main entered");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write("AppDomain.UnhandledException", e.ExceptionObject?.ToString() ?? "(null)");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("UnobservedTaskException", e.Exception.ToString());
            e.SetObserved();
        };
        try
        {
            Application.Start(_ =>
            {
                var context = new DispatcherQueueSynchronizationContext(
                    DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                new App();
            });
        }
        catch (Exception ex)
        {
            CrashLog.Write("Main catch (startup crash)", ex.ToString());
            throw;
        }
    }
}

/// <summary>崩溃日志：%AppData%\G-Player\crash.log，追加写，失败静默。</summary>
internal static class CrashLog
{
    internal static void Write(string source, string detail)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "G-Player");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {detail}{Environment.NewLine}");
        }
        catch { /* 日志失败不能再引发崩溃 */ }
    }
}
