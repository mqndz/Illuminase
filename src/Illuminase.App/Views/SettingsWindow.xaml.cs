using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Illuminase.App.Interop;
using Illuminase.App.ViewModels;

namespace Illuminase.App.Views;

public partial class SettingsWindow : Window
{
    private readonly Dictionary<string, UIElement> _pages = [];
    private readonly Dictionary<string, RadioButton> _navButtons = [];
    private UIElement? _currentPage;

    /// <summary>
    /// Raised instead of closing. The application lives in the tray, so the close button
    /// hides the window rather than ending the process - closing settings must not turn the
    /// lighting off.
    /// </summary>
    public event Action? CloseRequested;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();

        DataContext = viewModel;
        Icon = App.LoadAppIcon();

        _pages["General"] = PageGeneral;
        _pages["Lighting"] = PageLighting;
        _pages["Music"] = PageMusic;
        _pages["Profiles"] = PageProfiles;
        _pages["Display"] = PageDisplay;
        _pages["Performance"] = PagePerformance;
        _pages["About"] = PageAbout;

        _navButtons["General"] = NavGeneral;
        _navButtons["Lighting"] = NavLighting;
        _navButtons["Music"] = NavMusic;
        _navButtons["Profiles"] = NavProfiles;
        _navButtons["Display"] = NavDisplay;
        _navButtons["Performance"] = NavPerformance;
        _navButtons["About"] = NavAbout;

        _currentPage = PageGeneral;

        SourceInitialized += (_, _) => WindowEffects.ApplyMica(this);
        StateChanged += (_, _) => UpdateMaximiseGlyph();
    }

    /// <summary>Updates the status card in the navigation rail.</summary>
    public void SetStatus(string title, string detail, StatusKind kind)
    {
        StatusText.Text = title;
        StatusDetail.Text = detail;

        StatusDot.Fill = kind switch
        {
            StatusKind.Active => (Brush)FindResource("Brush.Success"),
            StatusKind.Paused => (Brush)FindResource("Brush.Warning"),
            StatusKind.Error => (Brush)FindResource("Brush.Danger"),
            _ => (Brush)FindResource("Brush.TextTertiary"),
        };
    }

    public enum StatusKind { Active, Paused, Off, Error }

    /// <summary>
    /// Jumps straight to a page, for callers outside the nav rail itself (the Now Playing
    /// window's icon dock). Checking the matching RadioButton reuses OnNavChanged's existing
    /// cross-fade unchanged rather than duplicating the page-switch logic here.
    /// </summary>
    public void NavigateTo(string pageKey)
    {
        if (_navButtons.TryGetValue(pageKey, out var button)) button.IsChecked = true;
    }

    private void OnNavChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string key }) return;
        if (!_pages.TryGetValue(key, out var page)) return;
        if (ReferenceEquals(page, _currentPage)) return;

        // A short cross-fade with a small upward drift. Enough to convey that the content
        // changed; short enough that it never feels like waiting.
        if (_currentPage is not null) _currentPage.Visibility = Visibility.Collapsed;

        page.Visibility = Visibility.Visible;
        _currentPage = page;

        var fade = new DoubleAnimation(0, 1, (Duration)FindResource("Motion.Normal"))
        {
            EasingFunction = (IEasingFunction)FindResource("Ease.Out"),
        };

        var slide = new DoubleAnimation(8, 0, (Duration)FindResource("Motion.Normal"))
        {
            EasingFunction = (IEasingFunction)FindResource("Ease.Out"),
        };

        var transform = new TranslateTransform();
        page.RenderTransform = transform;

        page.BeginAnimation(OpacityProperty, fade);
        transform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void OnMinimise(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximise(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void UpdateMaximiseGlyph()
        // E922 restore-down, E923 maximise, in Segoe Fluent Icons.
        => MaximiseButton.Content = WindowState == WindowState.Maximized ? "" : "";

    private bool _forceClose;

    /// <summary>
    /// Closes the window for real, bypassing the hide-instead-of-close behaviour. Called on
    /// application exit so the preview's child window is destroyed while the renderer that
    /// composites into it is still alive.
    /// </summary>
    public void ForceClose()
    {
        _forceClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Never actually close: hide instead, so the tray icon and the lighting survive.
        // The application only exits through Quit in the tray menu, or ForceClose on exit.
        if (_forceClose)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        CloseRequested?.Invoke();
    }
}
