# Testing

## Automated

```bash
dotnet test
```

**81 tests, all passing.** Covers the logic that can be tested without hardware: colour conversion,
envelope followers, FFT bin placement, beat detection against synthetic signals, configuration
round-tripping, display target resolution, thickness mapping, and the lighting engine.

Rendering and audio capture need a real GPU and a real sound device, so they are covered by the
manual checklist below and by the end-to-end verification already carried out.

## Verification carried out

Everything in this section was actually run and observed, on Windows 11 build 26200 with Intel
Iris Xe graphics driving a single 1920×1200 panel at 150% scaling.

### Rendering

| Check | Result |
|---|---|
| Display enumerated in physical pixels | ✅ `1920 × 1200, 60 Hz, 150% scaling, primary` — correct, where a non-DPI-aware process would report 1280×800 |
| Hardware Direct3D device | ✅ Intel Iris Xe, feature level 11_1, no WARP fallback |
| Overlay window created and composited | ✅ Verified by DXGI Desktop Duplication capture of the composited desktop |
| Glow actually visible | ✅ Sampled a 12 px strip inside each edge: top R119 G79 B234 (violet, matching `#7C3AED`), right R57 G167 B216 (cyan, matching `#06B6D4`) |
| Gradient travels around the perimeter | ✅ Violet on the top and left transitioning to cyan on the right, with no seam at the wrap point |
| Centre of the screen untouched | ✅ Centre 120×120 sample reads the unmodified desktop behind it |
| **Click-through** | ✅ A harness places a target window under each edge, forces the overlay above it, then synthesises a click: **5 of 5 probes reach the window beneath**. Was 0 of 5 before the `WS_EX_LAYERED` fix. |
| **Corners evenly lit** | ✅ Walking in from a corner along the top edge reads 141 → 100 with no dip. Corners sit ~14% brighter than mid-edge, which is what two contributing edges should look like. |
| Frame pacing | ✅ Locked 60.0 fps against a 60 Hz panel |
| Dirty-frame suppression | ✅ 60 fps while animating, **0 fps** on switching to Static — no frames presented at all |
| Clean shutdown | ✅ No leaked windows or device warnings |

### Audio

Verified end to end against a generated 14-second test signal — an 80 Hz sine plus a broadband
click every 500 ms (120 BPM) — played through the real default output device.

| Check | Result |
|---|---|
| Loopback attaches to the output device | ✅ `Speakers (2- Realtek(R) Audio)`, 48 kHz, 2 ch, 32-bit float |
| Microphone never opened | ✅ No microphone indicator appears; only `WasapiLoopbackCapture` is ever constructed |
| Silence reported as no signal | ✅ `HasSignal=false` with all bands at 0.000 before playback |
| Band split correct | ✅ 80 Hz tone → bass peaked **0.945**, mid 0.501, treble 0.530 (treble from the click, as expected) |
| Beat detection | ✅ 17 beats over ~9.5 s, median gap **0.509 s** → 117.8 BPM against a 120 BPM source |
| No phantom beats on tonal audio | ✅ A sustained 440 Hz sine, an 80 Hz drone and white noise each produce **zero** beats |
| Smooth release on silence | ✅ Level decayed 0.135 → 0.015 → 0.002 → 0.000 over ~2.4 s rather than cutting |
| Signal reaches the light | ✅ Live meters in the settings UI read Level 76%, Bass 83%, Mid 26%, Treble 26%, Beat 53% during playback |

### Performance

CPU averaged over the sampling window, normalised across 12 logical processors.

| State | CPU | Working set | Private |
|---|---|---|---|
| Idle: tray only, static light, music sync off | **0.12%** | 144 MB | 100 MB |
| Music reactive, audio playing, 60 fps | **0.54%** | 166 MB | 117 MB |
| Tray only, default breathing animation | 0.75% | 165 MB | 119 MB |
| Settings window open, animating, live meters | 1.31% | 225 MB | 162 MB |

Working set held steady across a 35-second hold with no growth.

### A rejected experiment

A glassmorphic treatment was built and then removed. Frosted panels need something coloured
behind them to refract, so it came with an animated aurora backdrop in the user's own lighting
colours. Measured with the settings window open:

| | CPU | Working set |
|---|---|---|
| Aurora and glass | 3.05% | 396 MB |
| Neither | 1.57% | 246 MB |

The aurora alone cost roughly 1.5% CPU and 150 MB. Caching the gradient brushes and throttling
the redraw to 25 Hz changed nothing, because the cost was not the drawing: subscribing to
`CompositionTarget.Rendering` forces WPF to run a full render pass every frame whether or not
anything has changed, and that subscription was the expense.

It was removed rather than optimised further. This is a utility whose entire proposition is that
it costs nothing to leave running; more than doubling the cost of the settings window for a
decorative backdrop is the wrong trade. Glass is deferred to the now-playing surface, where
album art behind the panel gives it something to justify itself with.

The tactile control treatment — recessed slider grooves, raised caps, the rotary Glow dial — was
kept. Those are static gradients with no per-frame cost, and the numbers above include them.

### Application

| Check | Result |
|---|---|
| Starts to tray, lighting begins immediately | ✅ |
| `--minimised` suppresses the settings window | ✅ |
| Single instance enforced | ✅ Second launch reports the app is already running and exits |
| Closing the settings window keeps lighting running | ✅ Window hides; tray icon and overlay persist |
| Settings persist across restart | ✅ `config.json` written atomically, reloaded correctly |
| Fullscreen false positives | ✅ Fixed — shell surfaces are filtered by window class and owning process |
| No unhandled exceptions | ✅ Clean log across repeated runs |

## Manual checklist

Things that need hardware or situations not available on the development machine. Run these
before any release.

### Displays

- [ ] Two monitors at different resolutions: the light lands on the right one with correct bounds
- [ ] Two monitors at **different DPI scaling** (e.g. 100% and 150%) — the most likely source of
      geometry bugs
- [ ] "All displays" lights every monitor
- [ ] Unplug the selected monitor while running: falls back to primary, does not crash
- [ ] Plug it back in: the stored choice is restored
- [ ] Change resolution while running: overlay resizes to match
- [ ] Change scaling while running: overlay stays on the physical edge
- [ ] Rotate a display to portrait
- [ ] A 120 Hz or 144 Hz panel: pacing follows the higher refresh rate
- [ ] Extend/duplicate via Win+P

*Partially testable here:* the machine has an inactive "Vivi Display Adapter" virtual display that
can be enabled as a second monitor.

### Audio

- [ ] Spotify desktop
- [ ] YouTube in a browser
- [ ] Bluetooth headphones: connect mid-playback, confirm capture follows within a second or two
- [ ] USB audio interface
- [ ] Switch the default output device in Windows while music plays
- [ ] Disable all audio devices: reports "No audio output device found", light runs in idle mode
- [ ] Re-enable a device: capture resumes without a restart
- [ ] System muted: treated as silence, idle behaviour engages
- [ ] Very quiet track: raising audio sensitivity brings it back

### Power and session

- [ ] Unplug mains: frame rate and glow drop to the battery profile
- [ ] Plug back in: full quality returns
- [ ] Battery below the low threshold with "pause on low battery" on: light turns off
- [ ] Lock the session (Win+L): rendering stops; unlock restores it
- [ ] Sleep and wake: overlay recovers, device is recreated if it was lost
- [ ] Hibernate and resume

### Fullscreen

- [ ] Exclusive-fullscreen game: light pauses
- [ ] Borderless-windowed game: light pauses under "Any fullscreen app"
- [ ] Under "Games only", a borderless-windowed *non*-game does not pause it
- [ ] Fullscreen video in a browser
- [ ] Under "Never pause", nothing pauses
- [ ] A maximised ordinary window never counts as fullscreen
- [ ] Alt-Tab out of a game: light returns

### Interface

- [ ] Every slider updates the preview and the real overlay with no visible latency
- [ ] Colour wheel and hex box stay in sync in both directions
- [ ] An invalid hex string shows the error border and does not corrupt the colour
- [ ] Tray menu ticks reflect the current mode
- [ ] "Start with Windows" survives a reboot
- [ ] Reset to defaults restores everything but leaves the startup entry alone
- [ ] Keyboard-only navigation reaches every control, with a visible focus ring
- [ ] Drag the settings window between monitors of different DPI: layout and preview stay sharp

### Endurance

- [ ] Leave it running for eight hours: memory flat, no handle growth, no log spam
