using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Hardcodet.Wpf.TaskbarNotification;
using Illuminase.App.Interop;
using Illuminase.App.ViewModels;
using Illuminase.App.Views;
using Illuminase.Audio;
using Illuminase.Core;
using Illuminase.Core.Audio;
using Illuminase.Core.Displays;
using Illuminase.Core.Notch;
using Illuminase.Core.Media;
using Illuminase.Core.Settings;
using Illuminase.Media;
using Illuminase.Rendering;

namespace Illuminase.App;

/// <summary>
/// Wires the subsystems together and owns their lifetimes: settings, renderer, audio,
/// system watchers, the tray icon and the settings window.
///
/// This is the only place that knows about all of them. Each subsystem below it is
/// independently testable and knows nothing about the others - the renderer never asks for
/// audio, the analyser never asks about displays.
/// </summary>
public sealed class AppHost : IDisposable
{
    /// <summary>
    /// Settings are written this long after the last change. Without a debounce, dragging a
    /// slider would rewrite config.json on every one of sixty frames per second.
    /// </summary>
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(700);

    private readonly SettingsStore _store = new();
    private readonly ProfileStore _profiles = new();
    private readonly OverlayController _controller = new();
    private readonly AudioAnalyzer _analyzer = new();

    /// <summary>
    /// Stands in for the analyser when the development panel asks it to. Always constructed;
    /// it costs nothing until something calls Advance on it.
    /// </summary>
    private readonly SimulatedAudioSource _simulated = new();

    // NowPlayingSession wraps WinRT SMTC, which is only supported from Windows 10 2004
    // (10.0.19041.0) onward - the same floor Directory.Build.props sets the TFM to for this
    // reason. It is only ever constructed inside the OperatingSystem.IsWindowsVersionAtLeast
    // guard in Start(), so this field is always null on an older Windows build.
#pragma warning disable CA1416
    private NowPlayingSession? _media;
#pragma warning restore CA1416

    private SystemStateWatcher? _watcher;
    private SettingsViewModel? _viewModel;
    private SettingsWindow? _window;
    private NowPlayingWindow? _nowPlayingWindow;
    private NowPlayingCard? _nowPlayingCard;
    private NotchPanel? _notchPanel;
    private readonly NotchActivationController _notchActivation = new();

    /// <summary>
    /// The notch's hover rectangles in physical pixels, recomputed by RepositionNotch. Empty
    /// until the displays have been enumerated at least once. Two of them because the region
    /// that counts as "on the notch" is the shape actually drawn, which differs between states.
    /// </summary>
    private PixelRect _notchHotZone;
    private PixelRect _notchHotZoneExpanded;

    /// <summary>Last value of the notch suppression, so it is logged on change rather than every tick.</summary>
    private bool _notchSuppressed;

    /// <summary>Counts watch ticks, so the two things that only need checking about once a second - the fullscreen probe and the topmost re-assert - are not done sixteen times as often.</summary>
    private int _notchWatchTicks;

    /// <summary>Cached fullscreen state; see the throttle note in PollNotchCursor for why it is cached.</summary>
    private bool _notchFullscreen;
    private TaskbarIcon? _tray;

    /// <summary>
    /// Cadence of the shared UI tick. Named because the simulated audio source needs the same
    /// number as its timestep, and a 50 that drifted apart from a 50 would be a quiet bug.
    /// </summary>
    private static readonly TimeSpan UiTickInterval = TimeSpan.FromMilliseconds(50);

    private DispatcherTimer? _uiTimer;
    private DispatcherTimer? _saveTimer;
    private DispatcherTimer? _displayDebounce;
    private DispatcherTimer? _notchDwellTimer;
    private DispatcherTimer? _fullscreenTimer;
    private DispatcherTimer? _notchHideTimer;
    private DispatcherTimer? _notchWatchTimer;

    private IlluminaseSettings _settings = IlluminaseSettings.Default;
    private IReadOnlyList<DisplayInfo> _displays = [];

    private bool _userPaused;
    private bool _autoPaused;
    private bool _sessionLocked;
    private bool _disposed;

    public void Start(bool showUi, bool devMode = false)
    {
        _settings = _store.Load();

        // Keep the persisted startup flag honest: the user may have removed the Run entry
        // through Task Manager since the last launch.
        var actualStartup = StartupRegistration.IsEnabled();
        if (actualStartup != _settings.General.LaunchAtStartup)
            _settings = _settings with { General = _settings.General with { LaunchAtStartup = actualStartup } };

        _viewModel = new SettingsViewModel(_settings);
        _viewModel.IsDevMode = devMode;
        _viewModel.PeakRequested += () => _simulated.TriggerPeak();
        _viewModel.SettingsChanged += OnSettingsChanged;
        _viewModel.ResetRequested += OnResetRequested;
        _viewModel.TransportCommandRequested += OnTransportCommandRequested;
        _viewModel.ApplyProfileRequested += OnApplyProfileRequested;
        _viewModel.SaveProfileRequested += OnSaveProfileRequested;
        _viewModel.DeleteProfileRequested += OnDeleteProfileRequested;

        _profiles.SeedDefaultsIfEmpty();
        _viewModel.UpdateProfiles(_profiles.ListNames(), _settings.ActiveProfile);

        RefreshDisplays();

        _controller.UpdateSettings(_settings);
        _controller.Start();

        _analyzer.BeatSensitivity = (float)_settings.Music.BeatSensitivity;
        _analyzer.CaptureStateChanged += OnAudioStateChanged;

        // Only open the audio device if the user actually wants music sync. Holding a
        // loopback stream open for a feature that is switched off would be rude.
        if (_settings.Music.SyncMode != MusicSyncMode.Off) _analyzer.Start();

        _watcher = new SystemStateWatcher();
        _watcher.DisplaysChanged += OnDisplaysChangedDebounced;
        _watcher.PowerSourceChanged += OnPowerSourceChanged;
        _watcher.SessionActiveChanged += OnSessionActiveChanged;

        _controller.SetOnBattery(_watcher.IsOnBattery);

        StartMedia();

        BuildTray();
        StartTimers();

        OnAudioStateChanged();
        UpdateStatus();

        // A normal launch opens the immersive Now Playing view, not Settings - Settings is
        // one click away via its in-page pill or the tray's right-click menu.
        if (showUi) ShowNowPlaying();
    }

    // ==================== Media (now playing) ====================

    /// <summary>
    /// Starts the SMTC now-playing session, if this Windows build supports it. SMTC
    /// requires 10.0.19041.0 or later - the reason Directory.Build.props sets the TFM floor
    /// there - so this degrades to "no now-playing" rather than throwing on an older build.
    /// </summary>
    private void StartMedia()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            Log.Info("Windows build predates 10.0.19041; now-playing integration is unavailable.");
            return;
        }

        _media = new NowPlayingSession();
        _media.NowPlayingChanged += OnNowPlayingChanged;
        _ = _media.StartAsync();
    }

#pragma warning disable CA1416 // Only reached when _media is non-null, i.e. behind the version guard in StartMedia().
    private void OnNowPlayingChanged()
    {
        if (_media is null) return;

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var info = _media.Current;

            if (_viewModel is not null)
            {
                _viewModel.HasNowPlayingSession = info.HasSession;
                _viewModel.NowPlayingTitle = info.Title ?? (info.HasSession ? "Unknown title" : "Nothing playing");
                _viewModel.NowPlayingArtist = info.Artist;
                _viewModel.NowPlayingAlbum = info.AlbumTitle;
                _viewModel.NowPlayingSource = info.SourceAppName;
                _viewModel.IsNowPlayingPlaying = info.State == PlaybackState.Playing;
                _viewModel.CanSkipNext = info.CanSkipNext;
                _viewModel.CanSkipPrevious = info.CanSkipPrevious;
                _viewModel.NowPlayingArtworkBytes = _media.ArtworkBytes;
            }

            // The lighting colours themselves are re-resolved from _media.Palette on the next
            // UI tick (OnUiTick), not here - that keeps a single 20 Hz cadence in charge of
            // what reaches the renderer rather than two independent update paths racing.
            UpdateNowPlayingCardVisibility();
            UpdateNowPlayingGlow();
            UpdateNotchArmed();
        });
    }

    /// <summary>
    /// Pushes the hero glow colours for the current track into the view model. Falls back to
    /// the app's own accent tokens when extraction failed or there is no usable artwork, so a
    /// track with no art never looks broken (Claude Plan.md pitfall list).
    /// </summary>
    private void UpdateNowPlayingGlow()
    {
        if (_viewModel is null) return;

        var palette = _media?.Palette ?? AlbumPalette.Failed;

        if (palette.Success)
        {
            _viewModel.UpdateNowPlayingGlow(
                palette.Dominant.R8, palette.Dominant.G8, palette.Dominant.B8,
                palette.Secondary.R8, palette.Secondary.G8, palette.Secondary.B8);
        }
        else
        {
            var accent = (Color)Application.Current.FindResource("Color.Accent");
            var accentSecondary = (Color)Application.Current.FindResource("Color.AccentSecondary");

            _viewModel.UpdateNowPlayingGlow(
                accent.R, accent.G, accent.B,
                accentSecondary.R, accentSecondary.G, accentSecondary.B);
        }
    }

    private void OnTransportCommandRequested(TransportCommand command)
    {
        if (_media is null) return;

        _ = command switch
        {
            TransportCommand.PlayPause => _media.TogglePlayPauseAsync(),
            TransportCommand.Next => _media.SkipNextAsync(),
            TransportCommand.Previous => _media.SkipPreviousAsync(),
            _ => Task.FromResult(false),
        };
    }

    private void UpdateNowPlayingCardVisibility()
    {
        var shouldShow = _settings.Music.ShowNowPlayingCard && (_media?.Current.HasSession ?? false);

        if (shouldShow)
        {
            _nowPlayingCard ??= new NowPlayingCard(_viewModel!);
            _nowPlayingCard.Show();
        }
        else
        {
            _nowPlayingCard?.Hide();
        }
    }
#pragma warning restore CA1416

    // ==================== Settings ====================

#pragma warning disable CA1416 // UpdateNowPlayingCardVisibility only touches _media behind its own null check.
    private void OnSettingsChanged(IlluminaseSettings settings)
    {
        var syncModeChanged = _settings.Music.SyncMode != settings.Music.SyncMode;
        var nowPlayingCardChanged = _settings.Music.ShowNowPlayingCard != settings.Music.ShowNowPlayingCard;

        _settings = settings;

        _controller.UpdateSettings(settings);
        _analyzer.BeatSensitivity = (float)settings.Music.BeatSensitivity;

        if (syncModeChanged)
        {
            if (settings.Music.SyncMode == MusicSyncMode.Off)
            {
                _analyzer.Stop();
                OnAudioStateChanged();
            }
            else
            {
                _analyzer.Start();
            }
        }

        if (nowPlayingCardChanged) UpdateNowPlayingCardVisibility();

        // Restart the debounce window rather than saving now.
        _saveTimer?.Stop();
        _saveTimer?.Start();

        UpdateStatus();
    }
#pragma warning restore CA1416

    private void OnResetRequested()
    {
        var result = MessageBox.Show(
            "Reset every setting back to its default?",
            "Reset settings", MessageBoxButton.OKCancel, MessageBoxImage.Question);

        if (result != MessageBoxResult.OK) return;

        _settings = IlluminaseSettings.Default with
        {
            // Startup registration is a system-level fact, not a preference to be reset out
            // from under the user.
            General = IlluminaseSettings.Default.General with
            {
                LaunchAtStartup = StartupRegistration.IsEnabled(),
            },
        };

        _viewModel?.LoadFrom(_settings);
        _controller.UpdateSettings(_settings);
        _store.Save(_settings);

        Log.Info("Settings reset to defaults.");
    }

    // ==================== Profiles ====================

    private void OnApplyProfileRequested(string name)
    {
        var profile = _profiles.Load(name);
        if (profile is null) return;

        _settings = profile.ApplyTo(_settings).Validated();

        _viewModel?.LoadFrom(_settings);
        _viewModel?.UpdateProfiles(_profiles.ListNames(), _settings.ActiveProfile);
        _controller.UpdateSettings(_settings);
        _store.Save(_settings);

        Log.Info($"Applied profile \"{name}\".");
    }

    private void OnSaveProfileRequested(string name)
    {
        _profiles.Save(IlluminaseProfile.FromSettings(name, _settings));

        // Saving from the current settings also makes it the active profile - that is what
        // the user is looking at right now.
        _settings = _settings with { ActiveProfile = name };
        _store.Save(_settings);

        _viewModel?.UpdateProfiles(_profiles.ListNames(), _settings.ActiveProfile);

        Log.Info($"Saved profile \"{name}\".");
    }

    private void OnDeleteProfileRequested(string name)
    {
        var result = MessageBox.Show(
            $"Delete the \"{name}\" profile? This cannot be undone.",
            "Delete profile", MessageBoxButton.OKCancel, MessageBoxImage.Warning);

        if (result != MessageBoxResult.OK) return;

        _profiles.Delete(name);

        if (string.Equals(_settings.ActiveProfile, name, StringComparison.Ordinal))
        {
            _settings = _settings with { ActiveProfile = null };
            _store.Save(_settings);
        }

        _viewModel?.UpdateProfiles(_profiles.ListNames(), _settings.ActiveProfile);

        Log.Info($"Deleted profile \"{name}\".");
    }

    // ==================== Displays ====================

    /// <summary>
    /// A single monitor change produces a burst of WM_DISPLAYCHANGE, WM_SETTINGCHANGE and
    /// WM_DEVICECHANGE messages. Rebuilding the overlay on each one would tear down and
    /// recreate GPU resources several times for one event, so the burst is collapsed.
    /// </summary>
    private void OnDisplaysChangedDebounced()
    {
        _displayDebounce?.Stop();
        _displayDebounce?.Start();
    }

    private void RefreshDisplays()
    {
        _displays = DisplayEnumerator.Enumerate();
        _controller.UpdateDisplays(_displays);
        _viewModel?.UpdateDisplays(_displays);
        RepositionNotch();

        Log.Info($"Displays: {string.Join(" | ", _displays)}");
    }

    // ==================== Power and session ====================

    private void OnPowerSourceChanged(bool onBattery)
    {
        _controller.SetOnBattery(onBattery);

        if (_viewModel is not null)
            _viewModel.PowerState = onBattery ? $"Battery {_watcher?.BatteryPercent ?? 0}%" : "Mains";

        EvaluateAutoPause();
    }

    private void OnSessionActiveChanged(bool active)
    {
        _sessionLocked = !active;

        // The overlay is invisible behind the lock screen anyway, so rendering through a
        // lock is pure waste.
        EvaluateAutoPause();

        if (active)
        {
            // Resolution and DPI can change across a lock, and the graphics device may have
            // been reset while the session was disconnected.
            RefreshDisplays();
        }
    }

    /// <summary>
    /// Decides whether the lighting should be automatically paused, combining every reason
    /// it might be: locked session, fullscreen application, or low battery.
    /// </summary>
    private void EvaluateAutoPause()
    {
        var shouldPause = _sessionLocked;
        var reason = _sessionLocked ? "the session is locked" : null;

        if (!shouldPause && _settings.General.FullscreenBehavior != FullscreenBehavior.Never)
        {
            var detection = FullscreenDetector.Detect();
            if (FullscreenDetector.ShouldPause(detection, _settings.General.FullscreenBehavior))
            {
                shouldPause = true;
                reason = detection.ProcessName is { Length: > 0 } name
                    ? $"{name} is fullscreen"
                    : "a fullscreen app is running";
            }
        }

        if (!shouldPause && _settings.General.PauseOnLowBattery && _watcher is not null)
        {
            if (_watcher.IsOnBattery &&
                _watcher.BatteryPercent <= _settings.General.LowBatteryThresholdPercent)
            {
                shouldPause = true;
                reason = $"battery is at {_watcher.BatteryPercent}%";
            }
        }

        if (shouldPause == _autoPaused) return;

        _autoPaused = shouldPause;
        _controller.SetPaused(_userPaused || _autoPaused);

        Log.Info(shouldPause
            ? $"Auto-paused: {reason}."
            : "Auto-pause lifted; lighting resumed.");

        UpdateStatus();
    }

    // ==================== Audio ====================

    private void OnAudioStateChanged()
    {
        if (_viewModel is null) return;

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_settings.Music.SyncMode == MusicSyncMode.Off)
            {
                _viewModel.AudioAvailable = false;
                _viewModel.AudioStatus = "Music sync is off";
                return;
            }

            if (_analyzer.IsCapturing)
            {
                _viewModel.AudioAvailable = true;
                _viewModel.AudioStatus = $"Listening to {_analyzer.DeviceName}";
            }
            else
            {
                _viewModel.AudioAvailable = false;
                _viewModel.AudioStatus = "No audio output device found";
            }
        });
    }

    // ==================== Timers ====================

    private void StartTimers()
    {
        // Drives the audio meters and the diagnostics readouts. 20 Hz is smooth enough for
        // a meter and cheap enough to run only while the settings window is open, which is
        // what the visibility check below enforces.
        _uiTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = UiTickInterval,
        };
        _uiTimer.Tick += OnUiTick;
        _uiTimer.Start();

        _saveTimer = new DispatcherTimer { Interval = SaveDebounce };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer!.Stop();
            _store.Save(_settings);
        };

        _displayDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _displayDebounce.Tick += (_, _) =>
        {
            _displayDebounce!.Stop();
            RefreshDisplays();
        };

        // Fullscreen state has no broadcast message, so this is the one place polling is
        // unavoidable. Once a second is imperceptible in CPU terms and quick enough that a
        // game launching does not leave the light up for long.
        _fullscreenTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _fullscreenTimer.Tick += (_, _) => EvaluateAutoPause();
        _fullscreenTimer.Start();
    }

#pragma warning disable CA1416 // _media is only ever non-null behind the version guard in StartMedia().
    private void OnUiTick(object? sender, EventArgs e)
    {
        if (_viewModel is null) return;

        // The development panel substitutes a synthetic signal here rather than anywhere
        // deeper, so the simulator never touches the capture stack and everything downstream
        // of this line - dynamics, field, styles, renderer - is exactly the production path.
        AudioSignal signal;
        if (_viewModel.IsDevMode && _viewModel.SimulateMusic)
        {
            _simulated.Energy = (float)_viewModel.SimulatedEnergy;
            _simulated.AutoBeats = _viewModel.SimulateAutoBeats;
            signal = _simulated.Advance((float)UiTickInterval.TotalSeconds);
        }
        else
        {
            signal = _analyzer.Signal;
        }

        _controller.UpdateAudio(signal);

        if (_media is not null)
        {
            var (mediaPrimary, mediaSecondary) = MediaColorSelector.Resolve(_settings.Music, _media.Palette);
            _controller.UpdateMediaColors(mediaPrimary, mediaSecondary);
        }

        // Only push values into the view model when someone can actually see them.
        if (_window is null || !_window.IsVisible) return;

        _viewModel.LiveLevel = signal.Level;
        _viewModel.LiveBass = signal.Bass;
        _viewModel.LiveMid = signal.Mid;
        _viewModel.LiveTreble = signal.Treble;
        _viewModel.LiveBeat = signal.BeatIntensity;

        _viewModel.MeasuredFps = _controller.MeasuredFps;
        _viewModel.MemoryMb = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);

        if (_controller.AdapterName is { Length: > 0 } adapter)
        {
            _viewModel.RendererInfo = _controller.IsSoftwareRenderer
                ? $"{adapter} — WARP software rasteriser (slow)"
                : $"{adapter} — Direct3D 11 via DirectComposition";
        }
    }
#pragma warning restore CA1416

    // ==================== Tray ====================

    private void BuildTray()
    {
        _tray = new TaskbarIcon
        {
            ToolTipText = "Illuminase",
            Icon = LoadTrayIcon(),
            Visibility = Visibility.Visible,
            MenuActivation = PopupActivationMode.RightClick,
        };

        _tray.TrayMouseDoubleClick += (_, _) => ShowNowPlaying();
        _tray.TrayLeftMouseUp += (_, _) => ShowNowPlaying();
        _tray.ContextMenu = BuildTrayMenu();
    }

    private static System.Drawing.Icon? LoadTrayIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/illuminase.ico", UriKind.Absolute);
            var stream = Application.GetResourceStream(uri)?.Stream;
            return stream is null ? null : new System.Drawing.Icon(stream);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not load the tray icon.", ex);
            return null;
        }
    }

    private ContextMenu BuildTrayMenu()
    {
        var menu = new ContextMenu
        {
            Style = (Style)Application.Current.FindResource("TrayMenu"),
        };

        MenuItem Item(string header, Action onClick, bool isCheckable = false, bool isChecked = false)
        {
            var item = new MenuItem
            {
                Header = header,
                Style = (Style)Application.Current.FindResource("TrayMenuItem"),
                IsCheckable = isCheckable,
                IsChecked = isChecked,
            };
            item.Click += (_, _) => onClick();
            return item;
        }

        var pauseItem = Item("Pause lighting", TogglePause, isCheckable: true, isChecked: _userPaused);
        menu.Items.Add(Item("Open settings", ShowSettings));
        menu.Items.Add(pauseItem);

        menu.Items.Add(new Separator
        {
            Style = (Style)Application.Current.FindResource("TraySeparator"),
        });

        // -- Profiles --
        var profilesRoot = new MenuItem
        {
            Header = "Profiles",
            Style = (Style)Application.Current.FindResource("TrayMenuItem"),
        };
        menu.Items.Add(profilesRoot);

        menu.Items.Add(new Separator
        {
            Style = (Style)Application.Current.FindResource("TraySeparator"),
        });

        // -- Music sync --
        var musicRoot = new MenuItem
        {
            Header = "Music sync",
            Style = (Style)Application.Current.FindResource("TrayMenuItem"),
        };

        foreach (var mode in Enum.GetValues<MusicSyncMode>())
        {
            var item = Item(Humanise(mode.ToString()), () => SetSyncMode(mode), isCheckable: true);
            item.Tag = mode;
            musicRoot.Items.Add(item);
        }

        menu.Items.Add(musicRoot);

        // -- Animation --
        var animationRoot = new MenuItem
        {
            Header = "Animation",
            Style = (Style)Application.Current.FindResource("TrayMenuItem"),
        };

        foreach (var mode in Enum.GetValues<AnimationMode>())
        {
            var item = Item(Humanise(mode.ToString()), () => SetAnimation(mode), isCheckable: true);
            item.Tag = mode;
            animationRoot.Items.Add(item);
        }

        menu.Items.Add(animationRoot);

        // -- Display --
        var displayRoot = new MenuItem
        {
            Header = "Display",
            Style = (Style)Application.Current.FindResource("TrayMenuItem"),
            Tag = "displays",
        };
        menu.Items.Add(displayRoot);

        menu.Items.Add(new Separator
        {
            Style = (Style)Application.Current.FindResource("TraySeparator"),
        });

        menu.Items.Add(Item("Start with Windows", ToggleStartup, isCheckable: true,
                            isChecked: StartupRegistration.IsEnabled()));
        menu.Items.Add(Item("Quit Illuminase", Quit));

        // Rebuild the dynamic parts each time the menu opens, so the display list and every
        // tick reflect the current state rather than the state at startup.
        menu.Opened += (_, _) => RefreshTrayMenu(menu, profilesRoot, musicRoot, animationRoot, displayRoot, pauseItem);

        return menu;
    }

    private void RefreshTrayMenu(
        ContextMenu menu, MenuItem profilesRoot, MenuItem musicRoot, MenuItem animationRoot,
        MenuItem displayRoot, MenuItem pauseItem)
    {
        pauseItem.IsChecked = _userPaused;

        profilesRoot.Items.Clear();
        var profileNames = _profiles.ListNames();

        if (profileNames.Count == 0)
        {
            profilesRoot.Items.Add(new MenuItem
            {
                Header = "No profiles saved",
                Style = (Style)Application.Current.FindResource("TrayMenuItem"),
                IsEnabled = false,
            });
        }

        foreach (var name in profileNames)
        {
            var item = new MenuItem
            {
                Header = name,
                Style = (Style)Application.Current.FindResource("TrayMenuItem"),
                IsCheckable = true,
                IsChecked = string.Equals(name, _settings.ActiveProfile, StringComparison.Ordinal),
            };
            item.Click += (_, _) => OnApplyProfileRequested(name);
            profilesRoot.Items.Add(item);
        }

        foreach (MenuItem item in musicRoot.Items)
            item.IsChecked = item.Tag is MusicSyncMode m && m == _settings.Music.SyncMode;

        foreach (MenuItem item in animationRoot.Items)
            item.IsChecked = item.Tag is AnimationMode a && a == _settings.Lighting.Animation;

        displayRoot.Items.Clear();

        var allItem = new MenuItem
        {
            Header = "All displays",
            Style = (Style)Application.Current.FindResource("TrayMenuItem"),
            IsCheckable = true,
            IsChecked = _settings.Display.Target == DisplayTarget.AllDisplays,
        };
        allItem.Click += (_, _) => SetDisplayTarget(DisplayTarget.AllDisplays, null);
        displayRoot.Items.Add(allItem);

        foreach (var display in _displays)
        {
            var isSelected = _settings.Display.Target == DisplayTarget.Selected &&
                             string.Equals(display.DeviceName, _settings.Display.SelectedDeviceName,
                                           StringComparison.OrdinalIgnoreCase);

            // The primary display is also what PrimaryOnly resolves to, so tick it in that
            // case too rather than leaving the submenu looking like nothing is selected.
            if (_settings.Display.Target == DisplayTarget.PrimaryOnly && display.IsPrimary)
                isSelected = true;

            var item = new MenuItem
            {
                Header = $"{display.DisplayLabel} — {display.ResolutionLabel}",
                Style = (Style)Application.Current.FindResource("TrayMenuItem"),
                IsCheckable = true,
                IsChecked = isSelected,
            };

            var captured = display;
            item.Click += (_, _) => SetDisplayTarget(DisplayTarget.Selected, captured.DeviceName);
            displayRoot.Items.Add(item);
        }

        foreach (var obj in menu.Items)
        {
            if (obj is MenuItem { Header: "Start with Windows" } startupItem)
                startupItem.IsChecked = StartupRegistration.IsEnabled();
        }
    }

    /// <summary>Turns an enum name into a menu label: FullReactive becomes "Full reactive".</summary>
    private static string Humanise(string pascal)
    {
        var spaced = System.Text.RegularExpressions.Regex.Replace(pascal, "(?<!^)([A-Z])", " $1");
        return char.ToUpperInvariant(spaced[0]) + spaced[1..].ToLowerInvariant();
    }

    // ==================== Tray actions ====================

    private void TogglePause()
    {
        _userPaused = !_userPaused;
        _controller.SetPaused(_userPaused || _autoPaused);
        UpdateStatus();
    }

    private void SetSyncMode(MusicSyncMode mode)
    {
        if (_viewModel is null) return;
        _viewModel.SyncMode = mode;
    }

    private void SetAnimation(AnimationMode mode)
    {
        if (_viewModel is null) return;
        _viewModel.Animation = mode;
    }

    private void SetDisplayTarget(DisplayTarget target, string? deviceName)
    {
        OnSettingsChanged(_settings with
        {
            Display = _settings.Display with
            {
                Target = target,
                SelectedDeviceName = deviceName ?? _settings.Display.SelectedDeviceName,
            },
        });

        _viewModel?.LoadFrom(_settings);
        _viewModel?.UpdateDisplays(_displays);
    }

    private void ToggleStartup()
    {
        if (_viewModel is null) return;
        _viewModel.LaunchAtStartup = !_viewModel.LaunchAtStartup;
    }

    private static void Quit() => Application.Current.Shutdown();

    // ==================== Settings window ====================

    private void ShowSettings()
    {
        if (_viewModel is null) return;

        if (_window is null)
        {
            _window = new SettingsWindow(_viewModel);
            _window.CloseRequested += HideSettings;

            // The preview hosts the real renderer. Attaching happens once the child window
            // exists, and detaching before it is destroyed, so the GPU surface never
            // outlives its HWND.
            var lightingPage = _window.PageLighting;
            lightingPage.PreviewSurface.SurfaceReady += (hwnd, w, h) =>
                _controller.AttachPreview(hwnd, w, h);
            lightingPage.PreviewSurface.SurfaceResized += (w, h) =>
                _controller.ResizePreview(w, h);
            lightingPage.PreviewSurface.SurfaceReleasing += () =>
                _controller.DetachPreview();
            lightingPage.PreviewSurface.SurfaceVisibilityChanged += visible =>
                _controller.SetPreviewVisible(visible);
        }

        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();

        UpdateStatus();
    }

    private void HideSettings()
    {
        // Hidden, never closed: the tray icon and the lighting have to survive.
        _window?.Hide();
    }

    /// <summary>Opens Settings and jumps straight to a specific page, e.g. from the Now Playing icon dock.</summary>
    private void ShowSettingsAtPage(string page)
    {
        ShowSettings();
        _window!.NavigateTo(page);
    }

    // ==================== Now Playing window ====================

    private void ShowNowPlaying()
    {
        if (_viewModel is null) return;

        if (_nowPlayingWindow is null)
        {
            _nowPlayingWindow = new NowPlayingWindow(_viewModel);
            _nowPlayingWindow.CloseRequested += HideNowPlaying;
            _nowPlayingWindow.OpenSettingsRequested += page =>
            {
                if (page is null) ShowSettings();
                else ShowSettingsAtPage(page);
            };
            _nowPlayingWindow.StateChanged += (_, _) => UpdateNotchArmed();
            _nowPlayingWindow.IsVisibleChanged += (_, _) => UpdateNotchArmed();
        }

        _nowPlayingWindow.Show();

        // Only force a state change out of Minimized. Forcing WindowState.Maximized on every
        // show would fight a user who deliberately resized to Normal - the window starts
        // maximized (see NowPlayingWindow.xaml) but stays a normal, resizable window after that.
        if (_nowPlayingWindow.WindowState == WindowState.Minimized)
            _nowPlayingWindow.WindowState = WindowState.Normal;

        _nowPlayingWindow.Activate();
        UpdateNotchArmed();
    }

    private void HideNowPlaying()
    {
        // Hidden, never closed: the tray icon and the lighting have to survive.
        _nowPlayingWindow?.Hide();
        UpdateNotchArmed();
    }

    // ==================== Hover-reveal notch ====================

    private void EnsureNotch()
    {
        if (_notchPanel is not null) return;

        // Deliberately NOT subscribing to any MouseEnter/MouseLeave from the panel: the cursor
        // watch below is the single source of truth for "is the pointer on the notch". Wiring
        // both was tried and traced live - as the panel morphs, WPF churns its mouse-over state
        // and fires MouseLeave repeatedly, which drove the state machine Open -> Closing -> Open
        // a dozen times a second while the cursor had not moved at all.
        _notchPanel = new NotchPanel(_viewModel!);

        // Scaling can change under a running window - dragging it to a monitor at a different
        // DPI, or changing the setting - and nothing else recomputes the position when it does.
        _notchPanel.DpiChanged += (_, _) => RepositionNotch();

        // Dwell: short enough that hovering the capsule feels immediate, long enough that a
        // cursor crossing the top of the screen on its way somewhere else never expands it.
        // Only ever running while the state machine is Pending - see its own doc comment.
        _notchDwellTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
        _notchDwellTimer.Tick += (_, _) =>
        {
            _notchDwellTimer!.Stop();
            _notchActivation.OnDwellElapsed();
        };

        // Close debounce: gives the cursor a moment to come back before collapsing, so clipping
        // the edge of the panel on the way to a transport button does not shut it.
        _notchHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _notchHideTimer.Tick += (_, _) =>
        {
            _notchHideTimer!.Stop();
            _notchActivation.OnCloseDebounceElapsed();
        };

        _notchActivation.DwellStarted += () =>
        {
            _notchDwellTimer!.Stop();
            _notchDwellTimer.Start();
        };
        _notchActivation.Expand += () =>
        {
            _notchHideTimer?.Stop();
            _notchPanel?.SetExpanded(true);
        };

        // Edge-triggered, exactly once per Open -> Closing transition. The watch tick keeps
        // calling OnPointerExited while the cursor stays away, but that is a no-op from Closing
        // onwards, so this timer is started once and is actually allowed to elapse. Starting it
        // from the tick instead is the bug that made the notch never collapse.
        _notchActivation.CloseStarted += () =>
        {
            _notchHideTimer!.Stop();
            _notchHideTimer.Start();
        };
        _notchActivation.Collapse += () =>
        {
            _notchDwellTimer?.Stop();
            _notchHideTimer?.Stop();
            _notchPanel?.SetExpanded(false);
        };

        // The cursor watch. There is no hot-zone window any more, so nothing hit-tests the
        // capsule - this timer reads the cursor and drives the state machine. See CursorTracker
        // for why that window had to go. 60ms is comfortably inside the 70ms dwell, and one
        // GetCursorPos plus one GetForegroundWindow per tick is nothing against the app's
        // measured 0.12% idle CPU.
        _notchWatchTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(60),
        };
        _notchWatchTimer.Tick += (_, _) => PollNotchCursor();

        RepositionNotch();
    }

    /// <summary>
    /// One tick of the notch cursor watch. Both controller entry points are idempotent for repeat
    /// calls in the same state, so calling them every tick is safe and means the state machine
    /// can never be stranded by a missed edge - which is exactly how the old window-hit-test
    /// approach failed.
    /// </summary>
    private void PollNotchCursor()
    {
        _notchWatchTicks++;

        // Sampled here rather than in UpdateNotchArmed because neither of these conditions raises
        // an event this class could subscribe to. Fullscreen matters more than it used to: the
        // capsule is now on screen whenever a track is playing, so without this it would sit on
        // top of a fullscreen film or a game.
        //
        // Once a second, not every tick. FullscreenDetector.Detect resolves the foreground
        // window's process name, which is orders of magnitude dearer than the two cursor calls
        // below - running it at 60ms measured ~0.8% CPU on its own, several times the app's whole
        // documented idle budget, to watch a condition that changes on a human timescale. The
        // pre-existing fullscreen watch for lighting auto-pause polls at exactly this cadence.
        if (_notchWatchTicks % 16 == 1) _notchFullscreen = FullscreenDetector.Detect().IsFullscreen;

        var suppressed = CursorTracker.IsAnyForeground(_nowPlayingWindow, _window) || _notchFullscreen;

        if (suppressed != _notchSuppressed)
        {
            _notchSuppressed = suppressed;
            Log.Debug($"Notch: {(suppressed ? "suppressed" : "listening")}, hot zone {_notchHotZone}.");
            UpdateNotchVisibility();
        }

        if (suppressed)
        {
            _notchActivation.ForceIdle();
            return;
        }

        // Re-assert topmost roughly once a second, the same way OverlayController does for the
        // glow overlays: another app going topmost would otherwise cover the capsule for good.
        if (_notchWatchTicks % 16 == 0 && _notchPanel is { IsVisible: true }) _notchPanel.Topmost = true;

        if (CursorTracker.Position() is not { } cursor) return;
        var (x, y) = cursor;

        // The region tracks the state, so "on the notch" always means the shape actually drawn:
        // the small capsule while collapsed, the full panel once it has expanded.
        var expanded = _notchActivation.State is NotchActivationState.Open or NotchActivationState.Closing;
        var zone = expanded ? _notchHotZoneExpanded : _notchHotZone;

        if (NotchGeometry.Contains(zone, x, y)) _notchActivation.OnPointerEntered();
        else _notchActivation.OnPointerExited();
    }

    /// <summary>
    /// Recomputes the notch's hover rectangles and moves the panel to the top-centre of the
    /// primary display. Called after every RefreshDisplays and on DPI change, since resolution,
    /// monitor arrangement and scaling can all change while the app is running.
    ///
    /// Note the two use different coordinate spaces on purpose: the hover rectangles are physical
    /// pixels, because that is what GetCursorPos returns, while the panel is a WPF window and so
    /// is positioned in device-independent units. Both derive from DisplayInfo.DpiScale - the
    /// panel used to size itself from VisualTreeHelper.GetDpi instead, a second source that can
    /// disagree with the first on a mixed-DPI desktop.
    /// </summary>
    private void RepositionNotch()
    {
        var primary = _displays.FirstOrDefault(d => d.IsPrimary);
        if (primary is null) return;

        _notchHotZone = NotchGeometry.HotZone(primary, expanded: false);
        _notchHotZoneExpanded = NotchGeometry.HotZone(primary, expanded: true);

        if (_notchPanel is null) return;

        var scale = primary.DpiScale <= 0 ? 1.0 : primary.DpiScale;
        _notchPanel.Reposition(
            primary.Bounds.X / scale,
            primary.Bounds.Y / scale,
            primary.Bounds.Width / scale);
    }

    /// <summary>
    /// Creates the notch and starts its watch when a track is playing, and tears both down when
    /// nothing is. Having a media session is the only condition checked here, because it is the
    /// only one that raises an event to react to; whether Illuminase owns the foreground and whether
    /// something is fullscreen are sampled on the watch tick instead (PollNotchCursor).
    /// </summary>
#pragma warning disable CA1416 // Only reached when _media is non-null, i.e. behind the version guard in StartMedia().
    private void UpdateNotchArmed()
    {
        var hasSession = _media?.Current.HasSession ?? false;

        if (hasSession)
        {
            EnsureNotch();
            RepositionNotch();
            // Logged on the transition only - UpdateNotchArmed is called on every media metadata
            // change, which would otherwise spam the debug log all through playback.
            if (!_notchWatchTimer!.IsEnabled)
            {
                _notchWatchTimer.Start();
                Log.Debug($"Notch: watch running, hot zone {_notchHotZone}.");
            }
        }
        else
        {
            _notchWatchTimer?.Stop();
            _notchActivation.ForceIdle();
        }

        UpdateNotchVisibility();
    }
#pragma warning restore CA1416

    /// <summary>
    /// Shows or hides the capsule itself. Unlike the previous build, the window is not shown and
    /// hidden per hover - the collapsed capsule is a resting state that stays on screen for as
    /// long as a track is playing, and only its shape changes on hover.
    /// </summary>
#pragma warning disable CA1416 // Only reached when _media is non-null, i.e. behind the version guard in StartMedia().
    private void UpdateNotchVisibility()
    {
        if (_notchPanel is null) return;

        var hasSession = _media?.Current.HasSession ?? false;
        var shouldShow = hasSession && !_notchSuppressed;

        if (shouldShow == _notchPanel.IsVisible) return;

        if (shouldShow) _notchPanel.Show();
        else _notchPanel.Hide();
    }
#pragma warning restore CA1416

    private void UpdateStatus()
    {
        if (_window is null || _viewModel is null) return;

        var (title, detail, kind) = !_settings.General.LightingEnabled
            ? ("Off", "Lighting is disabled.", SettingsWindow.StatusKind.Off)
            : _userPaused
                ? ("Paused", "Paused from the tray menu.", SettingsWindow.StatusKind.Paused)
                : _autoPaused
                    ? ("Paused", "Paused automatically.", SettingsWindow.StatusKind.Paused)
                    : ("Active", DescribeActive(), SettingsWindow.StatusKind.Active);

        _window.SetStatus(title, detail, kind);
    }

    private string DescribeActive()
    {
        var displayCount = _settings.Display.Target == DisplayTarget.AllDisplays
            ? _displays.Count
            : 1;

        var where = displayCount == 1 ? "1 display" : $"{displayCount} displays";

        return _settings.Music.SyncMode == MusicSyncMode.Off
            ? $"Lighting {where}."
            : $"Lighting {where}, reacting to audio.";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _uiTimer?.Stop();
        _saveTimer?.Stop();
        _displayDebounce?.Stop();
        _fullscreenTimer?.Stop();
        _notchHideTimer?.Stop();
        _notchDwellTimer?.Stop();
        _notchWatchTimer?.Stop();

        // Save synchronously on the way out; a pending debounce would otherwise be lost.
        _store.Save(_settings);

        _watcher?.Dispose();
        _analyzer.Dispose();

        // Close the settings window for real before the renderer goes away. Its preview
        // hosts a child HWND, and WPF would otherwise destroy that on dispatcher shutdown --
        // after this method has run -- so the SurfaceReleasing -> DetachPreview callback
        // would reach an already-disposed controller.
        _window?.ForceClose();
        _window = null;

        _controller.Dispose();

#pragma warning disable CA1416 // _media is only ever non-null behind the version guard in StartMedia().
        _media?.Dispose();
#pragma warning restore CA1416

        _tray?.Dispose();
    }
}
