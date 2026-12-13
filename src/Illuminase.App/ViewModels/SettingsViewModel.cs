using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Illuminase.App.Interop;
using Illuminase.Core;
using Illuminase.Core.Colors;
using Illuminase.Core.Displays;
using Illuminase.Core.Settings;

namespace Illuminase.App.ViewModels;

/// <summary>A transport command requested from the UI, routed back through AppHost to the active media session.</summary>
public enum TransportCommand { PlayPause, Next, Previous }

/// <summary>One profile, as shown in the Profiles page and the tray submenu.</summary>
public sealed partial class ProfileItemViewModel(string name) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    private bool _isActive;
}

/// <summary>
/// One display, as shown in the Display page.
/// </summary>
public sealed partial class DisplayItemViewModel(DisplayInfo info) : ObservableObject
{
    public DisplayInfo Info { get; } = info;

    public string Title => Info.DisplayLabel;
    public string Resolution => Info.ResolutionLabel;
    public string Refresh => Info.RefreshLabel;
    public string Scale => Info.ScaleLabel;
    public string Name => Info.FriendlyName;
    public bool IsPrimary => Info.IsPrimary;
    public string DeviceName => Info.DeviceName;

    /// <summary>Aspect ratio, so the display cards in the picker are drawn to shape.</summary>
    public double AspectRatio => Info.Bounds.Height == 0 ? 1.6 : Info.Bounds.Width / (double)Info.Bounds.Height;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>
/// The whole settings surface, backed by a single <see cref="IlluminaseSettings"/> record.
///
/// Every property writes straight through to the record and raises
/// <see cref="SettingsChanged"/>, so a slider drag reaches the renderer on the next frame -
/// the brief asks for real-time visual feedback, and anything that waited for an Apply
/// button would fail that. Persistence is debounced separately by the host so that dragging
/// a slider does not write config.json sixty times a second.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private IlluminaseSettings _settings;
    private bool _suppressPush;

    /// <summary>Raised whenever any setting changes. The host applies and persists it.</summary>
    public event Action<IlluminaseSettings>? SettingsChanged;

    /// <summary>Raised when the user asks to reset everything to defaults.</summary>
    public event Action? ResetRequested;

    public SettingsViewModel(IlluminaseSettings settings)
    {
        _settings = settings;
        LoadFrom(settings);
    }

    public IlluminaseSettings Current => _settings;

    // ==================== General ====================

    [ObservableProperty] private bool _lightingEnabled;
    [ObservableProperty] private bool _launchAtStartup;
    [ObservableProperty] private bool _pauseOnLowBattery;
    [ObservableProperty] private FullscreenBehavior _fullscreenBehavior;
    [ObservableProperty] private bool _reducedMotion;

    partial void OnLightingEnabledChanged(bool value)
        => Push(s => s with { General = s.General with { LightingEnabled = value } });

    /// <summary>
    /// Mirrors into Motion.MotionPreferences unconditionally, even while _suppressPush is set
    /// during LoadFrom - the whole point is that a freshly-loaded preference takes effect
    /// immediately, not just future user-initiated toggles.
    /// </summary>
    partial void OnReducedMotionChanged(bool value)
    {
        Illuminase.App.Motion.MotionPreferences.ReducedMotion = value;
        Push(s => s with { General = s.General with { ReducedMotion = value } });
    }

    partial void OnPauseOnLowBatteryChanged(bool value)
        => Push(s => s with { General = s.General with { PauseOnLowBattery = value } });

    partial void OnFullscreenBehaviorChanged(FullscreenBehavior value)
        => Push(s => s with { General = s.General with { FullscreenBehavior = value } });

    partial void OnLaunchAtStartupChanged(bool value)
    {
        if (_suppressPush) return;

        // Write the registry first. If a policy blocks it, revert the toggle rather than
        // leaving the UI claiming something that is not true.
        if (!StartupRegistration.SetEnabled(value))
        {
            StartupError = "Windows would not let Illuminase register for startup. This is usually a policy restriction.";
            _suppressPush = true;
            LaunchAtStartup = !value;
            _suppressPush = false;
            return;
        }

        StartupError = null;
        Push(s => s with { General = s.General with { LaunchAtStartup = value } });
    }

    [ObservableProperty] private string? _startupError;

    // ==================== Lighting ====================

    [ObservableProperty] private bool _useGradient;
    [ObservableProperty] private double _colorBalance;
    [ObservableProperty] private double _glow;
    [ObservableProperty] private double _thickness;
    [ObservableProperty] private double _animationSpeed;
    [ObservableProperty] private AnimationMode _animation;
    [ObservableProperty] private IdleBehavior _idleBehavior;

    partial void OnUseGradientChanged(bool value)
        => Push(s => s with { Lighting = s.Lighting with { UseGradient = value } });

    partial void OnColorBalanceChanged(double value)
        => Push(s => s with { Lighting = s.Lighting with { ColorBalance = value } });

    partial void OnGlowChanged(double value)
        => Push(s => s with { Lighting = s.Lighting with { Glow = value } });

    partial void OnThicknessChanged(double value)
        => Push(s => s with { Lighting = s.Lighting with { Thickness = value } });

    partial void OnAnimationSpeedChanged(double value)
        => Push(s => s with { Lighting = s.Lighting with { AnimationSpeed = value } });

    partial void OnAnimationChanged(AnimationMode value)
        => Push(s => s with { Lighting = s.Lighting with { Animation = value } });

    partial void OnIdleBehaviorChanged(IdleBehavior value)
        => Push(s => s with { Lighting = s.Lighting with { IdleBehavior = value } });

    // -- Colours --
    // Stored as hex text so the UI can bind a text box directly, with the parsed values
    // exposed separately for the swatches and the wheel.

    [ObservableProperty] private string _primaryHex = "#7C3AED";
    [ObservableProperty] private string _secondaryHex = "#06B6D4";

    partial void OnPrimaryHexChanged(string value)
    {
        if (!RgbColor.TryParseHex(value, out var c))
        {
            PrimaryHexValid = false;
            return;
        }

        PrimaryHexValid = true;
        OnPropertyChanged(nameof(PrimaryBrush));
        Push(s => s with { Lighting = s.Lighting with { PrimaryColor = c.ToHex() } });
    }

    partial void OnSecondaryHexChanged(string value)
    {
        if (!RgbColor.TryParseHex(value, out var c))
        {
            SecondaryHexValid = false;
            return;
        }

        SecondaryHexValid = true;
        OnPropertyChanged(nameof(SecondaryBrush));
        Push(s => s with { Lighting = s.Lighting with { SecondaryColor = c.ToHex() } });
    }

    [ObservableProperty] private bool _primaryHexValid = true;
    [ObservableProperty] private bool _secondaryHexValid = true;

    public Brush PrimaryBrush => ToBrush(PrimaryHex, "#7C3AED");
    public Brush SecondaryBrush => ToBrush(SecondaryHex, "#06B6D4");

    /// <summary>Called by the colour wheel as the user drags.</summary>
    public void SetPrimaryColor(RgbColor color) => PrimaryHex = color.ToHex();

    public void SetSecondaryColor(RgbColor color) => SecondaryHex = color.ToHex();

    private static Brush ToBrush(string hex, string fallback)
    {
        var c = RgbColor.ParseHexOrDefault(hex, RgbColor.ParseHexOrDefault(fallback, RgbColor.White));
        var brush = new SolidColorBrush(Color.FromRgb(c.R8, c.G8, c.B8));
        brush.Freeze();
        return brush;
    }

    // ==================== Music ====================

    [ObservableProperty] private MusicSyncMode _syncMode;
    [ObservableProperty] private double _sensitivity;
    [ObservableProperty] private double _beatSensitivity;
    [ObservableProperty] private VisualizerStyle _visualizerStyle;
    [ObservableProperty] private double _motionDepth;
    [ObservableProperty] private bool _useAlbumArtColors;
    [ObservableProperty] private bool _overrideAlbumColors;

    /// <summary>
    /// The style and motion controls only mean anything in Full Reactive; the other modes are
    /// deliberately literal. Bound to IsEnabled so they grey out rather than disappearing,
    /// which makes it obvious that choosing Full Reactive is what unlocks them.
    /// </summary>
    public bool IsLifelikeMode => SyncMode == MusicSyncMode.FullReactive;

    partial void OnSyncModeChanged(MusicSyncMode value)
    {
        OnPropertyChanged(nameof(IsLifelikeMode));
        Push(s => s with { Music = s.Music with { SyncMode = value } });
    }

    partial void OnVisualizerStyleChanged(VisualizerStyle value)
        => Push(s => s with { Music = s.Music with { Style = value } });

    partial void OnMotionDepthChanged(double value)
        => Push(s => s with { Music = s.Music with { MotionDepth = value } });

    partial void OnSensitivityChanged(double value)
        => Push(s => s with { Music = s.Music with { Sensitivity = value } });

    partial void OnBeatSensitivityChanged(double value)
        => Push(s => s with { Music = s.Music with { BeatSensitivity = value } });

    partial void OnUseAlbumArtColorsChanged(bool value)
        => Push(s => s with { Music = s.Music with { UseAlbumArtColors = value } });

    partial void OnOverrideAlbumColorsChanged(bool value)
        => Push(s => s with { Music = s.Music with { OverrideAlbumColors = value } });

    // ==================== Visualiser test panel (development only) ====================
    //
    // Only shown when Illuminase is launched with --dev. None of this is persisted: it is a bench
    // for watching the visualiser respond to events you can produce on demand, which is the
    // only practical way to check the cumulative-peak behaviour without hunting for a song
    // that happens to do the right thing at the right moment.

    /// <summary>True when the app was started with --dev. Gates the whole test card.</summary>
    [ObservableProperty] private bool _isDevMode;

    /// <summary>Replaces the live analyser with a synthetic signal.</summary>
    [ObservableProperty] private bool _simulateMusic;

    /// <summary>0..1 intensity of the simulated music.</summary>
    [ObservableProperty] private double _simulatedEnergy = 0.5;

    /// <summary>When off, the simulator produces no beats of its own and waits to be poked.</summary>
    [ObservableProperty] private bool _simulateAutoBeats = true;

    /// <summary>
    /// Raised by the Trigger peak button. AppHost forwards it to the simulator, which turns
    /// it into a real onset through the real dynamics.
    /// </summary>
    public event Action? PeakRequested;

    [RelayCommand]
    private void TriggerPeak() => PeakRequested?.Invoke();

    // ==================== Now playing ====================

    // -- Now playing --
    // Populated by AppHost from the SMTC session; not part of IlluminaseSettings, so LoadFrom
    // never touches these - they reflect whatever is actually playing right now, not a
    // persisted preference.

    [ObservableProperty] private bool _hasNowPlayingSession;
    [ObservableProperty] private string _nowPlayingTitle = "Nothing playing";
    [ObservableProperty] private string? _nowPlayingArtist;
    [ObservableProperty] private string? _nowPlayingAlbum;
    [ObservableProperty] private string? _nowPlayingSource;
    [ObservableProperty] private byte[]? _nowPlayingArtworkBytes;
    [ObservableProperty] private bool _isNowPlayingPlaying;
    [ObservableProperty] private bool _canSkipNext;
    [ObservableProperty] private bool _canSkipPrevious;

    [ObservableProperty] private bool _showNowPlayingCard;

    partial void OnShowNowPlayingCardChanged(bool value)
        => Push(s => s with { Music = s.Music with { ShowNowPlayingCard = value } });

    // -- Now Playing hero glow --
    // The soft ambient-colour bleed behind the album art on NowPlayingWindow. Plain Color,
    // not Brush, so the two GradientStops bind directly with no converter - and so the glow
    // is only re-rasterised when AppHost pushes a genuinely new colour (on track change),
    // never on a per-frame basis.

    [ObservableProperty] private Color _nowPlayingGlowPrimary = Color.FromRgb(0x8B, 0x5C, 0xF6);
    [ObservableProperty] private Color _nowPlayingGlowSecondary = Color.FromRgb(0x22, 0xD3, 0xEE);

    /// <summary>
    /// Called by AppHost whenever the now-playing track (and therefore its extracted
    /// palette) changes. Takes plain RGB triples rather than RgbColor/AlbumPalette so this
    /// view model does not need to reference Illuminase.Core.Media - AppHost already resolves the
    /// "no usable artwork" fallback to the app's own accent tokens before calling this.
    /// </summary>
    public void UpdateNowPlayingGlow(byte pr, byte pg, byte pb, byte sr, byte sg, byte sb)
    {
        NowPlayingGlowPrimary = Color.FromRgb(pr, pg, pb);
        NowPlayingGlowSecondary = Color.FromRgb(sr, sg, sb);
    }

    /// <summary>Raised when the user presses a transport button. The host forwards it to the active media session.</summary>
    public event Action<TransportCommand>? TransportCommandRequested;

    [RelayCommand]
    private void RequestPlayPause() => TransportCommandRequested?.Invoke(TransportCommand.PlayPause);

    [RelayCommand]
    private void RequestSkipNext() => TransportCommandRequested?.Invoke(TransportCommand.Next);

    [RelayCommand]
    private void RequestSkipPrevious() => TransportCommandRequested?.Invoke(TransportCommand.Previous);

    /// <summary>Live capture state, so the Music page can report the truth about the device.</summary>
    [ObservableProperty] private string _audioStatus = "Starting audio capture...";

    [ObservableProperty] private bool _audioAvailable;

    /// <summary>Live analysed levels, driving the meters on the Music page.</summary>
    [ObservableProperty] private double _liveLevel;
    [ObservableProperty] private double _liveBass;
    [ObservableProperty] private double _liveMid;
    [ObservableProperty] private double _liveTreble;
    [ObservableProperty] private double _liveBeat;

    // ==================== Profiles ====================
    // I/O-free by design, matching ResetRequested: this view model only raises events and
    // lets AppHost own the actual ProfileStore reads/writes.

    public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];

    [ObservableProperty] private string _newProfileName = string.Empty;

    public event Action<string>? ApplyProfileRequested;
    public event Action<string>? SaveProfileRequested;
    public event Action<string>? DeleteProfileRequested;

    [RelayCommand]
    private void ApplyProfile(ProfileItemViewModel? item)
    {
        if (item is not null) ApplyProfileRequested?.Invoke(item.Name);
    }

    [RelayCommand(CanExecute = nameof(CanSaveNewProfile))]
    private void SaveNewProfile()
    {
        var name = NewProfileName.Trim();
        if (name.Length == 0) return;

        SaveProfileRequested?.Invoke(name);
        NewProfileName = string.Empty;
    }

    private bool CanSaveNewProfile() => !string.IsNullOrWhiteSpace(NewProfileName);

    partial void OnNewProfileNameChanged(string value) => SaveNewProfileCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void DeleteProfile(ProfileItemViewModel? item)
    {
        if (item is not null) DeleteProfileRequested?.Invoke(item.Name);
    }

    /// <summary>Refreshes the profile list. Called by the host after startup and after any add, remove, or apply.</summary>
    public void UpdateProfiles(IReadOnlyList<string> names, string? activeName)
    {
        Profiles.Clear();
        foreach (var name in names)
        {
            Profiles.Add(new ProfileItemViewModel(name)
            {
                IsActive = string.Equals(name, activeName, StringComparison.Ordinal),
            });
        }
    }

    // ==================== Display ====================

    public ObservableCollection<DisplayItemViewModel> Displays { get; } = [];

    [ObservableProperty] private DisplayTarget _displayTarget;

    partial void OnDisplayTargetChanged(DisplayTarget value)
        => Push(s => s with { Display = s.Display with { Target = value } });

    /// <summary>Refreshes the display list after a monitor is connected or removed.</summary>
    public void UpdateDisplays(IReadOnlyList<DisplayInfo> displays)
    {
        Displays.Clear();
        foreach (var d in displays)
        {
            Displays.Add(new DisplayItemViewModel(d)
            {
                IsSelected = string.Equals(d.DeviceName, _settings.Display.SelectedDeviceName,
                                           StringComparison.OrdinalIgnoreCase),
            });
        }

        OnPropertyChanged(nameof(HasMultipleDisplays));
    }

    public bool HasMultipleDisplays => Displays.Count > 1;

    [RelayCommand]
    private void SelectDisplay(DisplayItemViewModel? item)
    {
        if (item is null) return;

        foreach (var d in Displays) d.IsSelected = ReferenceEquals(d, item);

        Push(s => s with
        {
            Display = s.Display with
            {
                Target = DisplayTarget.Selected,
                SelectedDeviceName = item.DeviceName,
            },
        });

        _suppressPush = true;
        DisplayTarget = DisplayTarget.Selected;
        _suppressPush = false;
    }

    // ==================== Performance ====================

    [ObservableProperty] private QualityLevel _quality;
    [ObservableProperty] private int _fpsLimit;
    [ObservableProperty] private int _batteryFpsLimit;
    [ObservableProperty] private bool _optimizeForBattery;
    [ObservableProperty] private bool _gpuAcceleration;

    partial void OnQualityChanged(QualityLevel value)
        => Push(s => s with { Performance = s.Performance with { Quality = value } });

    partial void OnFpsLimitChanged(int value)
        => Push(s => s with { Performance = s.Performance with { FpsLimit = value } });

    partial void OnBatteryFpsLimitChanged(int value)
        => Push(s => s with { Performance = s.Performance with { BatteryFpsLimit = value } });

    partial void OnOptimizeForBatteryChanged(bool value)
        => Push(s => s with { Performance = s.Performance with { OptimizeForBattery = value } });

    partial void OnGpuAccelerationChanged(bool value)
        => Push(s => s with { Performance = s.Performance with { GpuAcceleration = value } });

    /// <summary>Live diagnostics for the Performance page.</summary>
    [ObservableProperty] private string _rendererInfo = "Starting renderer...";
    [ObservableProperty] private double _measuredFps;
    [ObservableProperty] private string _powerState = "Mains";
    [ObservableProperty] private double _memoryMb;

    // ==================== About ====================

    public string Version =>
        typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public string ConfigLocation => IlluminasePaths.Root;

    [RelayCommand]
    private void ResetToDefaults() => ResetRequested?.Invoke();

    // ==================== Plumbing ====================

    private void Push(Func<IlluminaseSettings, IlluminaseSettings> update)
    {
        if (_suppressPush) return;

        _settings = update(_settings).Validated();
        SettingsChanged?.Invoke(_settings);
    }

    /// <summary>
    /// Populates every property from a settings record without echoing changes back out.
    /// Used at startup, after a reset, and when a profile is applied.
    /// </summary>
    public void LoadFrom(IlluminaseSettings settings)
    {
        _suppressPush = true;
        try
        {
            _settings = settings;

            LightingEnabled = settings.General.LightingEnabled;
            LaunchAtStartup = StartupRegistration.IsEnabled();
            PauseOnLowBattery = settings.General.PauseOnLowBattery;
            FullscreenBehavior = settings.General.FullscreenBehavior;
            ReducedMotion = settings.General.ReducedMotion;

            UseGradient = settings.Lighting.UseGradient;
            PrimaryHex = settings.Lighting.PrimaryColor;
            SecondaryHex = settings.Lighting.SecondaryColor;
            ColorBalance = settings.Lighting.ColorBalance;
            Glow = settings.Lighting.Glow;
            Thickness = settings.Lighting.Thickness;
            Animation = settings.Lighting.Animation;
            AnimationSpeed = settings.Lighting.AnimationSpeed;
            IdleBehavior = settings.Lighting.IdleBehavior;

            SyncMode = settings.Music.SyncMode;
            Sensitivity = settings.Music.Sensitivity;
            BeatSensitivity = settings.Music.BeatSensitivity;
            VisualizerStyle = settings.Music.Style;
            MotionDepth = settings.Music.MotionDepth;
            UseAlbumArtColors = settings.Music.UseAlbumArtColors;
            OverrideAlbumColors = settings.Music.OverrideAlbumColors;
            ShowNowPlayingCard = settings.Music.ShowNowPlayingCard;

            DisplayTarget = settings.Display.Target;

            Quality = settings.Performance.Quality;
            FpsLimit = settings.Performance.FpsLimit;
            BatteryFpsLimit = settings.Performance.BatteryFpsLimit;
            OptimizeForBattery = settings.Performance.OptimizeForBattery;
            GpuAcceleration = settings.Performance.GpuAcceleration;

            OnPropertyChanged(nameof(PrimaryBrush));
            OnPropertyChanged(nameof(SecondaryBrush));
            OnPropertyChanged(nameof(IsLifelikeMode));
        }
        finally
        {
            _suppressPush = false;
        }
    }
}
