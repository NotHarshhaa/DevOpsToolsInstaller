using Microsoft.UI.Xaml;
using DevOpsToolsInstaller.Services;

namespace DevOpsToolsInstaller;

public partial class App : Application
{
    public static MainWindow? MainWindowInstance { get; set; }

    public App()
    {
        InitializeComponent();

        // Last-resort safety net: log unexpected exceptions to the activity log
        // so failures are visible on the Downloads page instead of vanishing.
        this.UnhandledException += (s, e) =>
        {
            try
            {
                var details = e.Exception?.ToString() ?? e.Message;
                ActivityLogService.Error("App", $"Unhandled exception: {details}");
            }
            catch
            {
                // Never throw from the handler itself.
            }
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Capture the UI thread's dispatcher so background work (download
        // progress) can marshal PropertyChanged back onto the UI thread.
        UiDispatcher.Queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

        SettingsService.LoadSettings();
        FavoritesService.Load();
        UpdatePreferenceService.Load();

        // Headless CLI mode: run the requested command and exit without
        // creating a window (used by provisioning scripts and CI).
        var cliArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (Services.CliHost.IsCliRequest(cliArgs))
        {
            var exitCode = Task.Run(async () => await Services.CliHost.RunAsync(cliArgs)).GetAwaiter().GetResult();
            Environment.ExitCode = exitCode;
            Exit();
            return;
        }

        // Enforce single GUI instance: activate the already-running window
        // (including hidden tray instances) instead of spawning a duplicate.
        if (!SingleInstanceService.TryAcquireOrActivateExisting(() => MainWindowInstance?.ShowMainWindow()))
        {
            Exit();
            return;
        }

        // Splash screen: shown until the main window activates (>= ~600 ms).
        SplashWindow? splash = new SplashWindow();
        splash.Activate();

        MainWindowInstance = new MainWindow();
        MainWindowInstance.Activate();
        splash?.BeginClose();

        // Register for app notifications (toasts). Done after window creation
        // so the process is fully initialized; for unpackaged installs this
        // also creates the AUMID registration.
        ToastService.Register();
    }
}
