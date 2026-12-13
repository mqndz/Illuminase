using Illuminase.Core;
using Velopack;

namespace Illuminase.App;

/// <summary>
/// The real process entry point. WPF normally generates this from App.xaml's
/// ApplicationDefinition build action, but that runs too late for Velopack: install/update/
/// uninstall hooks must run before any other code, including the single-instance mutex check
/// in <see cref="App.OnStartup"/>. See the Illuminase.App.csproj comment next to the Velopack
/// package reference for the corresponding build-action change.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        // A no-op on a `dotnet run`/debug launch or one not produced by vpk; only does
        // anything meaningful when the installer invokes the exe with its special
        // --veloapp-* arguments (first run, update, uninstall).
        VelopackApp.Build().Run();

        // Before anything touches %APPDATA%\Illuminase (the logger creates it on first use):
        // carry settings over from the app's earlier name, once.
        LegacyDataMigration.Run();
        Interop.StartupRegistration.MigrateLegacyEntry();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
