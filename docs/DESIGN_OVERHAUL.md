# Design Overhaul — Premium Liquid Glass UI & Animation

> **Superseded, 24 August 2026 — sections 6 and 7.** The GPU liquid morph described below no
> longer exists. `Morph.hlsl`, `MorphSurface`, `MorphController`, `MorphFrame`, `D3D9Interop` and
> `MorphSurfaceImage` have been deleted and the notch rebuilt as a pure-WPF animation.
>
> The architecture was sound in isolation but wrong in aggregate. The shape ran on a spring
> integrator on `OverlayController`'s render thread, paced by a free-running `WaitOne(15)` or
> `WaitOne(33)`, then marshalled per frame through `Dispatcher.BeginInvoke` into a `D3DImage`
> that WPF presented on its own ~60 Hz tick. Three unsynchronised clocks beating against each
> other is what the user experienced as jitter. The deliberate loose coupling recorded in
> "Where the two rendering systems stay loosely coupled" — content faded in after a fixed 260 ms
> delay rather than tracking the shape — is what made it feel slow, and what made it look unlike
> the reference designs, whose whole premise is that geometry and content move together.
>
> The replacement animates one shared `RectangleGeometry` (the silhouette *and* the content clip)
> plus render transforms on WPF's own vsync-locked animation clock. One clock, no cross-thread
> hop, no fixed delays. It also gives reduced motion a real snap path, which section 7 lists as
> an unresolved gap. The rest of this document — the design tokens, the spring presets, the
> hover-reveal, magnetic and cursor-glow behaviours — is unaffected and still current.

Companion to the liquid-glass overhaul brief (a private design note, not in this repo),
which was the source of truth for the target look, feel and motion language. This document
records the current-state audit that preceded the redesign, the visual/animation system that
was built, and what's left.

---

## 1. Current UI architecture (before this overhaul)

No single main window — three WPF windows plus one raw-Win32 overlay:

- **`NowPlayingWindow.xaml`(.cs)** — the hero/home window, 1100×720 maximized, `WindowChrome`
  custom chrome + `WindowEffects.ApplyMica(this, acrylic: true)`. Album art, title/artist,
  Previous/Play/Next transport, and the bottom icon dock.
- **`NotchPanel.xaml`(.cs)** + **`NotchHotZoneWindow.xaml`(.cs)** — the top hover-reveal music
  control. Before this overhaul: a plain `MouseEnter`/`MouseLeave`-triggered `Window.Top` slide
  (260ms `CubicEase`) with no dwell/hysteresis logic.
- **`NowPlayingCard.xaml`**, **`SettingsWindow.xaml`** — same Mica/`WindowChrome` technique,
  share the same `Theme/*.xaml` resources.
- **`Illuminase.Rendering/OverlayWindow.cs`** — the raw-Win32, click-through ambient edge-light
  overlay. A separate feature from the notch; unrelated to this UI layer.

Every WPF window in this app deliberately avoids `AllowsTransparency="true"` — it silently
disables hardware acceleration (documented in `docs/ARCHITECTURE.md` §2) — and uses opaque
`WindowChrome` + DWM Mica/Acrylic backdrops instead. That constraint governed every design
decision below.

## 2. Current animation architecture (before this overhaul)

`Theme/Tokens.xaml` defined exactly two motion durations (`Motion.Fast`=120ms,
`Motion.Normal`=260ms, both `CubicEase`). All animation lived in XAML `Storyboard`s inside
`ControlTemplate.Triggers`/`Trigger.EnterActions`/`ExitActions` — no `VisualStateManager`
anywhere in `Theme/Controls.xaml`, and no dedicated motion/spring-physics helper class existed.

## 3. Existing reusable components (before this overhaul)

- `Card`, `IconDockButton`/`Toggle`/`Pill`, `TransportButtonHero(Primary)` — hand-built
  `ControlTemplate`s in `Theme/Controls.xaml`.
- `GraphicsDevice`/`GlowSurface`/`OverlayController` (`Illuminase.Rendering`) — the D3D11 +
  DirectComposition pipeline driving the physical ambient edge light. Runtime-compiled HLSL
  (`Vortice.D3DCompiler`, no `fxc.exe`/Windows SDK dependency) via `Glow.hlsl`.
- `GlowPreview.cs` — an `HwndHost`-wrapped child window the settings page uses to embed a live
  `GlowSurface` preview. The reuse pattern for embedding D3D content in WPF, but a child HWND
  is an airspace hole: fine for an isolated preview, wrong for a surface that needs WPF content
  layered on top of it (see §6 below).
- `PaletteExtractor` → `AlbumPalette`/`MediaColorSelector` (`Illuminase.Core.Colors`) → consumed by
  `AppHost.UpdateNowPlayingGlow` → `NowPlayingGlowPrimary/Secondary` on `SettingsViewModel` —
  the Oklab-based dominant-colour extraction already driving the physical edge light's colour.

## 4. Problems found

- Flat, single-layer "material" (`Brush.SurfaceRaised`/`SurfaceHover`) — no depth, no
  specular highlight, no distinction between an idle control and an important one.
- Binary hover states: a control was either its resting colour or its hover colour, nothing in
  between, nothing that responded to cursor position.
- Instant artwork/text swap on track change — no transition at all.
- The top notch was a plain rectangle sliding down; no shape deformation, no dwell/hysteresis
  (any brush of the cursor across the hot zone opened it).
- No spring/overshoot motion anywhere, no magnetic buttons, no hover-reveal (icon-only →
  icon+label) component, no cursor-following highlight.
- Only two motion durations — not enough range for "micro" (a hover-reveal glyph settling) or
  "slow" (a track-change transition, a notch settle tail) without borrowing an ill-fitting one.

## 5. Proposed & implemented visual system

### Material tiers (`Theme/Materials.xaml`)

Six tiers from the spec's §4 (`Material.GlassUltraThin/Glass/GlassElevated/GlassFloating/
GlassFocused/GlassActive`), each a `Fill` (asymmetric top-light/bottom-dark gradient),
`Stroke`, and (on the larger tiers) a static `SpecularHighlight` sliver and `InnerGlow` radial
wash — built the same way `Tokens.xaml`'s pre-existing `Brush.Recess`/`Brush.Raised` fake
materiality: plain layered gradients, nothing per-frame, nothing that needs a blur pass.

The load-bearing simplification: every window that hosts these controls already carries a real
DWM Mica/Acrylic backdrop. That backdrop **is** the real background blur the spec asks for,
provided free at the window level — individual controls only need the layered-gradient
treatment to read as glass sitting on top of it, not their own blur pass. This is also why the
result doesn't look like generic `background:rgba + backdrop-filter:blur` glassmorphism (the
spec's explicit anti-goal): the blur and the material are two different, deliberately separated
mechanisms, not one flat effect.

`Material.GlassActive` ("lit from inside," spec §13) is a static brighter fill + inner glow, not
a continuous pulse — a moving highlight would cost frame time forever for a control the user
isn't even looking at. The actual "moving light" sensation is delivered by the cursor-glow
behaviour below instead, which is inherently hover-gated.

### Motion system (`Motion/`, `Theme/Motion.xaml`)

- **`SpringEasing.cs`** — a damped-harmonic-oscillator `IEasingFunction`. Because it's an
  ordinary easing function, it drops straight into the pre-existing `Storyboard`/
  `Trigger.EnterActions` idiom; no rewrite of the animation system was needed.
- Three presets: `Spring.Snappy` (~220ms, near-zero overshoot — button press/settle,
  hover-reveal), `Spring.Bouncy` (~320ms, a small deliberate overshoot — notch settle tail,
  magnetic release), `Spring.Gentle` (~380ms, critically damped — album art/typography
  transitions, cursor-glow follow).
- `Motion.Micro` (80ms) and `Motion.Slow` (420ms) added to `Tokens.xaml` alongside the
  original Fast/Normal.
- **`MotionHelper.cs`** — code-behind spring animation for multi-property sequences (album art
  transition, magnetic release, notch content fade-in).
- **`MotionPreferences.cs`** + `GeneralSettings.ReducedMotion` — a UI-thread-global flag every
  new behaviour checks; when set, springs collapse to a plain `Motion.Fast` fade.

### New interaction behaviours (`Motion/`)

- **`HoverRevealBehavior.cs`** — icon-only → icon+label expansion (spec §29), applied to the
  icon dock. Animates the *template root's* `Width` (not a decorative inner element), so the
  hosting `Button`'s own measured size changes and a horizontal `StackPanel` reflows its
  neighbours automatically.
- **`MagneticBehavior.cs`** — spec §10, applied to exactly two controls (the Play/Pause hero
  button, the Settings pill) per the spec's own restraint guidance.
- **`CursorGlowOverlay`** (`Views/Controls/`) — spec §27, a self-wiring radial-highlight overlay
  dropped as the last child of the album art border, the icon-dock glass fills, and the
  transport buttons.
- **`TrackChangeChoreographer.cs`** — spec §7-8's album-art scale/blur/swap and a text
  settle-in pulse, wired into `NowPlayingWindow`.

### The notch's liquid morph (`Illuminase.Rendering` + `Views/Controls/MorphSurfaceImage.cs`)

The one part of the spec that genuinely required new rendering infrastructure, not just new
WPF styling. Full detail in §6-7 below.

## 6. The notch rebuild — architecture

**Decision (made with the user before implementation): true GPU geometry morph**, not a
WPF-only corner-radius/scale approximation. This required solving a problem the codebase had
never faced: `GlowPreview`'s `HwndHost` pattern embeds D3D content as an isolated child window,
but the notch needs WPF content (artwork, text, transport buttons) to sit *inside* the liquid
shape — a child HWND is an airspace hole that ordinary WPF siblings cannot draw over.

**Chosen approach: `D3DImage`, not `HwndHost`.** `System.Windows.Interop.D3DImage` presents a
Direct3D 9 surface as an ordinary WPF `ImageSource`, consumed by WPF's own compositor rather
than living in a separate child HWND — so normal WPF siblings can sit above/around it in
ordinary Z-order in the same `Grid`. Because the app's real rendering device is D3D11
(`GraphicsDevice`, shared with the ambient-light overlay) and `D3DImage` only understands D3D9,
a small bridge was built:

```
MorphSurface (D3D11, off-screen texture, ResourceOptionFlags.Shared)
       │  IDXGIResource.SharedHandle (legacy GDI-style handle)
       ▼
D3D9Interop (lazily-created D3D9Ex device, opens the same handle as an IDirect3DTexture9)
       │  IDirect3DSurface9.NativePointer
       ▼
MorphSurfaceImage (D3DImage.SetBackBuffer, presented as an ordinary WPF Image.Source)
```

This was validated with an isolated spike *before* any shader/animation work was built on top
of it (a spinning D3D11-rendered triangle, presented through `D3DImage`, inside a real
`WindowChrome` + Mica window, with WPF `Border`/`Button` siblings layered on top) — confirmed:
correct pixel output (read back directly from the D3D11 texture), no airspace corruption with
WPF siblings, and mouse input reaching WPF elements through the `D3DImage` layer. See
`docs/TESTING.md`'s "Liquid-glass notch rendering" section for the specifics.

### The shader (`Shaders/Morph.hlsl`)

A 2D signed-distance-field shape: a small "seed" blob anchored at the bezel attachment point
smooth-min's into a settled rounded capsule as `EmergenceT` runs 0→1, producing the
oozing/stretching look rather than a cross-fade between two separate shapes. Antialiased via
`smoothstep` on the distance field (no MSAA, no offscreen downsample — the same "analytic, not
blurred" philosophy `Glow.hlsl` already uses), with a rim-light band, a fake specular highlight
from the SDF's screen-space gradient (a normal-estimation trick, since there's no real 3D
geometry to light), and a cursor-follow highlight term gated to the shape's own alpha. Tinted
from the same Oklab uniforms `Glow.hlsl` uses, fed by `NowPlayingGlowPrimary/Secondary` — so the
notch's material and the physical edge light update from the *same* colour-extraction call site
in `AppHost.UpdateNowPlayingGlow`, per the "one source of truth" decision.

### Spring-driven emergence (`MorphController.cs`)

Not a fixed-duration curve — a real semi-implicit-Euler spring integrator (`EmergenceT`,
velocity, target 0 or 1), because the total open/close duration isn't fixed: the user can
reverse direction mid-animation (cursor darts back in while it's collapsing) and a curve-based
approach would need to restart or jump. Runs on `OverlayController`'s existing render thread —
sharing its `GraphicsDevice`, since an `ID3D11DeviceContext` is not thread-safe — serviced once
per render-loop iteration alongside the ambient-glow logic, but with its own independent
`NeedsContinuousRendering` gate (mirroring `LightingEngine`'s) so a settled, closed notch costs
nothing on top of whatever the glow is already doing, and a mid-animation notch doesn't force
the glow to redraw when it would otherwise be idle.

### Dwell/hysteresis (`Motion/NotchActivationController.cs`)

A pure state machine (`Idle → Anticipating → Open → Closing → Idle`), unit-testable, no timer or
WPF dependency of its own — `AppHost` owns the actual `DispatcherTimer`s (a 150ms dwell timer, and
the pre-existing 250ms close-debounce timer, now reused for the state machine's close side) and
calls into the controller when they fire. `Anticipating` triggers a small GPU-side nudge
(`MorphController.BeginAnticipation`, target 0.12 rather than 1.0) so the spec's "small
anticipation cue" (§20) is actually visible before the dwell timer decides whether to fully open
— the window is shown at that point, just with the shape barely emerged and the WPF content
still hidden.

### Where the two rendering systems stay loosely coupled

`NotchPanel`'s WPF content (`ContentHost`, the artwork/text/transport `Border`) does **not**
track the shape's exact per-frame geometry. Instead, `Reveal()` starts the GPU emergence and,
after a fixed delay approximating "mostly settled" (~260ms, tuned against `MorphController`'s
spring constants), fades `ContentHost` in with an ordinary WPF opacity animation. One event
handed across per transition, not a per-frame handoff of the shape's boundary — this was the
deliberate scope-reduction that kept the WPF and D3D11 sides from needing tight per-frame
synchronization.

## 7. What's next

- **Idle-cost re-measurement with the notch open-and-idle** — not yet re-run; flagged in
  `docs/TESTING.md`'s manual checklist as the part of this overhaul most likely to regress the
  app's headline sub-2%-CPU claim, since it's the first time two independent render paths
  (`LightingEngine` and `MorphController`) share one render thread.
- **`TrackChangeChoreographer` on `NowPlayingCard`/`NotchPanel`** — currently wired into
  `NowPlayingWindow` only; the smaller surfaces still swap text/artwork instantly.
- **Play/Pause true geometry morph** — implemented as a crossfade between two glyphs (a
  reasonable, restrained reading of spec §28), not a matching-segment `PathGeometry` morph,
  which needs hand-authored vector assets outside a code-only pass.
- **Reduced Motion and the GPU morph** — `MorphController` doesn't yet have its own
  reduced-motion-aware "snap" path; today, reduced motion on the notch skips the WPF content's
  fade delay but the GPU spring itself still runs. A `MorphController` API to snap directly to
  the target would close this gap.
