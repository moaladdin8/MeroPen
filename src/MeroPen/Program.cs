using Avalonia;
using MeroPen.Services;

namespace MeroPen;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        PerfLog.Start();

        // Last-resort guards: log what escaped instead of dying silently.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                ErrorLog.Write("AppDomain.UnhandledException", ex);
            else
                ErrorLog.Write("AppDomain.UnhandledException", e.ExceptionObject?.ToString() ?? "unknown error");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            ErrorLog.Write("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseWin32()
            .UseSkia()
            .LogToTrace();
}
