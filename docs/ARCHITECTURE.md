# Architecture — Lumn for Windows

**Status:** Phases 1–5 implemented (scaffold, overlay, renderer, tray + settings UI, audio).
**Target:** Windows 11 x64. Degrades to Windows 10 1809+ with reduced media features.

---

## 1. Environment this was designed against

Every decision below was made after measuring the actual development machine, not from assumption.

| Check | Result | Consequence for the design |
|---|---|---|
| OS | Windows 11 Education, build 26200, x64 | DirectComposition, SMTC and Mica are all available. |
| .NET | SDK 9.0.203, WindowsDesktop runtime 9.0.4 | WPF is usable with no installation step. |
| GPU | **Intel Iris Xe, integrated only** | Fill-rate constrained. Rules out per-frame Gaussian blur. |
| Display | 1 × 1920×1200 @ 60 Hz at **150% scaling** | A non-DPI-aware process is told 1280×800. DPI correctness is load-bearing. |
| Second adapter | "Vivi Display Adapter" (virtual, inactive) | Available as a multi-monitor test target. |
| Battery | Present, on AC | The AC/battery code path is testable here. |
| Audio | Realtek HD Audio + Intel SST (USB / Bluetooth / digital mic) | Device-switch handling is testable here. |
| Windows SDK (`Windows Kits`) | **Not installed** | No `fxc.exe`. HLSL must be compiled at runtime. |
| Administrator rights | **None** | Rules out anything requiring an elevated installer. |

---

## 2. Technology choice

**C# / .NET 9 (`net9.0-windows10.0.19041.0`) · WPF for the settings UI · raw Win32 + DirectComposition + Direct3D 11 for the overlay · NAudio WASAPI loopback for audio · WinRT SMTC for now-playing.**

The brief named four candidate stacks. Evaluated against the criteria it listed (performance, low
CPU, low GPU, smooth animation, reliable system-audio capture, Windows integration, multi-monitor,
ease of development, maintainability, ease of distribution):

### Option A — C# + .NET + WinUI 3 — rejected

WinUI 3 needs the Windows App SDK runtime, which ships as an elevated installer; the alternative is
a self-contained deployment that adds tens of megabytes. **There are no administrator rights on the
target machine.** Beyond that, WinUI 3 has no good story for a per-pixel-alpha, click-through,
always-on-top overlay — the exact thing this product *is* — and unpackaged tray applications remain
second-class. The framework fights the primary use case.

### Option C — Tauri + Rust + WebView — rejected

A WebView2 process animating continuously would not meet the sub-2% idle CPU target on integrated
graphics, and §2 of the brief explicitly rules out depending on a browser. The overlay would also
have to be a native window regardless, so the WebView would only ever host the settings UI — paying
a browser-sized cost for the least demanding part of the app.

### Option D — C++ / Rust graphics layer + native UI — rejected on maintainability

Best raw performance, but the settings UI, tray plumbing, WinRT media integration, JSON
configuration and colour maths all become substantially more work. The brief asks to prioritise "a
working application over unnecessary complexity". The performance advantage over Option B is
negligible here because the hot path in Option B is already unmanaged GPU work.

### Option B — C# + WPF + DirectX / composition APIs — **chosen**

Runs today on this machine with zero installation. Gives WinRT projections for free (needed for
now-playing), a mature UI framework for the settings window, and — critically — lets the
performance-sensitive path bypass the managed UI framework entirely.

**The one trap in Option B**, and the single most important implementation decision in this
codebase: WPF's `AllowsTransparency="true"` silently disables hardware acceleration for that window.
Building the overlay as a WPF window would cost several percent CPU continuously and fail the brief.
So **the overlay is not a WPF window**. WPF is used only for the settings window, where it earns its
place.

---

## 3. Subsystem design

```
                          ┌────────────────────────────┐
                          │        Lumn.App (WPF)      │
                          │  tray · settings · preview │
                          └─────┬───────────────┬──────┘
                                │ settings      │ hosts
                                ▼               ▼
   ┌──────────────┐      ┌──────────────┐   ┌────────────────┐
   │  Lumn.Audio  │─────▶│  Lumn.Core   │──▶│ Lumn.Rendering │
   │ WASAPI · FFT │ sig  │ settings     │   │ D3D11 · DComp  │
   │ beat detect  │      │ colour/Oklab │   │ HLSL · overlay │
   └──────────────┘      │ displays     │   └────────────────┘
                         └──────────────┘
                                ▲
                         ┌──────┴───────┐
                         │  Lumn.Media  │  (Phase 6)
                         │ SMTC · art   │
                         └──────────────┘
```

Dependencies point inward toward `Lumn.Core`. `Lumn.Core` references nothing but the framework.

### 3.1 Overlay window (`Lumn.Rendering`)

One window per active display. Created as a raw Win32 window (registered class, no WPF, no
WinForms) with:

| Style | Why |
|---|---|
| `WS_EX_NOREDIRECTIONBITMAP` | Required for a DirectComposition swapchain. Removes the redirection surface entirely, so there is no CPU-side bitmap to maintain. |
| `WS_EX_LAYERED` | Required for click-through. See below. |
| `WS_EX_TRANSPARENT` | Hit-testing passes straight through — mouse and keyboard reach whatever is underneath. |
| `WS_EX_NOACTIVATE` | The overlay never steals focus or appears in Alt-Tab. |
| `WS_EX_TOOLWINDOW` | Keeps it out of the taskbar. |
| `WS_EX_TOPMOST` | Sits above ordinary windows. |
| `WS_POPUP` (no `WS_CAPTION`) | No chrome of any kind. |

**On `WS_EX_LAYERED`.** This document previously stated that the layered flag must be kept away
from DirectComposition because the two are competing compositing paths. That was wrong, and it
shipped a real bug: the overlay swallowed every click inside the glow band.

`WS_EX_TRANSPARENT` alone is not sufficient, and neither is answering `WM_NCHITTEST` with
`HTTRANSPARENT` — a harness confirmed the window procedure runs and returns `-1`, while clicks
still failed to reach the window underneath at all five points probed around the perimeter.
`WS_EX_LAYERED | WS_EX_TRANSPARENT` is the combination the window manager actually honours for
cross-process pass-through.

The compositing concern applies only to `UpdateLayeredWindow`, which Lumn never calls. A single
`SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA)` marks the window opaque at the layered level
— a layered window is not composited at all until its attributes have been set once — and leaves
per-pixel alpha to the premultiplied DirectComposition swapchain. Verified by re-capturing the
composited desktop after the change: the glow still renders.

The overlay also opts out of Windows 11 corner rounding via `DWMWA_WINDOW_CORNER_PREFERENCE`.
Without it DWM clips a small radius from each corner of a full-screen overlay, and the desktop
showing through reads as a dark notch where two edges of the light meet.

Positioned with `SetWindowPos(HWND_TOPMOST, …, SWP_NOACTIVATE)` to the **physical pixel bounds** of
its monitor.

`SetWindowRgn` additionally clips the window to the perimeter band, so the centre of the screen is
not merely transparent — it is not part of the window at all. This guarantees the "centre must remain
completely untouched" requirement structurally rather than by relying on alpha, and reduces the area
DWM has to composite.

### 3.2 Graphics pipeline

```
D3D11 device (BGRA_SUPPORT, FL 11_0+, WARP fallback)
   └─ DXGI factory
        └─ CreateSwapChainForComposition   (premultiplied alpha, flip-discard,
             │                              FRAME_LATENCY_WAITABLE_OBJECT)
             ▼
        DirectComposition device
             └─ target for HWND
                  └─ visual  ──▶  swapchain content
                       └─ Commit()
```

Premultiplied alpha is mandatory: the shader outputs `rgb * a` so DWM composites correctly.

### 3.3 The glow shader — analytic, not blurred

This is the core technical decision of the renderer. Blurring a 1920×1200 surface every frame on an
Iris Xe would cost far more than the entire app is allowed to. Instead the falloff is evaluated in
closed form per pixel:

```hlsl
d  = distance from this pixel to the nearest display edge, in physical pixels
u  = saturate(d / thickness)                  // 0 at the edge, 1 at the inner boundary
a  = falloff(u, glow)                         // smoothstep core + exponential tail
t  = perimeter arc-length parameter, 0..1 clockwise from the top-left corner
c  = gradientSample(t + flowOffset, primary, secondary, balance)   // interpolated in Oklab
out = float4(c * a * intensity, a * intensity)                     // premultiplied
```

Consequences that matter:

- **Geometry is four perimeter quads, never a full-screen quad.** Fill cost scales with
  `perimeter × thickness`, not with screen area, so a thin rim is nearly free.
- **Thickness** is a single uniform; changing it resizes the quads and the window region.
- **Glow** raises opacity, softens the falloff exponent and extends the tail together, so the light
  brightens without desaturating.
- **Gradient interpolation happens in Oklab**, not sRGB, so a blue-to-orange gradient does not pass
  through muddy grey.
- **Per-edge weights** (a `float4` uniform, one component per edge) let Spectrum mode drive bass to
  the bottom edge, mids to the sides and treble to the top with no extra draw calls.

### 3.4 Frame scheduling and the idle cost

A DXGI **waitable swapchain** is used with `Present(1, 0)`. The render thread blocks on the frame
latency waitable object, so pacing is vsync-driven with no timer and no spin. Battery mode presents
with a sync interval of 2, halving the rate.

The mechanism behind the idle target is **dirty-frame suppression**: the render loop tracks whether
any uniform changed and whether an animation or audio source is currently driving motion. If not, it
presents the settled frame once and then stops. DWM keeps compositing that frame at no cost to this
process. A static glow therefore costs approximately zero CPU and zero GPU on an ongoing basis. This
is the design, not an optimisation to be added later.

Blending is **premultiplied source-over** (`One` / `InverseSourceAlpha` on both colour and alpha),
not disabled. The four perimeter quads never overlap each other, so blending looks unnecessary — but
without it the shader replaces the alpha channel wherever it draws, which punches translucent holes
through the opaque background the settings preview clears to. Those holes then reveal whatever
pixels sit behind the `HwndHost` airspace. Against the transparent clear the overlay uses, blending
produces an identical result, so one state serves both.

### 3.4.1 Measured results

Taken on the machine described in §1 — Iris Xe integrated graphics, 1920×1200 at 150% scaling,
CPU averaged over the sampling window and normalised across 12 logical processors:

| State | CPU | Working set | Private bytes |
|---|---|---|---|
| Idle: tray only, static light, music sync off | **0.12%** | 144 MB | 100 MB |
| Music reactive, audio playing, 60 fps | **0.54%** | 166 MB | 117 MB |
| Idle breathing animation, no audio | 0.64% | 167 MB | — |
| Settings window open, animating, live meters at 20 Hz | 1.28% | 257 MB | 187 MB |

Comfortably inside the sub-2% target, including the worst case with the settings window open.
Working set was stable across a 35-second hold, showing no obvious leak. Memory is dominated by
the WPF framework and the two 1920×1200 swapchain buffers; it drops by roughly 110 MB when the
settings window is closed.

### 3.5 Displays (`Lumn.Core`)

`EnumDisplayMonitors` → `GetMonitorInfoW` → `GetDpiForMonitor` produce a `DisplayInfo` record
carrying device name, **physical** bounds, DPI scale, refresh rate (`EnumDisplaySettingsW`), primary
flag and a friendly name. The process is marked Per-Monitor-V2 DPI aware in the application
manifest, so `GetMonitorInfo` returns true physical pixels.

A hidden message-only window handles `WM_DISPLAYCHANGE`, `WM_DPICHANGED`, `WM_SETTINGCHANGE` and
`WM_POWERBROADCAST`, debounces them, and rebuilds the overlay set. Monitor disconnect tears down and
recreates cleanly; it never throws.

### 3.6 Audio (`Lumn.Audio`)

```
WasapiLoopbackCapture (default render endpoint)
   └─ capture thread: copy to a lock-free ring buffer, nothing else
        └─ analysis thread (~50 Hz):
             Hann window → 1024-point radix-2 FFT → magnitude spectrum
               ├─ RMS  ──────────────────────────────▶ level
               ├─ bands: bass 20–250, mid 250–2k, treble 2k–16k Hz
               │    └─ envelope follower: attack ≈15 ms, release ≈250 ms
               └─ spectral flux → adaptive threshold → beat events
```

**Loopback, never capture.** The application never opens an input endpoint, so the microphone is
never touched — this is a structural property of using `WasapiLoopbackCapture`, verifiable in the
Windows privacy settings (no microphone-usage indicator ever appears).

The asymmetric attack/release envelope is what makes the light breathe rather than flicker: it rises
almost immediately on a transient and decays slowly afterwards. Beat detection uses spectral flux
(the sum of positive bin-to-bin energy changes) against a rolling adaptive threshold with a
refractory period, which is far more reliable on real music than amplitude thresholding.

`IMMNotificationClient` notifications restart capture on default-device change, device arrival or
removal, and format change.

### 3.7 Settings, configuration and storage (`Lumn.Core`)

`%APPDATA%\Lumn\` — `config.json`, `profiles/`, `logs/`, `cache/`.

Serialised with `System.Text.Json` using a **source-generated** context (no reflection, faster
startup, trim-friendly). Writes are atomic: serialise to a temporary file, flush, then `File.Replace`
over the original, so a crash mid-write cannot corrupt the configuration. Unknown or missing fields
fall back to defaults rather than failing to load.

No account, no cloud, no network access for configuration.

### 3.8 Settings UI (`Lumn.App`)

WPF, with a hand-built dark design system — no third-party control library, and no stock WPF chrome
on any interactive control. `Theme/Tokens.xaml` holds the colour ramp, radii, spacing scale and
motion durations; `Theme/Controls.xaml` holds full control templates for sliders, toggles, buttons,
combo boxes and the navigation rail.

The window uses `WindowChrome` for a custom title bar and calls `DwmSetWindowAttribute` with
`DWMWA_SYSTEMBACKDROP_TYPE` (Mica) and `DWMWA_USE_IMMERSIVE_DARK_MODE` — about twenty lines of
interop instead of a UI-library dependency.

The **live preview hosts the real renderer** in a WPF `HwndHost` with its own DirectComposition
target. There is one implementation of the glow, so the preview cannot drift from what the overlay
actually shows. This also sidesteps WPF's `ShaderEffect`, which is limited to Shader Model 3.0 and
would need `fxc.exe` — not installed on this machine.

### 3.9 Shader compilation

HLSL is compiled at runtime via `D3DCompile` (`Vortice.D3DCompiler`) from an embedded resource. No
`fxc.exe`, therefore no Windows SDK dependency, and the shader source stays readable in the repo.

### 3.10 System tray (`Lumn.App`)

`Hardcodet.NotifyIcon.Wpf`, so the tray menu is a fully templated WPF menu matching the rest of the
design rather than a stock Win32 popup. The application uses `ShutdownMode.OnExplicitShutdown`:
closing the settings window hides it, and the lighting keeps running.

"Start with Windows" writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` — per-user, no
administrator rights required.

### 3.11 Power and fullscreen

AC/battery state comes from `RegisterPowerSettingNotification(GUID_ACDC_POWER_SOURCE)` — event
driven, so there is no polling loop. Fullscreen detection combines
`SHQueryUserNotificationState` (`QUNS_RUNNING_D3D_FULL_SCREEN`, `QUNS_PRESENTATION_MODE`) with a
foreground-window-bounds-versus-monitor-bounds comparison.

---

## 4. Dependencies

| Package | Version | Used for |
|---|---|---|
| `Vortice.Direct3D11`, `Vortice.DXGI`, `Vortice.DirectComposition`, `Vortice.D3DCompiler`, `Vortice.Mathematics` | 3.8.3 / 2.1.1 | Direct3D 11, DXGI, DirectComposition and runtime HLSL compilation bindings. |
| `NAudio` | 2.2.1 | WASAPI loopback capture and device notifications. |
| `Hardcodet.NotifyIcon.Wpf` | 2.0.1 | Templated WPF system-tray icon. |
| `CommunityToolkit.Mvvm` | 8.4.2 | Source-generated observable properties and commands for the settings UI. |

Deliberately **not** used: any UI control library (the design is bespoke), any logging framework (a
small rolling file logger suffices), any networking library (the app makes no network requests).

---

## 5. Privacy posture

- Microphone is never opened — only the render (output) endpoint, via loopback.
- No screen capture, no screen recording, no screenshot APIs.
- No audio leaves the process; analysis is entirely local and the buffer is a fixed-size ring that
  is overwritten continuously.
- Album-art colour extraction runs locally on the thumbnail bytes SMTC provides.
- No telemetry, no analytics, no crash reporting.
- The only outbound network request the app is capable of making is an explicit, user-initiated
  update check, and only when an update feed has been configured.

See `docs/PRIVACY.md` (Phase 7) for the full statement.
