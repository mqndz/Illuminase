using System.Windows;
using System.Windows.Media.Imaging;
using Lumn.Core;

namespace Lumn.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\LumnForWindows.SingleInstance";

    private Mutex? _instanceMutex;
    private AppHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // -- Single instance --------------------------------------------------------------
        // Two copies would each create their own topmost overlay on the same monitor and the
        // light would render at double brightness, which looks like a bug rather than a
        // second instance.
        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show(
                "Lumn is already running. Look for its icon in the notification area.",
                "Lumn", MessageBoxButton.OK, MessageBoxImage.Information);

            Shutdown();
            return;
        }

        // Opt-in verbose logging: LUMN_LOG_LEVEL=Debug. The hover-reveal notch is driven by
        // cursor polling against a rectangle, so when it misbehaves there is nothing on screen
        // to look at - the log is the only way to see what the state machine thinks is
        // happening. See docs/TESTING.md.
        if (Enum.TryParse<LogLevel>(Environment.GetEnvironmentVariable("LUMN_LOG_LEVEL"), ignoreCase: true, out var level))
            Log.MinimumLevel = level;

        Log.Start();
        Log.Info("---- Lumn for Windows starting ----");

        // Last line of defence. An unhandled exception on the UI thread would otherwise
        // take down a background utility the user may not even be looking at.
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled exception on the UI thread.", args.Exception);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Unhandled exception on a background thread.", args.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception.", args.Exception);
            args.SetObserved();
        };

        var startMinimised = e.Args.Any(a =>
            a.Equals("--minimised", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        // Reveals the visualiser test panel on the Music page. Development only, and
        // deliberately opt-in per launch rather than a persisted setting: it is a bench, not
        // a preference.
        var devMode = e.Args.Any(a => a.Equals("--dev", StringComparison.OrdinalIgnoreCase));
        if (devMode) Log.Info("Developer mode enabled; the visualiser test panel is available.");

        _host = new AppHost();
        _host.Start(showUi: !startMinimised, devMode: devMode);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("---- Lumn for Windows shutting down ----");

        _host?.Dispose();
        _instanceMutex?.Dispose();

        base.OnExit(e);
    }

    /// <summary>
    /// Loads the application icon from the embedded resource. Cached, because both the tray
    /// and every window ask for it.
    /// </summary>
    private static BitmapFrame? _cachedIcon;

    public static BitmapFrame? LoadAppIcon()
    {
        if (_cachedIcon is not null) return _cachedIcon;

        try
        {
            var uri = new Uri("pack://application:,,,/Assets/lumn.ico", UriKind.Absolute);
            _cachedIcon = BitmapFrame.Create(uri);
            return _cachedIcon;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not load the application icon.", ex);
            return null;
        }
    }
}
