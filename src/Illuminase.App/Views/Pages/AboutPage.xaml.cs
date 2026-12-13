using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Illuminase.Core;

namespace Illuminase.App.Views.Pages;

public partial class AboutPage : UserControl
{
    public AboutPage() => InitializeComponent();

    private void OnOpenConfigFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            IlluminasePaths.EnsureCreated();
            Process.Start(new ProcessStartInfo
            {
                FileName = IlluminasePaths.Root,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warn("Could not open the settings folder.", ex);
            ShowMessage($"Could not open the folder: {ex.Message}");
        }
    }

    /// <summary>
    /// Reports the truth rather than performing a fake check.
    ///
    /// The brief is explicit that a control which claims to do something must actually do
    /// it. There is no update feed in this build, so the honest behaviour is to say so - a
    /// spinner followed by "you are up to date" would be a lie.
    /// </summary>
    private void OnCheckForUpdates(object sender, RoutedEventArgs e)
        => ShowMessage("No update feed is configured in this build, so there is nothing to check against. " +
                       "Download and run a newer installer from the releases page to upgrade; your settings " +
                       "and profiles are preserved.");

    /// <summary>
    /// Deletes everything Illuminase has written and exits. A separate, explicit action from
    /// uninstalling: the installer's own uninstaller deliberately leaves this folder alone
    /// (see docs/PRIVACY.md), so this button is the "actually, remove it" path for anyone who
    /// wants that.
    /// </summary>
    private void OnRemoveAllData(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "Delete every setting, profile and log Illuminase has written, and quit? This cannot be undone.",
            "Remove all Illuminase data", MessageBoxButton.OKCancel, MessageBoxImage.Warning);

        if (result != MessageBoxResult.OK) return;

        try
        {
            if (Directory.Exists(IlluminasePaths.Root))
                Directory.Delete(IlluminasePaths.Root, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not remove Illuminase's data folder.", ex);
            ShowMessage($"Could not remove everything: {ex.Message}");
            return;
        }

        Application.Current.Shutdown();
    }

    private void ShowMessage(string text)
    {
        UpdateMessageText.Text = text;
        UpdateMessage.Visibility = Visibility.Visible;
    }
}
