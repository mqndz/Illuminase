using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Lumn.Core;

namespace Lumn.App.Views.Pages;

public partial class AboutPage : UserControl
{
    public AboutPage() => InitializeComponent();

    private void OnOpenConfigFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            LumnPaths.EnsureCreated();
            Process.Start(new ProcessStartInfo
            {
                FileName = LumnPaths.Root,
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
                       "Updates will arrive once the app is distributed through an installer.");

    private void ShowMessage(string text)
    {
        UpdateMessageText.Text = text;
        UpdateMessage.Visibility = Visibility.Visible;
    }
}
