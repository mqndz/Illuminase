using System.Diagnostics;
using Illuminase.Core;
using Illuminase.Core.Audio;
using Illuminase.Core.Colors;
using Illuminase.Core.Displays;
using Illuminase.Core.Settings;
using static Illuminase.Rendering.Interop.NativeMethods;

namespace Illuminase.Rendering;

/// <summary>
/// Owns the render thread, the graphics device, and one overlay window plus surface per
/// targeted display.
///
/// Frame pacing is driven by the swapchain frame-latency waitable object rather than a
/// timer, so the loop blocks until the compositor is ready for the next frame and never
/// spins. When nothing is animating it stops presenting altogether and waits on an event
/// instead, which is what keeps idle cost near zero.
/// </summary>
public sealed class OverlayController : IDisposable
{
    private sealed class Target : IDisposable
    {
        public required OverlayWindow Window { get; init; }
        public required GlowSurface Surface { get; init; }
        public required string DeviceName { get; init; }
        public int AppliedRegionThickness { get; set; } = -1;

        public void Dispose()
        {
            Surface.Dispose();
            Window.Dispose();
        }
    }

    private readonly LightingEngine _engine = new();
    private readonly List<Target> _targets = [];
    private readonly Lock _stateLock = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEventSlim _stopped = new(false);

    private Thread? _renderThread;
    private GraphicsDevice? _gfx;
    private volatile bool _running;
    private volatile bool _rebuildRequested = true;
    private volatile bool _disposed;

    /// <summary>
    /// True once the settled frame has been presented while idle, so the loop does not keep
    /// re-presenting an identical image. Cleared as soon as anything starts moving again.
    /// </summary>
    private bool _idleFramePresented;

    // Guarded by _stateLock.
    private IlluminaseSettings _settings = IlluminaseSettings.Default;
    private AudioSignal _audio = AudioSignal.Silent;
    private IReadOnlyList<DisplayInfo> _displays = [];
    private bool _onBattery;
    private bool _paused;
    private RgbColor? _mediaPrimary;
    private RgbColor? _mediaSecondary;

    /// <summary>Raised on the render thread when the device is lost and rebuilt.</summary>
    public event Action? DeviceRecreated;

    // -- Live preview ---------------------------------------------------------------------
    // The settings window hosts the same renderer in a child window. Requests arrive from
    // the UI thread and are applied on the render thread, because the D3D context and the
    // DirectComposition device both belong to it.

    private readonly Lock _previewLock = new();
    private nint _pendingPreviewHwnd;
    private int _pendingPreviewWidth;
    private int _pendingPreviewHeight;
    private bool _previewAttachRequested;
    private bool _previewDetachRequested;
    private bool _previewResizeRequested;

    private GlowSurface? _previewSurface;

    /// <summary>
    /// Attaches a preview surface to a child window owned by the settings UI.
    /// Safe to call from the UI thread.
    /// </summary>
    public void AttachPreview(nint hwnd, int width, int height)
    {
        lock (_previewLock)
        {
            _pendingPreviewHwnd = hwnd;
            _pendingPreviewWidth = width;
            _pendingPreviewHeight = height;
            _previewAttachRequested = true;
            _previewDetachRequested = false;
        }
        Wake();
    }

    /// <summary>
    /// Gates preview rendering on whether it is actually on screen. Collapsing the Lighting
    /// page leaves the surface attached, and drawing into a hidden surface every frame is
    /// pure waste for as long as the settings window stays open.
    /// </summary>
    public void SetPreviewVisible(bool visible)
    {
        _previewVisible = visible;
        Wake();
    }

    private volatile bool _previewVisible = true;

    public void ResizePreview(int width, int height)
    {
        lock (_previewLock)
        {
            _pendingPreviewWidth = width;
            _pendingPreviewHeight = height;
            _previewResizeRequested = true;
        }
        Wake();
    }

    /// <summary>
    /// Releases the preview surface. Must complete before the host destroys its window, or
    /// the swapchain would outlive the HWND it composites into.
    /// </summary>
    public void DetachPreview()
    {
        lock (_previewLock)
        {
            _previewDetachRequested = true;
            _previewAttachRequested = false;
        }
        Wake();

        // Give the render thread a moment to actually let go. A short bounded wait rather
        // than a handshake: worst case the surface is torn down on the next frame anyway.
        for (var i = 0; i < 20 && _previewSurface is not null; i++) Thread.Sleep(10);
    }

    /// <summary>
    /// Applies any pending preview request. Called on the render thread only.
    /// Returns true if the preview surface changed, so the caller knows to draw a frame.
    /// </summary>
    private bool ServicePreviewRequests()
    {
        nint hwnd;
        int width, height;
        bool attach, detach, resize;

        lock (_previewLock)
        {
            hwnd = _pendingPreviewHwnd;
            width = _pendingPreviewWidth;
            height = _pendingPreviewHeight;
            attach = _previewAttachRequested;
            detach = _previewDetachRequested;
            resize = _previewResizeRequested;

            _previewAttachRequested = false;
            _previewDetachRequested = false;
            _previewResizeRequested = false;
        }

        if (detach)
        {
            _previewSurface?.Dispose();
            _previewSurface = null;
            return true;
        }

        if (attach && _gfx is not null && hwnd != nint.Zero)
        {
            _previewSurface?.Dispose();
            _previewSurface = GlowSurface.Create(_gfx, hwnd, width, height, topmost: false, opaqueBackground: true);
            return true;
        }

        if (resize && _previewSurface is not null)
        {
            _previewSurface.Resize(width, height);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Draws the settings preview.
    ///
    /// The master pause multiplier is divided back out, because the preview answers "what
    /// do these settings look like", not "what is on screen right now". Someone opening
    /// settings while the light is paused should still see their colours.
    /// </summary>
    private void RenderPreview(in LightingFrame frame, IlluminaseSettings settings, bool onBattery)
    {
        if (_previewSurface is null || _gfx is null || !_previewVisible) return;

        var master = Math.Max(_engine.LastMasterIntensity, 0.001f);
        var previewFrame = frame with
        {
            Intensity = Math.Clamp(frame.Intensity / master, 0f, 1f),
        };

        _previewSurface.Render(previewFrame, 1);
        _gfx.Commit();
    }

    /// <summary>Adapter description once the device exists, for the About page.</summary>
    public string? AdapterName => _gfx?.AdapterName;

    public bool IsSoftwareRenderer => _gfx?.IsSoftwareRenderer ?? false;

    /// <summary>Most recent measured frame rate, for the Performance page.</summary>
    public double MeasuredFps { get; private set; }

    public void Start()
    {
        if (_running) return;
        _running = true;

        _renderThread = new Thread(RenderLoop)
        {
            IsBackground = true,
            Name = "Illuminase.Render",
            // Above normal so a busy foreground application cannot make the light stutter,
            // but not time-critical: the light is never more important than the user's work.
            Priority = ThreadPriority.AboveNormal,
        };
        _renderThread.SetApartmentState(ApartmentState.STA);
        _renderThread.Start();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        Wake();
        _stopped.Wait(TimeSpan.FromSeconds(3));
    }

    // -- State updates, callable from any thread ------------------------------------------

    public void UpdateSettings(IlluminaseSettings settings)
    {
        lock (_stateLock)
        {
            var displayChanged =
                _settings.Display.Target != settings.Display.Target ||
                _settings.Display.SelectedDeviceName != settings.Display.SelectedDeviceName;

            var gpuChanged = _settings.Performance.GpuAcceleration != settings.Performance.GpuAcceleration;

            _settings = settings;
            if (displayChanged || gpuChanged) _rebuildRequested = true;
        }
        Wake();
    }

    public void UpdateDisplays(IReadOnlyList<DisplayInfo> displays)
    {
        lock (_stateLock)
        {
            _displays = displays;
            _rebuildRequested = true;
        }
        Wake();
    }

    public void UpdateAudio(in AudioSignal signal)
    {
        lock (_stateLock) _audio = signal;
        Wake();
    }

    /// <summary>
    /// Overrides the configured lighting colours with an album-art palette, or clears the
    /// override back to the configured colours when either argument is null. Mirrors
    /// <see cref="UpdateAudio"/>: callable from any thread, applied on the next frame.
    /// </summary>
    public void UpdateMediaColors(RgbColor? primary, RgbColor? secondary)
    {
        lock (_stateLock)
        {
            _mediaPrimary = primary;
            _mediaSecondary = secondary;
        }
        Wake();
    }

    public void SetOnBattery(bool onBattery)
    {
        lock (_stateLock) _onBattery = onBattery;
        Wake();
    }

    /// <summary>
    /// Pauses or resumes the lighting. Pausing fades to nothing over the master intensity
    /// follower rather than cutting, and only stops rendering once the fade has finished.
    /// </summary>
    public void SetPaused(bool paused)
    {
        lock (_stateLock) _paused = paused;
        _engine.TargetMasterIntensity = paused ? 0f : 1f;
        Wake();
    }

    // -- Render thread ---------------------------------------------------------------------

    private void RenderLoop()
    {
        var clock = Stopwatch.StartNew();
        var lastTicks = clock.ElapsedTicks;
        var fpsWindowStart = lastTicks;
        var framesInWindow = 0;
        var topmostCheckAccumulator = 0f;

        try
        {
            _gfx = CreateDevice();
        }
        catch (Exception ex)
        {
            Log.Error("Could not initialise the graphics device; lighting is unavailable.", ex);
            _stopped.Set();
            return;
        }

        while (_running)
        {
            try
            {
                IlluminaseSettings settings;
                AudioSignal audio;
                bool onBattery, paused;
                RgbColor? mediaPrimary, mediaSecondary;

                lock (_stateLock)
                {
                    settings = _settings;
                    audio = _audio;
                    onBattery = _onBattery;
                    paused = _paused;
                    mediaPrimary = _mediaPrimary;
                    mediaSecondary = _mediaSecondary;
                }

                if (_rebuildRequested)
                {
                    _rebuildRequested = false;
                    RebuildTargets(settings);
                }

                PumpMessages();

                var previewChanged = ServicePreviewRequests();
                if (previewChanged) _idleFramePresented = false;

                var nowTicks = clock.ElapsedTicks;
                var dt = (float)((nowTicks - lastTicks) / (double)Stopwatch.Frequency);
                lastTicks = nowTicks;

                var frame = _engine.Advance(settings, audio, dt, onBattery, mediaPrimary, mediaSecondary);

                var lightingOff = !settings.General.LightingEnabled;
                var fullyFaded = frame.Intensity <= 0.001f;

                // Nothing to draw and nothing in motion: sleep on the wake event instead of
                // burning a frame. This is the idle path, and it is the reason a static glow
                // costs approximately no CPU.
                if (!_engine.NeedsContinuousRendering && !_rebuildRequested)
                {
                    if (lightingOff || (paused && fullyFaded))
                        SetTargetsVisible(false);

                    // Present the settled frame once, then stop. DWM keeps compositing it
                    // for free, so a static glow costs nothing from here on.
                    if (!_idleFramePresented)
                    {
                        RenderOnce(frame, settings, onBattery);
                        _idleFramePresented = true;
                    }

                    MeasuredFps = 0;
                    framesInWindow = 0;
                    _wake.WaitOne(250);
                    lastTicks = clock.ElapsedTicks;
                    fpsWindowStart = lastTicks;
                    continue;
                }

                _idleFramePresented = false;

                if (lightingOff || (paused && fullyFaded))
                {
                    SetTargetsVisible(false);

                    // The preview must keep drawing even while the overlay is off. Someone
                    // who opens settings to re-enable the light needs to see what they are
                    // about to turn on, not a black rectangle.
                    RenderPreview(frame, settings, onBattery);

                    MeasuredFps = 0;
                    framesInWindow = 0;
                    var waitMs = _previewSurface is not null ? 33 : 250;
                    _wake.WaitOne(waitMs);
                    lastTicks = clock.ElapsedTicks;
                    fpsWindowStart = lastTicks;
                    continue;
                }

                SetTargetsVisible(true);

                // Reassert topmost roughly once a second. Other applications setting
                // themselves topmost can push the overlay down the z-order, and this is far
                // cheaper than watching for foreground changes.
                topmostCheckAccumulator += dt;
                if (topmostCheckAccumulator >= 1.0f)
                {
                    topmostCheckAccumulator = 0f;
                    foreach (var target in _targets) target.Window.RestoreTopmost();
                }

                if (!RenderOnce(frame, settings, onBattery))
                {
                    RecreateDevice();
                    lastTicks = clock.ElapsedTicks;
                    continue;
                }

                framesInWindow++;
                var windowSeconds = (nowTicks - fpsWindowStart) / (double)Stopwatch.Frequency;
                if (windowSeconds >= 1.0)
                {
                    MeasuredFps = framesInWindow / windowSeconds;
                    framesInWindow = 0;
                    fpsWindowStart = nowTicks;
                }

                WaitForNextFrame(settings, onBattery);
            }
            catch (Exception ex)
            {
                // A single bad frame must never take the application down. Back off briefly
                // so a persistent fault cannot become a hot loop filling the log.
                Log.Error("Unhandled error in the render loop; continuing.", ex);
                Thread.Sleep(250);
                lastTicks = clock.ElapsedTicks;
            }
        }

        DisposeTargets();
        _previewSurface?.Dispose();
        _previewSurface = null;
        _gfx?.Dispose();
        _gfx = null;
        _stopped.Set();
    }

    private GraphicsDevice CreateDevice()
    {
        bool preferHardware;
        lock (_stateLock) preferHardware = _settings.Performance.GpuAcceleration;
        return new GraphicsDevice(preferHardware);
    }

    private bool RenderOnce(in LightingFrame frame, IlluminaseSettings settings, bool onBattery)
    {
        if (_gfx is null) return true;

        // The preview is drawn even when there are no overlay targets, so a user with the
        // lighting pointed at a disconnected monitor still gets a working settings page -
        // but only when it is actually on screen.
        var drewPreview = false;
        if (_previewSurface is not null && _previewVisible)
        {
            var master = Math.Max(_engine.LastMasterIntensity, 0.001f);
            _previewSurface.Render(
                frame with { Intensity = Math.Clamp(frame.Intensity / master, 0f, 1f) }, 1);
            drewPreview = true;
        }

        if (_targets.Count == 0)
        {
            if (drewPreview) _gfx.Commit();
            return true;
        }

        var syncInterval = onBattery && settings.Performance.OptimizeForBattery ? 2 : 1;
        var ok = true;

        foreach (var target in _targets)
        {
            if (!target.Surface.Render(frame, syncInterval)) ok = false;

            // Keep the window region in step with the band depth so the cut-out centre
            // always matches what the shader draws.
            var thicknessPx = LightingFrame.ThicknessToPixels(
                frame.Thickness, Math.Min(target.Surface.Width, target.Surface.Height));

            if (thicknessPx != target.AppliedRegionThickness)
            {
                target.Window.SetPerimeterRegion(thicknessPx);
                target.AppliedRegionThickness = thicknessPx;
            }
        }

        // One commit for all displays, so a multi-monitor update lands atomically instead of
        // tearing across monitors.
        _gfx.Commit();

        if (_gfx.IsDeviceLost()) return false;
        return ok;
    }

    /// <summary>
    /// Blocks until the compositor is ready for another frame.
    ///
    /// The waitable object is the correct mechanism: it self-paces to the display refresh
    /// with no timer, no polling and no spinning. The FPS limit is applied on top as an
    /// additional sleep only when the user has asked for a rate below the refresh rate.
    /// </summary>
    private void WaitForNextFrame(IlluminaseSettings settings, bool onBattery)
    {
        var target = _targets.FirstOrDefault();
        var waitable = target?.Surface.FrameLatencyWaitableObject ?? nint.Zero;

        var fpsLimit = onBattery && settings.Performance.OptimizeForBattery
            ? settings.Performance.BatteryFpsLimit
            : settings.Performance.FpsLimit;

        if (waitable != nint.Zero)
        {
            WaitForSingleObject(waitable, 100);

            // A cap below the refresh rate needs an extra sleep; above it, the waitable
            // already provides the correct pacing on its own.
            if (fpsLimit > 0 && fpsLimit < 240)
            {
                var extraMs = 1000.0 / fpsLimit - 1000.0 / 60.0;
                if (extraMs > 1) Thread.Sleep((int)extraMs);
            }
        }
        else
        {
            var ms = fpsLimit > 0 ? Math.Max(1, 1000 / fpsLimit) : 16;
            Thread.Sleep(ms);
        }
    }

    /// <summary>
    /// Drains the message queue for the overlay windows.
    ///
    /// The windows are created on this thread, so this thread owns them and must pump. A
    /// window whose thread never pumps is eventually treated as hung by the system, which
    /// causes DWM to ghost it.
    /// </summary>
    private static void PumpMessages()
    {
        while (PeekMessageW(out var msg, nint.Zero, 0, 0, PM_REMOVE))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private void RebuildTargets(IlluminaseSettings settings)
    {
        DisposeTargets();

        if (_gfx is null) return;

        IReadOnlyList<DisplayInfo> displays;
        lock (_stateLock) displays = _displays;

        if (displays.Count == 0)
        {
            Log.Warn("No displays available; the overlay has nothing to cover.");
            return;
        }

        var wanted = DisplayEnumerator.ResolveTargets(displays, settings.Display);

        foreach (var display in wanted)
        {
            var window = OverlayWindow.Create(display);
            if (window is null) continue;

            var surface = GlowSurface.Create(
                _gfx, window.Handle, display.Bounds.Width, display.Bounds.Height, topmost: true);

            if (surface is null)
            {
                window.Dispose();
                continue;
            }

            _targets.Add(new Target
            {
                Window = window,
                Surface = surface,
                DeviceName = display.DeviceName,
            });
        }

        Log.Info($"Overlay rebuilt across {_targets.Count} display(s).");
    }

    private void SetTargetsVisible(bool visible)
    {
        foreach (var target in _targets) target.Window.SetVisible(visible);
    }

    private void RecreateDevice()
    {
        Log.Warn("Recreating the graphics device after device loss.");

        DisposeTargets();
        _gfx?.Dispose();
        _gfx = null;

        // A driver reset takes a moment to settle; retrying immediately usually fails again.
        Thread.Sleep(500);

        try
        {
            _gfx = CreateDevice();
            _rebuildRequested = true;
            _engine.Reset();
            DeviceRecreated?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error("Failed to recreate the graphics device; retrying shortly.", ex);
            Thread.Sleep(2000);
            _rebuildRequested = true;
        }
    }

    private void DisposeTargets()
    {
        foreach (var target in _targets) target.Dispose();
        _targets.Clear();
    }

    /// <summary>
    /// Wakes the render thread. Safe to call after disposal, because teardown callbacks can
    /// arrive late: WPF destroys the settings window's preview host during dispatcher
    /// shutdown, which is after AppHost has already disposed this controller.
    /// </summary>
    private void Wake()
    {
        if (_disposed) return;

        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
            // Raced with Dispose on another thread. Nothing left to wake.
        }
    }

    public void Dispose()
    {
        // Stop() first, while the handle is still live -- it needs Wake() to get the render
        // thread out of its wait. Only then is it safe to mark the controller disposed.
        Stop();
        _disposed = true;
        _wake.Dispose();
        _stopped.Dispose();
    }
}
