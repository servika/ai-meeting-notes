using MeetingNotes.Core;

namespace MeetingNotes.App;

public partial class App : System.Windows.Application
{
    public App()
    {
        // Last-chance capture of a crash. Writes only when the user enabled the
        // diagnostic log in Settings; the exception is not swallowed, so behaviour
        // is unchanged for everyone else.
        DispatcherUnhandledException += (_, e) =>
            DiagnosticLog.Exception("unhandled (UI thread)", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) DiagnosticLog.Exception("unhandled", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
            DiagnosticLog.Exception("unobserved task", e.Exception);
    }

    // Also named in scripts/installer.iss (AppMutex) - keep the two in sync.
    private const string MutexName = "AIMeetingNotes.SingleInstance";
    private Mutex? _mutex;
    private EventWaitHandle? _showRequest;

    // One instance only: the app can be running with just its tray icon, and starting
    // it again should bring that one up rather than run a second meeting detector.
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        _mutex = new Mutex(true, MutexName, out var first);
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "AIMeetingNotes.Show");
        if (!first)
        {
            _showRequest.Set();
            Shutdown();
            return;
        }
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        SessionEnding += (_, _) => window.AllowClose();
        window.Show();
        ThreadPool.RegisterWaitForSingleObject(_showRequest,
            (_, _) => Dispatcher.BeginInvoke(window.ShowFromTray), null, Timeout.Infinite, executeOnlyOnce: false);
    }
}
