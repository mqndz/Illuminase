# Reference Analysis — Lumn (macOS)

**Reference:** <https://www.trylumn.xyz/>
**Analysed:** 20 August 2026
**Purpose:** understand the product concept well enough to independently reimplement it for Windows.

> **Scope boundary.** This document records *what the product does and how it behaves*, observed from
> its public marketing site. No proprietary source code, artwork, icons, wordmark, or licence
> mechanism is copied or reproduced. Everything in `src/` is an independent implementation of the
> general concept: an ambient perimeter light that reacts to system audio.

---

## 1. What the product is

Lumn is a background utility for macOS that paints a soft band of coloured light around the inside
edge of the display. The light can hold a fixed colour, drift through a gradient, follow the colours
of the album art of whatever is playing, or move in time with the music. It is sold as a one-time
purchase, runs from the menu bar, and is explicitly positioned as a *mood* accessory rather than a
productivity tool.

Marketing copy captured from the site:

| Copy | What it tells us |
|---|---|
| "Ambient lighting for your Mac, that syncs with all your songs — see your lights react every beat" | Beat-level reactivity is the headline feature, not just amplitude. |
| "Make your Mac your mood" | Positioning: aesthetic/ambient, not utility. |
| "Every part of the light is yours to move — the color it throws, whether it dances or holds still, how far it spills, how thick it sits" | Enumerates the four primary axes of control: **colour**, **animation on/off**, **spread/glow**, **thickness**. |
| "whisper along the bezel to a wash that fills the whole room" | The thickness/glow range must span from a barely-there rim to a large ambient wash. |
| "Install in five steps" / "No installer, no account" | Frictionless setup; no sign-in, no cloud. |

## 2. Feature inventory

- Ambient rim lighting drawn on the display edges, centre of the screen untouched.
- Music synchronisation driven by **system audio**, explicitly *not* the microphone.
- Beat-reactive motion (the site stresses "react every beat", not merely "react to volume").
- Album-art colour following — the light adopts the palette of the artwork of the current track.
- Manual colour override when the user does not want album colours.
- Two-colour gradient with an adjustable balance between them (the site shows a 60% / 40% split).
- Colour wheel pickers for primary and secondary.
- Animation toggle: music sync versus a static hold.
- Thickness slider.
- Glow intensity dial.
- Notch compatibility option (MacBook-specific).
- Display selection (the site shows "Built-in Retina Display").
- Menu-bar surface for day-to-day tuning; the app lives there rather than in the Dock.
- A lock-screen now-playing card with a "liquid glass" aesthetic.
- Auto-updates via Sparkle.
- Licence-key entry in the menu bar.

## 3. Stated requirements of the original

- macOS 14 or later
- Apple silicon
- One-time purchase
- Distributed as a DMG (drag to Applications), with an audio permission grant during setup

## 4. Interaction model

The original is a **menu-bar-first** application. There is no primary window in the usual sense; the
controls hang off the menu-bar item, and the visible product is the light itself. This matters for
the Windows adaptation: the equivalent is a tray-first application, and the settings window must be
genuinely optional — closing it may not stop the lighting.

The control surface is small and opinionated. There are on the order of ten controls, not a
preferences tree. Any Windows version that grows a large tabbed configuration dialog has missed the
point of the product, even if it is more "complete".

## 5. Behavioural expectations inferred from the copy

- **Smoothness is the product.** "See your lights react every beat" combined with "whisper along the
  bezel" implies motion that is continuous and eased, never stepped or strobing. A naive
  amplitude-to-brightness mapping would look cheap; envelope following with a fast attack and a slow
  release is required.
- **Colour changes are transitions, not cuts.** Album art changing between tracks must crossfade.
- **The app is invisible when idle.** It runs continuously, so it must cost approximately nothing
  when nothing is happening.

## 6. Windows adaptation decisions

The brief (§33) asks: *"What would Lumn look and feel like if its developers had originally built it
specifically for Windows?"* — not how to port Mac behaviour. Mapping:

| macOS concept in the original | Windows equivalent chosen here | Notes |
|---|---|---|
| Menu-bar item + popover | **System tray icon + tray menu**, plus a real settings window | Windows users expect a tray icon for background utilities; a menu-bar-style popover alone would feel foreign. |
| macOS system-audio capture permission (needs a driver or ScreenCaptureKit consent) | **WASAPI loopback** on the default render endpoint | No permission prompt, no driver, no admin rights required. A genuine Windows advantage over the original. |
| `NSScreen` / Retina display model | `EnumDisplayMonitors` + Per-Monitor-V2 DPI awareness, all geometry in **physical pixels** | Windows mixes logical and physical coordinates; the original does not have this problem. |
| Notch compatibility | **Not applicable — omitted** | No Windows laptop class has a menu-bar-occluding notch in the way MacBooks do. Shipping a control for it would be a fake feature (§32). |
| Lock-screen now-playing card | **Optional floating now-playing window** (Music > Show now-playing card) | Windows exposes no lock-screen surface to third-party applications. A hard platform limitation, documented rather than faked. |
| Now-playing metadata (`MPNowPlayingInfoCenter`) | `GlobalSystemMediaTransportControlsSessionManager` (WinRT SMTC) | Coverage varies by player; see limitations. |
| Sparkle auto-update | **Velopack** per-user installer + update feed | Closest Windows analogue: no admin rights, delta updates. |
| Apple silicon requirement | x64 Windows 11 with any Direct3D 11 capable GPU | Includes integrated graphics, which drives the renderer design. |
| Licence key / one-time purchase | **Not implemented** | Out of scope for this recreation; no licensing or payment mechanism is reproduced. |
| "Liquid glass" visual language | Bespoke dark theme with Mica backdrop and translucent cards | Windows-native materials, same mood. |

## 7. Technical challenges identified

1. **A transparent, click-through, GPU-composited overlay.** The obvious WPF route
   (`AllowsTransparency="true"`) silently drops the window into software rendering, which would cost
   several percent CPU continuously. Solved with a raw Win32 window plus DirectComposition — see
   `ARCHITECTURE.md`.
2. **Glow without blur.** A full-surface Gaussian blur every frame is unaffordable on the integrated
   GPU this is being developed against. Solved with an analytic distance-field falloff in a pixel
   shader.
3. **Idle cost.** The app runs all day. Anything that ticks a timer at 60 Hz while nothing is
   changing fails the brief. Solved with dirty-frame suppression: when nothing animates, nothing is
   presented, and DWM keeps compositing the last frame for free.
4. **DPI.** The development machine runs 1920x1200 at 150% scaling. A non-DPI-aware process is told
   the screen is 1280x800. Any overlay that trusts logical coordinates will be visibly wrong by a
   third. Per-Monitor-V2 awareness is mandatory, not a nicety.
5. **Audio device churn.** Users switch to Bluetooth headphones mid-track. WASAPI loopback is bound
   to a specific endpoint and must be torn down and restarted on default-device change.
6. **Distinguishing "silence" from "nothing playing".** WASAPI loopback returns silence-filled
   buffers when a render stream exists but is quiet, and stops delivering entirely when no stream is
   open at all. Both must map onto the same idle behaviour.
7. **Exclusive-fullscreen applications.** A topmost layered window cannot composite over a true
   exclusive-fullscreen swapchain. Detect and pause rather than pretend.

## 8. Known limitations of this recreation

Documented rather than stubbed, per §32 of the brief ("do not fake features"):

| Limitation | Reason |
|---|---|
| No notch compatibility control | No Windows equivalent exists. |
| No lock-screen lighting or lock-screen now-playing card | Windows gives third-party apps no lock-screen rendering surface. |
| Lighting cannot draw over exclusive-fullscreen apps | OS composition limitation; the app detects this and pauses instead. |
| Album art unavailable for some players | SMTC metadata is published at the discretion of each player. Falls back to configured colours. |
| No licensing, purchase, or account system | Deliberately out of scope. |
| "Check for updates" reports when no feed is configured | Rather than showing a fake "you are up to date". |
