# Testing

## Automated

```bash
dotnet test
```

**147 tests, all passing.** Covers the logic that can be tested without hardware: colour
conversion, envelope followers, FFT bin placement, beat detection against synthetic signals,
configuration round-tripping, display target resolution, thickness mapping, the lighting engine
(including album-art colour overrides), album-art palette extraction against synthetic pixel
buffers, and profile save/load/delete.

The music-reactive visualiser is tested against the behaviour asked of it rather than its
implementation: that a quiet passage still moves the edge, that the perimeter does not move as one
piece, that repeated transients build to a larger peak than an isolated one and then release, that
hits far apart do not accumulate, that the styles differ measurably, and that the field stays
bounded and finite under hostile input.

Two things reach further than the rest:

- **The shader is compiled.** `Glow.hlsl` is compiled at runtime through `D3DCompile`, so a syntax
  error survives `dotnet build` and only appears when someone launches the app. A test compiles both
  entry points, and another checks that the HLSL constant buffer still has as many floats in it as
  the struct that feeds it.
- **The shader is rendered.** `ShaderRenderTests` creates a WARP device — a software rasteriser, so
  no graphics hardware is needed — draws the glow to an offscreen target and inspects the pixels.
  This exists because the first version of the perimeter field creased visibly along all four corner
  diagonals, and nothing that only looks at the values going into the shader could have caught it.

Audio capture and the composited overlay still need real hardware, so they are covered by the manual
checklist below and by the end-to-end verification already carried out.

### Driving the visualiser by hand

```bash
dotnet run --project src/Illuminase.App -- --dev
```

Adds a **Visualiser test** card to the Music page: simulated audio in place of the analyser, an
energy slider, and a **Peak** button that fires one strong transient. Pressing it three times in
quick succession is the check that matters — the response should build with each press and then
settle, rather than repeating the same flash three times. Nothing on the card is persisted.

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

### Liquid-glass notch rendering (superseded)

The D3D11/D3DImage notch renderer these rows verify **no longer exists**. It was replaced by a
pure-WPF morph; see "Hover-reveal notch" below for the current checks and
`docs/DESIGN_OVERHAUL.md` section 6 for why. The rows are kept because the spike results they
record are still true of the technique, and worth knowing if a D3DImage bridge is ever wanted
again for something else.

Verified on the same machine (Intel Iris Xe, 1920×1200 @ 150% scaling) as part of the
premium liquid-glass UI overhaul.

| Check | Result |
|---|---|
| D3DImage/D3D9Ex shared-handle bridge (the plan's step-0 spike) | ✅ A standalone D3D11-rendered surface, opened through `D3D9Interop` and presented via `D3DImage` inside a `WindowChrome` + Mica window, rendered correctly with ordinary WPF siblings (a `Border`/`TextBlock`/`Button`) layered on top and no airspace corruption |
| Shared-texture pixel content correct | ✅ Read back the D3D11 render target directly (bypassing the D3D9 bridge): a fully-settled frame showed the expected Oklab-tinted glass colour inside the rounded-rect boundary and `(0,0,0,0)` fully transparent outside a corner, confirming the SDF shape and premultiplied alpha are correct |
| Mouse input reaches WPF through the D3DImage layer | ✅ A UI-Automation `Invoke()` on a button layered over the live D3D surface fired its `Click` handler |
| Real integration: `MorphController` on `OverlayController`'s render thread | ✅ Compiles and runs; `dotnet test` (105/105) unaffected |
| Notch dwell/emerge, real media session | ✅ Played a real track (SMTC session from a browser), minimized the Now Playing window to arm the notch, hovered the hot zone: the panel window appeared (`Illuminase — notch`, correct bounds) with live artwork/title/artist/transport, past the dwell delay |
| Panel edge antialiasing | ✅ Sampled a 2-3px soft gradient at the shape's left edge (not a hard 1px clip), consistent with the shader's analytic antialiasing rather than a flat `Border` corner radius |
| Idle cost | Never re-measured with the notch open-and-idle. The renderer was retired before that happened |

### Hover-reveal notch (current)

The pure-WPF morph that replaced the above. Verified on the same machine (Intel Iris Xe,
1920×1200 @ 150% scaling), driven by a real SMTC session from a browser, with
`ILLUMINASE_LOG_LEVEL=Debug` tracing every state transition.

| Check | Result |
|---|---|
| Collapsed capsule | ✅ On screen whenever a track is playing, flush with the top edge, square top corners, rounded bottom, artwork thumbnail left and waveform right |
| Expand on hover | ✅ `Idle -> Pending -> Open`, ~80 ms from cursor arrival to expansion (the 70 ms dwell); artwork, title, artist and transport all in place |
| **Collapse when the cursor leaves** | ✅ `Open -> Closing -> Idle` in 248 ms (the 250 ms debounce), repeatedly. This is the defect that prompted the rewrite — see `docs/DESIGN_CORRECTION.md` section 8 and the note there |
| Content travels with the geometry | ✅ A frame captured mid-collapse shows the artwork already shrinking and moving while the shape is still large, rather than content appearing only once the shape has settled |
| Per-pixel click-through | ✅ `WindowFromPoint` inside the drawn capsule returns Illuminase; the same 498×176 window's transparent regions return the windows underneath (explorer, WindowsTerminal). The always-on-top window only swallows clicks where it is visible |
| Cost | ✅ Within measurement noise. Capsule visible and idle measured **lower** than the same build with the notch disarmed (0.52% vs 0.65% of 12 cores), i.e. the difference is other subsystems, not the notch. Note this is a Debug build with audio capture running, not the configuration the 0.12% figure below was measured in |
| Throttling regression found while measuring | `FullscreenDetector.Detect()` resolves the foreground window's process name; calling it on the 60 ms notch tick cost ~0.4 percentage points on its own. It is now sampled once a second |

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
| Normal launch opens the Now Playing window; `--minimised` suppresses it | ✅ |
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

### Media / now playing

- [ ] Spotify desktop: title, artist, album and artwork appear within about a second of a track change
- [ ] Play / Pause / Next / Previous on the Music page actually control Spotify's transport
- [ ] The floating now-playing card (Music > Show now-playing card) shows the same information and its transport buttons work identically
- [ ] YouTube (or another site) playing in a browser: title and artwork appear via the browser's own SMTC registration
- [ ] Spotify and a browser both playing: switching which one is the active session updates the display
- [ ] Close every media app: falls back to "Nothing playing"; the light reverts to configured colours without a crash
- [ ] A source with no exposed artwork (e.g. some web radio): "Use album artwork colours" gracefully falls back to configured colours instead of a blank or stuck glow
- [ ] Toggle "Override album colours" while a track with strong artwork colours is playing: the light reverts to the manual colours immediately
- [ ] A very large or animated thumbnail does not make the UI hang while decoding
- [ ] Drag the floating now-playing card; confirm it stays topmost and survives a display change

### Profiles

- [ ] Apply each of the five seeded profiles (Gaming, Spotify, Work, Chill, Minimal) from the Profiles page: settings and the live overlay change to match
- [ ] Apply a profile from the tray "Profiles" submenu without opening the settings window
- [ ] Save the current settings as a new custom profile, then delete it
- [ ] Switching profile while music is playing eases smoothly rather than snapping or glitching
- [ ] Restarting the app restores the profile that was last applied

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

### Liquid glass / motion

The premium liquid-glass UI overhaul (design tokens, spring motion, hover-reveal, magnetic
buttons, cursor-aware lighting, and the notch's GPU liquid morph). See
`docs/DESIGN_OVERHAUL.md` for the design system this checks against.

Set `ILLUMINASE_LOG_LEVEL=Debug` before launching to log every notch state transition, whether the
cursor watch is running, and the hot-zone rectangle. The collapsed capsule is now visible at rest,
so "it never armed" is obvious on screen - but the log is still what separates "the cursor was
never seen as inside" from "it was seen, and the animation did not run", which is exactly the
distinction the collapse defect turned on.

- [ ] Notch resting state: with a track playing and Illuminase not in the foreground, the collapsed
      capsule sits at the top-centre of the primary display, flush with the edge, showing the
      artwork thumbnail and the waveform. It is a permanent resting state now, not a hidden one
- [ ] Notch arming: it appears whenever a track is playing **and Illuminase is not the foreground
      window**. Click on another application first - the notch stays deliberately dormant while
      Illuminase itself is the app in use, so testing it with the Illuminase window focused proves nothing
- [ ] Notch hides for fullscreen: play a video fullscreen, or launch a borderless-fullscreen game.
      The capsule must disappear entirely rather than float over it
- [ ] Notch does not steal clicks: click a maximised browser's tab strip immediately beside the
      capsule; it must respond normally. Only the drawn capsule itself is hit-testable - the rest
      of the notch window is transparent and passes mouse messages straight through
- [ ] Notch dwell-in: sweeping the cursor quickly across the top of the screen does **not** expand it
- [ ] Notch expansion: width, height and corner radius grow together as one object, with the
      artwork, text and transport travelling with the shape - not fading in after it has settled
- [ ] Notch stays expanded while the cursor moves down into the panel to reach a transport button
- [ ] **Notch collapses when the cursor moves away**, within about a quarter second. With
      `ILLUMINASE_LOG_LEVEL=Debug` the log must show `Open -> Closing -> Idle`. This is the defect that
      prompted the rewrite; a build where the log stops at `Closing` has regressed it
- [ ] Notch reversal: sweep the cursor in and straight back out, repeatedly and at speed. The
      motion must stay continuous - each reversal picks up from wherever the shape had reached,
      never snapping back to a start size
- [ ] Notch transport buttons work and do **not** steal foreground focus from the app you were using
- [ ] Notch on a scaled display: confirm placement and size on the primary display's actual DPI,
      then change the scaling while the app is running - it must reposition rather than drift
- [ ] Hover-reveal expands smoothly on every icon-dock button (palette, waveform, lightbulb, all three display buttons) and the label text matches each button's function
- [ ] Magnetic follow on the Play/Pause hero button and the Settings pill - subtle, not distracting; releases with a small spring on mouse-leave
- [ ] Cursor-glow tracking on the album art border and icon-dock buttons - the highlight follows the pointer smoothly
- [ ] Track-change transition: album art scales/blurs through the swap rather than snapping; title/artist settle in with a small pulse
- [ ] Play/Pause icon crossfades rather than swapping instantly
- [ ] Lightbulb toggle's "on" state reads as lit-from-inside (`GlassActive`), not just a flat colour change
- [ ] Reduced Motion (General settings page): with it on, verify every item above collapses to an instant or simple fade. The notch now honours this properly - `SetExpanded` jumps straight to the target state - which the retired GPU spring never did
- [ ] Re-run the Performance measurements below with the capsule visible and idle, cursor not moving. Now that the notch is an ordinary WPF window rather than a second consumer of the render thread, this should track the pre-overhaul numbers; the waveform bars are the only thing that animates at rest, and they stop as soon as playback pauses

### Endurance

- [ ] Leave it running for eight hours: memory flat, no handle growth, no log spam

### Installer

- [ ] `scripts/build-installer.ps1` completes with no admin/UAC prompt
- [ ] The resulting `Setup.exe` installs per-user with no elevation prompt
- [ ] A Start Menu shortcut is created and launches the app with the correct icon
- [ ] "Start with Windows" in-app still writes the same `HKCU\...\Run` key after an installed launch
- [ ] Uninstalling via "Apps & Features" removes the installed program files but leaves `%APPDATA%\Illuminase\` untouched
- [ ] The About page's "Remove all Illuminase data" action deletes `%APPDATA%\Illuminase\` on request and exits
- [ ] Re-running the installer over an existing install (upgrade) preserves `config.json` and `profiles\`
- [ ] The installed exe runs standalone, with no dev environment present, identically to `dotnet run`
