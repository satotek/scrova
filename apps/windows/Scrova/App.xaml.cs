using Microsoft.UI.Xaml;
using Scrova.Core;

namespace Scrova;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        AppLog.Start(ScrovaPaths.LogFilePath);
        Localized.ApplyToCore();
        InitializeComponent();
        UnhandledException += (_, e) => AppLog.Error("app.unhandled", e.Exception);

        // Sends and refreshes run without anyone awaiting them; this is the only trace of one
        // that failed outside its own error handling.
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("task.unobserved", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var startMinimized = StartupRegistration.HasMinimizedArgument(Environment.GetCommandLineArgs());
        _window = new MainWindow();

        // When started via the HKCU Run entry (--minimized), keep the window hidden so
        // Scrova runs quietly in the system tray until the user opens it.
        if (!startMinimized)
        {
            _window.Activate();
        }
    }
}
