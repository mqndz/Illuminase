using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Hardcodet.Wpf.TaskbarNotification;
using Lumn.App.Interop;
using Lumn.App.ViewModels;
using Lumn.App.Views;
using Lumn.Audio;
using Lumn.Core;
using Lumn.Core.Displays;
using Lumn.Core.Settings;
using Lumn.Rendering;

namespace Lumn.App;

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
    private readonly OverlayController _controller = new();
    private readonly AudioAnalyzer _analyzer = new();

    private SystemStateWatcher? _watcher;
    private SettingsViewModel? _viewModel;
    private SettingsWindow? _window;
    private TaskbarIcon? _tray;

    private DispatcherTimer? _uiTimer;
    private DispatcherTimer? _saveTimer;
    private DispatcherTimer? _displayDebounce;
    private DispatcherTimer? _fullscreenTimer;

    private LumnSettings _settings = LumnSettings.Default;
    private IReadOnlyList<DisplayInfo> _displays = [];

    private bool _userPaused;
    private bool _autoPaused;
    private bool _sessionLocked;
    private bool _disposed;

    public void Start(bool showSettings)
    {
        _settings = _store.Load();

        // Keep the persisted startup flag honest: the user may have removed the Run entry
        // through Task Manager since the last launch.
        var actualStartup = StartupRegistration.IsEnabled();
        if (actualStartup != _settings.General.LaunchAtStartup)
            _settings = _settings with { General = _settings.General with { LaunchAtStartup = actualStartup } };

        _viewModel = new SettingsViewModel(_settings);
        _viewModel.SettingsChanged += OnSettingsChanged;
        _viewModel.ResetRequested += OnResetRequested;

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

        BuildTray();
        StartTimers();

        OnAudioStateChanged();
        UpdateStatus();

        if (showSettings) ShowSettings();
    }

    // ==================== Settings ====================

    private void OnSettingsChanged(LumnSettings settings)
    {
        var syncModeChanged = _settings.Music.SyncMode != settings.Music.SyncMode;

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

        // Restart the debounce window rather than saving now.
        _saveTimer?.Stop();
        _saveTimer?.Start();

        UpdateStatus();
    }

    private void OnResetRequested()
    {
        var result = MessageBox.Show(
            "Reset every setting back to its default?",
            "Reset settings", MessageBoxButton.OKCancel, MessageBoxImage.Question);

        if (result != MessageBoxResult.OK) return;

        _settings = LumnSettings.Default with
        {
            // Startup registration is a system-level fact, not a preference to be reset out
            // from under the user.
            General = LumnSettings.Default.General with
            {
                LaunchAtStartup = StartupRegistration.IsEnabled(),
            },
        };

        _viewModel?.LoadFrom(_settings);
        _controller.UpdateSettings(_settings);
        _store.Save(_settings);

        Log.Info("Settings reset to defaults.");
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
            Interval = TimeSpan.FromMilliseconds(50),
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

    private void OnUiTick(object? sender, EventArgs e)
    {
        if (_viewModel is null) return;

        var signal = _analyzer.Signal;
        _controller.UpdateAudio(signal);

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

    // ==================== Tray ====================

    private void BuildTray()
    {
        _tray = new TaskbarIcon
        {
            ToolTipText = "Lumn",
            Icon = LoadTrayIcon(),
            Visibility = Visibility.Visible,
            MenuActivation = PopupActivationMode.RightClick,
        };

        _tray.TrayMouseDoubleClick += (_, _) => ShowSettings();
        _tray.TrayLeftMouseUp += (_, _) => ShowSettings();
        _tray.ContextMenu = BuildTrayMenu();
    }

    private static System.Drawing.Icon? LoadTrayIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/lumn.ico", UriKind.Absolute);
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
        menu.Items.Add(Item("Quit Lumn", Quit));

        // Rebuild the dynamic parts each time the menu opens, so the display list and every
        // tick reflect the current state rather than the state at startup.
        menu.Opened += (_, _) => RefreshTrayMenu(menu, musicRoot, animationRoot, displayRoot, pauseItem);

        return menu;
    }

    private void RefreshTrayMenu(
        ContextMenu menu, MenuItem musicRoot, MenuItem animationRoot,
        MenuItem displayRoot, MenuItem pauseItem)
    {
        pauseItem.IsChecked = _userPaused;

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

        // Save synchronously on the way out; a pending debounce would otherwise be lost.
        _store.Save(_settings);

        _watcher?.Dispose();
        _analyzer.Dispose();
        _controller.Dispose();

        _tray?.Dispose();
    }
}
