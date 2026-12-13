using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Illuminase.App.Interop;
using Illuminase.App.Motion;
using Illuminase.App.ViewModels;
using Illuminase.Core.Settings;

namespace Illuminase.App.Views;

/// <summary>
/// The immersive Now Playing hero window - Illuminase's main face. Opens on a normal launch and
/// from the tray, instead of SettingsWindow (see AppHost.Start and BuildTray). Hidden, never
/// closed, exactly like SettingsWindow, so the tray icon and the lighting survive a stray
/// Alt+F4 or the close-to-tray button.
/// </summary>
public partial class NowPlayingWindow : Window
{
    /// <summary>Raised instead of closing. AppHost hides the window rather than ending the process.</summary>
    public event Action? CloseRequested;

    /// <summary>Raised by an icon-dock control that wants Settings open. Null means "whatever page it was last showing".</summary>
    public event Action<string?>? OpenSettingsRequested;

    private readonly ByteArrayToImageConverter _artworkConverter = new();
    private TrackChangeChoreographer? _trackChange;
    private SettingsViewModel? _viewModel;

    public NowPlayingWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();

        _viewModel = viewModel;
        DataContext = viewModel;
        Icon = App.LoadAppIcon();

        SourceInitialized += (_, _) => WindowEffects.ApplyMica(this, acrylic: true);
        StateChanged += (_, _) => UpdateMaximiseGlyph();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _trackChange = new TrackChangeChoreographer(AlbumArtHost,
            bytes => AlbumArtImage.Source = _artworkConverter.Convert(bytes, typeof(ImageSource), null, null!) as ImageSource);

        if (_viewModel is not null)
        {
            _trackChange.OnArtworkChanged(_viewModel.NowPlayingArtworkBytes);
            UpdatePlayPauseGlyph(_viewModel.IsNowPlayingPlaying, animate: false);
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SettingsViewModel.NowPlayingArtworkBytes):
                _trackChange?.OnArtworkChanged(_viewModel!.NowPlayingArtworkBytes);
                break;
            case nameof(SettingsViewModel.NowPlayingTitle):
                TrackChangeChoreographer.PulseTextChange(TitleText);
                break;
            case nameof(SettingsViewModel.NowPlayingArtist):
                TrackChangeChoreographer.PulseTextChange(ArtistText);
                break;
            case nameof(SettingsViewModel.IsNowPlayingPlaying):
                UpdatePlayPauseGlyph(_viewModel!.IsNowPlayingPlaying, animate: true);
                break;
        }
    }

    /// <summary>
    /// Crossfades the Play/Pause hero button's two overlaid glyphs (spec §28) instead of
    /// swapping a single glyph string instantly. <paramref name="animate"/> is false on first
    /// load, so the button starts in the right state without a pointless fade-in.
    /// </summary>
    private void UpdatePlayPauseGlyph(bool isPlaying, bool animate)
    {
        var playTo = isPlaying ? 0.0 : 1.0;
        var pauseTo = isPlaying ? 1.0 : 0.0;

        if (!animate)
        {
            PlayGlyph.Opacity = playTo;
            PauseGlyph.Opacity = pauseTo;
            return;
        }

        var duration = (Duration)FindResource("Motion.Fast");
        var easing = (System.Windows.Media.Animation.IEasingFunction)FindResource("Ease.Out");
        MotionHelper.Animate(PlayGlyph, OpacityProperty, playTo, duration, easing);
        MotionHelper.Animate(PauseGlyph, OpacityProperty, pauseTo, duration, easing);
    }

    private void OnMinimise(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximise(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    // ==================== Icon dock ====================

    private void OnPaletteClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke("Lighting");

    private void OnWaveformClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke("Music");

    private void OnDisplayPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm) vm.DisplayTarget = DisplayTarget.PrimaryOnly;
    }

    private void OnDisplaySelectedClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;

        // Only switch to "selected" if a device was ever actually chosen (Display page); a
        // bare click here must not silently guess a monitor - open Display instead.
        if (!string.IsNullOrEmpty(vm.Current.Display.SelectedDeviceName))
            vm.DisplayTarget = DisplayTarget.Selected;
        else
            OpenSettingsRequested?.Invoke("Display");
    }

    private void OnDisplayAllClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm) vm.DisplayTarget = DisplayTarget.AllDisplays;
    }

    private void OnSettingsPillClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke(null);

    private void UpdateMaximiseGlyph()
        // E922 restore-down, E923 maximise, in Segoe Fluent Icons.
        => MaximiseButton.Content = WindowState == WindowState.Maximized ? "" : "";

    protected override void OnClosing(CancelEventArgs e)
    {
        // Never actually close: hide instead, so the tray icon and the lighting survive.
        e.Cancel = true;
        CloseRequested?.Invoke();
    }
}
