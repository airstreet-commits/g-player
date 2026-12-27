using Microsoft.UI.Xaml;

namespace GPlayerWinUI;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        // XAML 层未处理异常写 crash.log 并标记已处理，避免静默闪退无迹可查。
        UnhandledException += (_, e) =>
        {
            CrashLog.Write("Application.UnhandledException", e.Exception.ToString());
            e.Handled = true;
        };
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        CrashLog.Write("startup", "OnLaunched");
        _window = new MainWindow();
        _window.Activate();
    }
}
