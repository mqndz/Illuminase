using Velopack;

namespace Lumn.App;

/// <summary>
/// The real process entry point. WPF normally generates this from App.xaml's
/// ApplicationDefinition build action, but that runs too late for Velopack: install/update/
/// uninstall hooks must run before any other code, including the single-instance mutex check
/// in <see cref="App.OnStartup"/>. See the Lumn.App.csproj comment next to the Velopack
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

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
