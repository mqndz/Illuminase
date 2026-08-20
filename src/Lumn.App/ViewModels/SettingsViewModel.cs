using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumn.App.Interop;
using Lumn.Core;
using Lumn.Core.Colors;
using Lumn.Core.Displays;
using Lumn.Core.Settings;

namespace Lumn.App.ViewModels;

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
/// The whole settings surface, backed by a single <see cref="LumnSettings"/> record.
///
/// Every property writes straight through to the record and raises
/// <see cref="SettingsChanged"/>, so a slider drag reaches the renderer on the next frame -
/// the brief asks for real-time visual feedback, and anything that waited for an Apply
/// button would fail that. Persistence is debounced separately by the host so that dragging
/// a slider does not write config.json sixty times a second.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private LumnSettings _settings;
    private bool _suppressPush;

    /// <summary>Raised whenever any setting changes. The host applies and persists it.</summary>
    public event Action<LumnSettings>? SettingsChanged;

    /// <summary>Raised when the user asks to reset everything to defaults.</summary>
    public event Action? ResetRequested;

    public SettingsViewModel(LumnSettings settings)
    {
        _settings = settings;
        LoadFrom(settings);
    }

    public LumnSettings Current => _settings;

    // ==================== General ====================

    [ObservableProperty] private bool _lightingEnabled;
    [ObservableProperty] private bool _launchAtStartup;
    [ObservableProperty] private bool _pauseOnLowBattery;
    [ObservableProperty] private FullscreenBehavior _fullscreenBehavior;

    partial void OnLightingEnabledChanged(bool value)
        => Push(s => s with { General = s.General with { LightingEnabled = value } });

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
            StartupError = "Windows would not let Lumn register for startup. This is usually a policy restriction.";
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
    [ObservableProperty] private bool _useAlbumArtColors;
    [ObservableProperty] private bool _overrideAlbumColors;

    partial void OnSyncModeChanged(MusicSyncMode value)
        => Push(s => s with { Music = s.Music with { SyncMode = value } });

    partial void OnSensitivityChanged(double value)
        => Push(s => s with { Music = s.Music with { Sensitivity = value } });

    partial void OnBeatSensitivityChanged(double value)
        => Push(s => s with { Music = s.Music with { BeatSensitivity = value } });

    partial void OnUseAlbumArtColorsChanged(bool value)
        => Push(s => s with { Music = s.Music with { UseAlbumArtColors = value } });

    partial void OnOverrideAlbumColorsChanged(bool value)
        => Push(s => s with { Music = s.Music with { OverrideAlbumColors = value } });

    /// <summary>Live capture state, so the Music page can report the truth about the device.</summary>
    [ObservableProperty] private string _audioStatus = "Starting audio capture...";

    [ObservableProperty] private bool _audioAvailable;

    /// <summary>Live analysed levels, driving the meters on the Music page.</summary>
    [ObservableProperty] private double _liveLevel;
    [ObservableProperty] private double _liveBass;
    [ObservableProperty] private double _liveMid;
    [ObservableProperty] private double _liveTreble;
    [ObservableProperty] private double _liveBeat;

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

    public string ConfigLocation => LumnPaths.Root;

    [RelayCommand]
    private void ResetToDefaults() => ResetRequested?.Invoke();

    // ==================== Plumbing ====================

    private void Push(Func<LumnSettings, LumnSettings> update)
    {
        if (_suppressPush) return;

        _settings = update(_settings).Validated();
        SettingsChanged?.Invoke(_settings);
    }

    /// <summary>
    /// Populates every property from a settings record without echoing changes back out.
    /// Used at startup, after a reset, and when a profile is applied.
    /// </summary>
    public void LoadFrom(LumnSettings settings)
    {
        _suppressPush = true;
        try
        {
            _settings = settings;

            LightingEnabled = settings.General.LightingEnabled;
            LaunchAtStartup = StartupRegistration.IsEnabled();
            PauseOnLowBattery = settings.General.PauseOnLowBattery;
            FullscreenBehavior = settings.General.FullscreenBehavior;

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
            UseAlbumArtColors = settings.Music.UseAlbumArtColors;
            OverrideAlbumColors = settings.Music.OverrideAlbumColors;

            DisplayTarget = settings.Display.Target;

            Quality = settings.Performance.Quality;
            FpsLimit = settings.Performance.FpsLimit;
            BatteryFpsLimit = settings.Performance.BatteryFpsLimit;
            OptimizeForBattery = settings.Performance.OptimizeForBattery;
            GpuAcceleration = settings.Performance.GpuAcceleration;

            OnPropertyChanged(nameof(PrimaryBrush));
            OnPropertyChanged(nameof(SecondaryBrush));
        }
        finally
        {
            _suppressPush = false;
        }
    }
}
