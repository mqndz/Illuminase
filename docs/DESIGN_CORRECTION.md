# Design Correction — Liquid Glass Correction & Layout Fix

> **Superseded in part, 24 August 2026.** Section 8's diagnosis is correct and its fixes stand:
> the cursor watch replacing `NotchHotZoneWindow`, and the removal of the panel's own
> `MouseEnter`/`MouseLeave`. But its verification table records
> `Idle -> Anticipating -> Open`, **stays Open** as a success, and quotes "The panel then opens
> and stays open". It never closed. The cursor watch called `OnPointerExited` on every 60 ms
> tick and restarted the 250 ms close-debounce timer each time it saw the state was `Closing` —
> which is still true on every subsequent tick — so the timer could never elapse and `Collapse`
> never fired. "Stays open" was the bug, recorded as the result.
>
> Fixed by making the close a one-shot `CloseStarted` event raised only on the `Open -> Closing`
> transition, and pinned by `tests/Illuminase.Tests/NotchActivationControllerTests.cs`. The notch has
> since been rebuilt on WPF's animation clock; see the note at the top of
> `docs/DESIGN_OVERHAUL.md`. Everything here about the shader and the GPU morph is history.

Companion to the design-correction brief (a private design note, not in this repo), which was the
source of truth for this correction pass. That document was written against screenshots taken
of the first liquid-glass redesign pass (see `docs/DESIGN_OVERHAUL.md`). This records the root
causes actually found for each reported problem and what was changed.

## Session 3 goals - the three defects to fix (2026-08-24)

Sessions 1 and 2 (everything from `## 1.` down) shipped fixes that hands-on testing showed did
not work; one of them was an outright regression. Those three reports **are this session's key
goals**, and nothing else in this pass takes priority over them:

1. **The icons on the main page's dock buttons are off-centre.** The session-2 centring fix
   (`Margin="0,2,0,0"` on the icon `ContentPresenter`) did not fix it, or fixed the wrong thing.
2. **The black box dividing the main page is still there** - it splits the window into an
   album-art half and a black bar carrying the playback controls underneath. Neither the section-2
   ellipse-size fix nor anything in section 6 addressed the actual cause; the cause was never
   correctly identified.
3. **The top notch does not load at all, regardless of cursor position.** A regression: before
   session 2's section-6 changes it at least sometimes opened.

The brief these goals come from, and the screenshots they were reported against, are private
design notes and are not part of this repo.

> ### Why sessions 1-2 shipped broken fixes - the reason session 3 verifies differently
>
> Every verification in those sessions was done through automated screenshots and UI Automation
> queries run by the assistant in a sandbox, not by a human actually looking at the app. Several
> of those automated checks were themselves unreliable in this environment (stale/incorrect
> captures were repeatedly observed and documented in section 7 as "could not be cleanly
> re-screenshotted" / "not independently re-confirmed" - in hindsight those caveats were the real
> signal and should have blocked shipping the fix as "done," not just been noted as a gap).
>
> Treat every claim in sections 1-7 below as unverified. Section 8 records what session 3
> actually measured, and by what method.

## 1. Top panel: the "huge dark/grey panel, no content, then it pops in" bug

**Root cause, confirmed by direct measurement, not guesswork.** `Shaders/Morph.hlsl` computed
the notch's liquid shape as a smooth-min blend between a small seed circle and a **fixed-size**
target rounded rectangle, varying only the blend *softness* by `EmergenceT`. A diagnostic that
rendered the shader in isolation and read back the alpha channel directly (bypassing WPF/D3DImage
entirely — see the technique in `docs/TESTING.md`) showed the shape was **fully opaque and
full-size at every value of `EmergenceT`, including 0.0**. Smooth-min can only ever be as
"outside" as the closer of its two inputs; since the target rectangle's own distance field was
already deeply negative through nearly the whole surface regardless of `t`, nothing about
varying the blend softness ever actually shrank the visible shape. That is the entire
explanation for "a huge panel appears with no content, then the controls suddenly appear inside
it": the shape was rendering at full size the instant the window was shown (during the
anticipation nudge, `MorphController.BeginAnticipation`, target 0.12), while the WPF content
(`ContentHost`) correctly stayed hidden until the settle delay — so the sequence really was
"huge empty shape, then content pops in," exactly as reported.

**Fix.** Rewrote the shader to interpolate the rounded-rect's own geometry — half-extents,
corner radius, and centre — directly by (an eased) `EmergenceT`, from a small circle (achieved by
setting half-extents equal to the radius, which makes `sdRoundedBox` degenerate into a plain
circle SDF) up to the full settled capsule. This is a single shape at every point in the
animation, not two shapes blended together, and it measurably grows from a small dot to the full
capsule (re-verified with the same isolated-readback technique after the fix). It is also
simpler than the code it replaced — one `lerp` on geometry instead of a seed distance, a target
distance, a variable blend softness, and a smooth-min — which is directly in the spirit of this
correction pass's "simplify, don't add more effects" rule.

The diagonal/trapezoid appearance specifically (rather than a plain rectangle) was a secondary
symptom of the same bug interacting with the seed's small offset term; it did not need a
separate fix once the primary geometry-interpolation bug was corrected.

**Lifecycle.** No separate lifecycle bug was found. `NotchPanel`'s `DataContext` is the same
`SettingsViewModel` the rest of the app shares, already kept live in the background regardless of
whether the notch is shown — there was never a "wait for cursor movement to load content" path.
Once the shape bug above is fixed, the existing lifecycle (window shown → shape spring starts →
WPF content fades in after a fixed settle delay, spring and fade both running independently)
produces the correct sequence on its own.

## 2. Main screen: the black-rectangle divide

**Root cause.** The album-art ambient glow (`NowPlayingWindow.xaml`, the `RadialGradientBrush`-filled
`Ellipse` behind the artwork) was 900×900 DIP, centred within a content region that, on common
window sizes, is not that tall. The ellipse was clipped by its container before its gradient
had faded anywhere close to transparent, so the *clip edge* — not the gradient's own falloff —
was what was visible: a hard boundary where the glow's still-substantial colour/darkness ended
and the flat canvas-coloured icon-dock row began immediately below it.

**Fix.** Reduced the ellipse to 620×620 at a lower opacity (0.4, was 0.55) so it comfortably
finishes fading to transparent within the available vertical space on realistic window sizes,
removing the hard clip edge. The background-depth vignette added in the previous pass (which
does correctly span the full window, `Grid.RowSpan="2"`) was left as-is — it was never the
problem; the ellipse's clipping was.

## 3. Icon-dock buttons: stretched-ellipse hover, white tooltip, vivid toggle colour

Three separate, unrelated bugs that all happened to be visible in the same hover screenshot:

- **Stretched ellipse.** `IconDockButton`/`IconDockToggle` used `CornerRadius="{StaticResource
  Radius.Pill}"` (999) on a 40×40 idle circle. On hover, `HoverRevealBehavior` animates the
  same element's `Width` up to ~150-230px to fit the revealed label — with a 999 corner radius,
  that produces a stadium shape with near-semicircular ends, exactly the "stretched ellipse"
  the correction brief describes. **Fix:** changed to `Radius.Large` (14), which stays a
  sensible, proportional rounded rectangle at any width instead of degenerating into a pill.
  (`IconDockPill`, the "Settings" button, keeps `Radius.Pill` deliberately — it never started
  as a circle and grew, it is a fixed-content oval from the start, which the correction brief's
  own examples treat as an acceptable shape.)
- **White tooltip.** The hover-reveal label already reads the `ToolTip` string
  (`{TemplateBinding ToolTip}`) as plain data — but leaving a control's `ToolTip` property set
  also arms WPF's own native tooltip popup, which appeared as a second, visually inconsistent
  white box duplicating the same text a moment after the glass label. **Fix:** added
  `ToolTipService.IsEnabled="False"` to `IconDockButton`, `IconDockToggle`, and `IconDockPill`.
  The `ToolTip` property itself is untouched, since the hover-reveal template still reads it as
  a data source; only WPF's automatic popup behaviour is suppressed.
- **Vivid two-hue toggle colour.** `Material.GlassActive.Fill` (the lightbulb toggle's "on"
  state) was a saturated purple-to-blue gradient — closer to the "AI gradient" the correction
  brief explicitly asks to remove than to a restrained tinted glass. **Fix:** replaced with a
  single dark, desaturated purple-grey family — still visibly warmer than the neutral `Glass`
  tier ("lit from inside" per spec §13), but a tint on dark glass, not a colour swatch.

## 4. Play/Pause: gradient removal

**Root cause.** `TransportButtonHeroPrimary` filled its face with `Brush.AccentGradient` (a
bright violet-to-cyan diagonal gradient) to mark it as the primary control — exactly the "blue/
purple gradient" the correction brief asks to remove.

**Fix.** Replaced the fill with `Material.GlassElevated`, the same neutral glass tier the
Settings pill and other elevated controls use. The button stays visually primary through size
(64px vs 52px, unchanged) and the elevated material's slightly brighter fill/stroke/inner-glow,
not through colour.

## 5. What was deliberately left unchanged

Per the correction brief's own rule ("do not solve these problems by adding more gradients/
glow/blur/shadows/animation") and the "STOP ADDING RANDOM EFFECTS" section, this pass added no
new visual layers anywhere. Every change above is either a geometry/interpolation correctness
fix or a material *reduction* (less saturated, less colourful, one fewer popup). The material
system, motion system, hover-reveal component, and magnetic/cursor-glow behaviours built in the
previous pass (`docs/DESIGN_OVERHAUL.md`) are reused as-is.

## 6. Second correction round: the box, the notch's cursor sensitivity, and liquid quality

The first round above fixed the shape's growth math, the black divide, tooltips, button
geometry and the Play/Pause gradient. A second round of hands-on testing surfaced four more
problems, all with root causes distinct from anything above.

### The "box" behind the transport buttons

**Root cause.** `IconDockButton`, `IconDockToggle`, `IconDockPill`, `TransportButtonHero` and
`TransportButtonHeroPrimary` all set `ClipToBounds="True"` on their rounded root `Border`,
believing it would clip the plain rectangular inner-glow/ambient-tint layers to the border's
rounded shape. **It does not.** `UIElement.ClipToBounds` clips to an element's rectangular
*layout* bounds - it has no knowledge of `CornerRadius` at all. A 64px-square layout box with a
32px corner radius still clips its children to the full 64×64 square, so the inner layers'
square corners were always visible right where the border's own corners had already curved
away - exactly the "box" visible behind the Play/Pause button (and, less visibly at a smaller
radius, behind every icon-dock button).

**Fix.** Replaced every `ClipToBounds="True"` with an explicit `Clip` using a
`RectangleGeometry` with matching `RadiusX`/`RadiusY` - the same technique already used
correctly for the notch panel's `ContentHost` in the first round, just not yet applied
everywhere else. Fixed-size buttons (`TransportButtonHero(Primary)`) get a hard-coded `Rect`;
buttons whose width animates or sizes to content (`IconDockButton`, `IconDockToggle`, the
`IconDockPill` Settings button) get a live `Clip` via a new `SizeToRoundedClipConverter`
(`Views/Converters.cs`), bound through a `MultiBinding` to the border's own
`ActualWidth`/`ActualHeight` so the clip tracks the hover-reveal width animation frame by frame.

**Also requested alongside this:** the transport buttons now sample the same
`NowPlayingGlowPrimary`/`Secondary` colours as the album-art glow, at low opacity, so the glass
reads as tinted by the ambient light rather than perfectly neutral against it ("refract the
light from the album art").

### The notch requiring pixel-precise cursor placement, and the persistent visible dot

**Root cause 1 (hit area).** `NotchHotZoneWindow` was a 260×6 DIP strip - 9 physical pixels
tall at 150% scaling. Reliably landing a cursor on a 9px-tall target is exactly the "requires a
very specific spot" complaint.

**Root cause 2 (visible at rest).** The same window was *opaque*, filled with the app's near-
black canvas colour, on the theory that near-black-on-near-black would read as imperceptible.
In practice, against lighter desktop content behind it, it read as a visible dark bar - "an
ugly black box... even when the cursor isn't near."

**Root cause 3 (flicker/stuck-open dot).** `NotchPanel.BeginAnticipation()` (the small
"is something about to happen" nudge, shown while the dwell timer is deciding whether to fully
open) never stopped `_settleTimer`. If a `Conceal()` cycle's 320ms hide-timer was still counting
down when the cursor came back and re-triggered `BeginAnticipation()`, that stale timer kept
running in the background and could fire `Hide()` in the middle of the new, still-visible
anticipation state - the window would blink out and back, which read as flicker, and on some
timings could leave the shape parked at its small seed-circle size indefinitely (the "tiny dot"
report) if the state machine and the stale timer disagreed about what should be showing.

**Fixes.**
- `NotchHotZoneWindow` is now genuinely `AllowsTransparency="True"` with a fully transparent
  background - the one deliberate exception to this app's "never AllowsTransparency" rule,
  justified because this window renders nothing whatsoever (a single static, non-animating,
  invisible `Border`); there is no accelerated rendering to lose. Enlarged to 420×32 DIP.
- `BeginAnticipation()` now stops `_settleTimer` first, exactly like `Reveal()`/`Conceal()`
  already did - closing the race that let a stale timer fire mid-anticipation.
- Added a defence-in-depth fade in `Morph.hlsl`: shape alpha now multiplies by
  `smoothstep(0, 0.05, EmergenceT)`, so even if some future state-machine edge case leaves the
  window shown at `t≈0`, nothing is visible - not a small solid dot - rather than relying solely
  on the WPF-side race fix.

### Liquid growth quality

The shape's geometry interpolated correctly (see §1) but scaled both axes together, which read
as a rectangle inflating in place rather than a droplet spilling from the bezel. `Morph.hlsl`
now eases the vertical and horizontal extents on two different curves - vertical reaches full
extent by `t≈0.62`, horizontal doesn't start catching up until `t≈0.22` - so the shape visibly
stretches downward first as a narrow drip, then widens into the settled capsule, rather than
growing uniformly. Re-verified with the same isolated pixel-readback technique as §1: at
`t=0.05-0.25` the rendered shape is a narrow vertical sliver roughly one-quarter the settled
width; by `t=0.55` it has widened to the full capsule width while still growing slightly in
height. This is a materially different, more organic motion than the previous uniform scale.

### Settings pill

Also switched from `Radius.Pill` to `Radius.Large` (14, matching every other dock button),
since a full pill radius on a fixed 40px-tall auto-width button produced a true stadium shape
with semicircular ends - an odd oval rather than the rounded-rectangle language the rest of the
dock uses.

## 7. Verification

- `dotnet build Illuminase.sln` (Debug) — clean, 0 warnings, 0 errors.
- `dotnet test` — 105/105 passing, unaffected by this pass.
- The shape fix was verified by direct GPU pixel readback (not just visual inspection): the
  isolated shader, rendered at `EmergenceT` = 0, 0.12, 0.3, 0.5, 0.7, 1.0 with the notch panel's
  real physical dimensions, now shows the shape growing continuously from a small dot at the
  seed point to the full capsule, matching the intended "waterdrop emerging from the bezel"
  behaviour. The same shape, before the fix, measured fully opaque and full-size at every one of
  those values.
- The black-divide fix, the icon-dock hover fixes (rounded-rect instead of stretched pill, no
  white tooltip, restrained toggle colour), and the Play/Pause material were all confirmed
  visually against the running application with a real media session.
- The notch panel's fully-open state could not be cleanly re-screenshotted in this pass's
  automated test environment — repeated capture attempts returned what appears to be stale
  compositor output regardless of the panel's actual state (confirmed by independently querying
  the window's live position/size via its window handle, which was correct throughout). This
  looks like a limitation of automated screen capture against this specific
  DirectComposition-backed window in this sandbox, not a defect in the panel itself, given the
  shape bug's root cause was independently confirmed at the shader level. **Recommend the user
  verify the fully-open notch state directly** (hover the top-centre of the screen with a track
  playing) since this is the one state this pass could not re-confirm visually end-to-end.

### Second round

- `dotnet build` / `dotnet test` — clean, 105/105, after every fix in §6.
- The "box" fix was confirmed visually: a tight crop of the Play/Pause button before and after
  shows the square halo present, then gone, with the transport buttons reading as clean circles.
- The icon-dock hover state was re-confirmed with the box fix applied: no visible clip artifact
  on the expanded pill shape, no white tooltip, no ellipse-shaped Settings button.
- The new asymmetric growth curve was re-verified with the same isolated GPU pixel-readback
  technique as §1's fix: the shape is a narrow vertical sliver at low `t`, widening into the
  full capsule by `t≈0.7`, rather than the old uniform scale.
- The widened, transparent hot zone was confirmed present at its new size and window style via
  its live window handle (`AllowsTransparency` applied, 420×32 DIP). Its *triggering* behaviour
  with an imprecise cursor position, and the flicker/stuck-dot fix, rely on the
  `BeginAnticipation()` timer race being closed - reasoned through and fixed in code, but not
  independently re-confirmed by a clean live screenshot of the open state, for the same
  screen-capture limitation noted above. **Recommend the user specifically re-test the notch
  with a deliberately imprecise cursor pass near (not exactly on) the top-centre of the screen**,
  since that was the originally reported failure mode.

## 8. Session 3: what the three defects actually were

This is the section the goals at the top of this file point at. Unlike sections 1-7, every root
cause here was **measured before it was changed and re-measured after**, and the method is written
down so it can be repeated.

### The measuring method

`System.Drawing` over a DPI-aware full-screen capture (a throwaway tool in the session scratchpad,
deliberately not in the repo, like the DXGI harness in `docs/ARCHITECTURE.md`). Two measurements:

- **Row-average luminance down a pure-background coilluminase band** (x 200-650 - no artwork, no text,
  no buttons). A hard horizontal divide shows up as a large step between adjacent rows; a real
  gradient cannot produce one.
- **Glyph luminance centroid versus button centre**, per dock button.

The reason this replaced "take a screenshot and look at it" is section 1-7's post-mortem: a
screenshot that *looks* fine is exactly what shipped the last two broken passes. A number that
goes from -14.79 to -0.83 is not a matter of opinion.

Note also that captures must be taken from a **DPI-aware** process. The first attempt this session
captured through a DPI-unaware PowerShell host, which reported the 1920x1200 panel as 1280x800 and
produced torn, partly stale images - very likely the same "stale compositor output" that section 7
blamed on the compositor. It was the capture harness, not the app.

### Defect 1: the off-centre dock icons

**Root cause.** `IconDockButton` and `IconDockToggle` centred their glyph like this:

```xml
<ContentPresenter Width="40" HorizontalAlignment="Center" VerticalAlignment="Center" Margin="0,2,0,0" />
```

A `ContentPresenter` does not centre its content. Given a string, it generates a `TextBlock` whose
`HorizontalAlignment` defaults to `Stretch`, so that TextBlock fills the presenter and draws its
glyph hard against the left edge. The presenter's own `HorizontalAlignment="Center"` only positions
*the presenter*, and the explicit `Width="40"` had already pinned that to the full button width, so
it did nothing at all. The transport buttons looked correct for exactly the complementary reason:
their presenters have no `Width`, so they shrink to the glyph and centring works.

Measured on the reported screenshot: every dock glyph sat **16.7 px left of centre** on a 56 px
button - just under 30% of the button width. The `Margin="0,2,0,0"` added in session 2 was a manual
nudge on the *vertical* axis, which was never the axis that was wrong; section 22 of the brief
forbids that kind of nudge anyway.

**Fix.** The icon-box component section 23 of the brief asks for: a fixed-size `Grid` that carries
the dimension, wrapping a `ContentPresenter` that sizes to the glyph and is therefore genuinely
centred on both axes. The size comes from one new token, `Size.DockButton`, also used for the
buttons' own `Width`/`Height` and the `Height` setter, so the box and the button cannot drift
apart. The margin nudge is gone.

Re-measured after: **+1.1 to +2.3 px**, about 1 physical pixel at 150% scaling, and that residual
is the glyphs' own optical asymmetry rather than a layout offset. The Settings pill was correct
before and after (-0.2).

### Defect 2: the black box dividing the main page

**Root cause: WPF's automatic layout clip.** The ambient album glow was an `Ellipse` with a fixed
`Width="620" Height="620"`, placed at `Grid.Row="0" Grid.RowSpan="3"` of the hero grid. Those three
rows come to roughly 429 DIP on a maximised window - far less than 620. `FrameworkElement.ArrangeCore`
sets `needsClipBounds` whenever an element's unclipped desired size exceeds its arrange slot, and
`GetLayoutClip` then hard-clips the element to that slot. What was visible was therefore the **clip
rectangle**, not the gradient's falloff: the glow was chopped off flat, full width, exactly at the
bottom of the title/artist row, with the transport controls and dock sitting below the cut in
untouched black. That is the "album art on top, black bar with the controls under" the report
describes.

Measured on the reported screenshot, pure background only: **-14.79 luminance in a single row at
y=701**. Session 2's 900 -> 620 shrink moved that edge up the screen; it could never remove it,
because the slot is smaller than 620 either way.

**Fix: no sized geometry at all.** The glow is now a `RadialGradientBrush` painted on a `Border`
that spans the whole window - title bar included - in the same layer as the vignette and grain. A
brush is mapped to its own element's bounds, so there is nothing to clip and a hard edge is
geometrically impossible at any window size or DPI. The gradient's vertical radius is set equal to
its centre's own distance from the top edge (0.38 each), so it reaches full transparency exactly
as it meets the top of the window and leaves no seam against the title bar either.

The hero content was restructured at the same time (brief sections 13 and 15): artwork, metadata
and transport are now one vertically-centred group instead of a six-row `*`/`Auto` grid, wrapped in
a `Viewbox` with `StretchDirection="DownOnly"` purely as a small-window safety net - the group's
natural ~510 DIP already fits at 1280x720 and above, so nothing is ever scaled at a realistic size.

Re-measured after, same pure-background band: largest step anywhere is **-0.83**, which is gradient
and film grain. The divide is gone, not moved.

### Defect 3: the notch never opening

**Root cause.** Session 2 made `NotchHotZoneWindow` `AllowsTransparency="True"` with a fully
transparent background. WPF implements that as a layered window with per-pixel alpha, and **Windows
does not hit-test pixels whose alpha is zero** - every mouse message passed straight through to
whatever was behind it. `MouseEnter`/`MouseLeave` never fired, so `NotchActivationController` never
left `Idle` and nothing could ever open. This matches the report exactly ("does not load at all,
regardless of cursor position") and matches it having worked before, when the strip was opaque.

The obvious one-line fix - a background of `#01000000`, invisible but hit-testable - was rejected.
It would have restored a 420x32 always-on-top strip across the top-centre of the primary display
that genuinely eats mouse clicks, which is where a maximised browser keeps its tab strip.

**Fix.** `NotchHotZoneWindow` is deleted. `AppHost` runs a 60 ms `DispatcherTimer` that reads the
cursor with `GetCursorPos` and tests it against the hot-zone rectangle (`NotchGeometry.HotZone`,
pure and unit-tested in `Illuminase.Core`, since `Illuminase.Tests` does not reference the WPF app project)
plus the panel's own rectangle while it is showing. There is no invisible window left to swallow
anything, and both `NotchActivationController` entry points are idempotent, so the state machine
can no longer be stranded by a missed edge - which is the failure mode the window approach had.

**Arming also changed, at the user's request.** Previously the notch was armed only while the Now
Playing window was hidden or minimised, which meant "hover the top of the screen and nothing
happens" was often the intended behaviour rather than a bug. It is now armed whenever a track is
playing and Illuminase does not own the foreground window: out of the way while you are using Illuminase,
available the moment you switch to anything else, with no need to close to the tray first. That
condition raises no event to subscribe to, so it is sampled on the same watch tick.

**A second bug, found only because the first one was fixed.** With the notch finally opening, the
state trace showed it thrashing `Open -> Closing -> Open` about a dozen times a second while the
cursor had not moved. `NotchPanel`'s own `MouseEnter`/`MouseLeave` were still wired into the same
state machine, and as the panel shows, morphs and hides, WPF churns its mouse-over state and fires
`MouseLeave` repeatedly. The cursor watch is now the single source of truth and those handlers are
gone. The panel then opens and stays open, confirmed by both the trace and a screenshot.

### Two further defects found while verifying the above

Neither was in the report; both are on the main page and both were caught by the log rather than by
looking.

- **Every hover of the Play/Pause button threw an unhandled exception.**
  `InvalidOperationException: Cannot resolve all property references in the property path
  'RenderTransform.ScaleX'`. `TransportButtonHero`'s style set the Button's `RenderTransform` to a
  `ScaleTransform` and animated `RenderTransform.ScaleX` from a `Style.Trigger`, while
  `MagneticBehavior` (spec section 10) replaces that same Button's `RenderTransform` with a
  `TranslateTransform`. The two silently fought, and the loser threw on every mouse-enter and
  mouse-leave - eight in a two-second cursor sweep. **Fix:** the scale now lives on the template's
  own root `Border` and is animated by name from `ControlTemplate.Triggers`, so translate composes
  on the outside and scale on the inside. Re-tested: three passes over every transport and dock
  button, zero exceptions logged.
- **The transport buttons still popped WPF's white system tooltip.** Session 2 removed these from
  the icon dock but not from Previous/Play/Next, so the brief's section 24 complaint was still
  visible on the most prominent control on the page. **Fix:** `ToolTipService.IsEnabled="False"`,
  the same treatment the dock already had. The `ToolTip` strings stay set for UI Automation.

### Diagnostics added

Set `ILLUMINASE_LOG_LEVEL=Debug` to log every `NotchActivationState` transition, whether the watch is
running, and the hot-zone rectangle. The notch is now driven by cursor polling against a rectangle,
so when it misbehaves there is nothing on screen to inspect - the log is the only way in. This is
what turned "the notch does not work" into a five-line trace showing exactly where it went wrong.

### Verification actually performed

| Check | Result |
| --- | --- |
| `dotnet build Illuminase.sln -t:Rebuild` | Clean, 0 warnings, 0 errors |
| `dotnet test` | 111/111 (105 before, plus 6 for `NotchGeometry`) |
| Background divide, pure-background rows | -14.79 before -> **-0.83** after |
| Dock glyph centring | -16.7 px before -> **+1.1 to +2.3 px** after, all seven buttons |
| Notch state machine | `Idle -> Anticipating -> Open`, stays Open; traced in the log |
| Notch panel on screen | Screenshotted open with artwork, title and transport |
| Play/Pause hover exception | 8 per sweep before -> **0** after |
| Transport tooltip | Screenshotted present, then absent |

**Still not independently verified, and left for the user:** the notch's *shape*. It opens and
holds now, but the settled capsule still shows a chamfered/stepped edge on one side rather than the
clean rounded geometry section 8 of the brief asks for, and the panel's uncovered corners show the
Mica backdrop. That is a shader/geometry question, not a lifecycle one, and it was outside this
pass's three goals.
