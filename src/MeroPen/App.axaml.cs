using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using MeroPen.Services;

namespace MeroPen;

public partial class App : Application
{
    private AppController? _controller;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // Any exception that escapes an Avalonia event handler lands here: keep the
            // app running, log it to error.log and tell the user with a friendly toast.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                try
                {
                    if (_controller is not null)
                        _controller.ReportUnexpectedError(e.Exception, "ui");
                    else
                        ErrorLog.Write("ui", e.Exception);
                }
                catch
                {
                    // Never let error reporting crash the app.
                }
            };

            _controller = new AppController(desktop);
            _controller.Start();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
