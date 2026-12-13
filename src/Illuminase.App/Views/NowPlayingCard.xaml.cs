using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Illuminase.App.Interop;
using Illuminase.App.ViewModels;

namespace Illuminase.App.Views;

/// <summary>
/// A small, opt-in, always-on-top now-playing HUD. AppHost owns its lifetime entirely via
/// Show()/Hide() - never Close() - the same pattern SettingsWindow uses, so a stray Alt+F4
/// cannot leave a dangling reference that later throws when the setting is re-enabled.
/// </summary>
public partial class NowPlayingCard : Window
{
    public NowPlayingCard(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 16;
        Top = area.Bottom - Height - 16;

        SourceInitialized += (_, _) => WindowEffects.ApplyMica(this);
    }

    private void OnDragHandle(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
    }
}
