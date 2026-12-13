<div align="center">

# Illuminase for Windows

**Your screen, lit by your music.**

[![Illuminase for Windows: a soft light around the edge of the display that moves with your music](docs/assets/hero.jpg)](docs/assets/illuminase-launch.mp4)

[Watch the launch video (54 s)](docs/assets/illuminase-launch.mp4) · [How it works](docs/ARCHITECTURE.md) · [Privacy](docs/PRIVACY.md) 

https://github.com/user-attachments/assets/7a468e1c-3839-447c-86b0-c83c15b25651

![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)
![.NET 9](https://img.shields.io/badge/.NET-9-512BD4?logo=dotnet&logoColor=white)
![Direct3D 11](https://img.shields.io/badge/Direct3D-11-222222)
![License: MIT](https://img.shields.io/badge/license-MIT-green)

</div>

Illuminase paints a soft band of light around the inside edge of your display and lets whatever you
are listening to move it. Bass swells along the bottom, mids along the sides, treble across the
top. The middle of the screen is never touched, every click goes straight through, and when
nothing is playing it costs almost nothing to leave on.

Inspired by [Lumn](https://www.trylumn.xyz/) for macOS. Illuminase is an independent project,
written from scratch for Windows. It is not affiliated with or endorsed by Lumn, and no code,
assets or branding from it are used. See [`docs/REFERENCE_ANALYSIS.md`](docs/REFERENCE_ANALYSIS.md)
for the features studied and how they were adapted to Windows.

<div align="center">

![The glow reacting to music](docs/assets/demo.gif)

</div>

## What it does

- **Reacts to system audio**, meaning what your speakers are playing. Amplitude, frequency
  bands and detected beats all drive the light. The microphone is never opened.
- **Two-colour gradients** interpolated in Oklab, with adjustable balance, glow and thickness,
  or colours taken from the current track's album art.
- **Six animation modes:** static, breathing, flow, pulse, rainbow and fully music-reactive.
- **Five music-sync modes:** off, pulse, beat, spectrum (bass to the bottom edge, mids to the
  sides, treble to the top) and full reactive.
- **Now-playing notch** at the top of the screen with playback controls, through the Windows
  media session (Spotify, browsers, anything that reports to SMTC).
- **Profiles** to save and switch whole looks.
- **Multi-monitor:** primary, a specific display, or all of them.
- **Stays out of the way:** lives in the tray, pauses for fullscreen apps and a locked session,
  drops to a lower frame rate and dimmer glow on battery.

Everything runs locally. No account, no cloud, no telemetry, no network requests.

## Install

Prebuilt installers will be posted on the [Releases](../../releases) page. Until then, build it
from source. You need the **.NET 9 SDK** and nothing else: no Windows SDK, no Visual Studio
workloads.

```bash
git clone https://github.com/mqndz/Illuminase.git
cd Illuminase
dotnet run --project src/Illuminase.App
```

To build the per-user installer yourself (no administrator rights needed to install it), see
[`docs/BUILD.md`](docs/BUILD.md#installer).

## Use it

Illuminase starts lighting immediately and puts an icon in the notification area. Click it for
settings: colours, animation, music sync, displays, profiles. Closing the settings window does
not stop the light; quit from the tray menu.

Start it with `--minimised` to skip the settings window (the startup entry does this).

Settings live in `%APPDATA%\Illuminase\`:

```
config.json     your settings
profiles/       named profiles
logs/           rolling log, 3 files, 2 MB each
```

Deleting that folder resets everything, or use About > Remove all Illuminase data in the app.

## Requirements

| | |
|---|---|
| OS | Windows 11, or Windows 10 1809+ with reduced media features |
| Architecture | x64 |
| Graphics | Any Direct3D 11 capable GPU, including integrated |
| Runtime | .NET 9 Desktop Runtime (or build self-contained) |
| Permissions | **None.** No administrator rights, no microphone permission |

## Measured performance

On an Intel Iris Xe integrated GPU driving 1920×1200 at 150% scaling:

| State | CPU | Working set |
|---|---|---|
| Idle (static light, music sync off) | **0.12%** | 144 MB |
| Music reactive, audio playing, 60 fps | **0.54%** | 166 MB |
| Settings window open, animating, live meters | 1.31% | 225 MB |

The idle figure is a design property rather than a tuning result: when nothing is animating,
the renderer stops presenting frames and the desktop compositor keeps showing the last one for
free.

## How it works

The overlay is not a WPF window. A transparent WPF window turns off hardware acceleration and
cannot pass clicks through, so the light is a raw Win32 window drawn with DirectComposition and
Direct3D 11, with an HLSL glow shader compiled at runtime. Audio comes from WASAPI loopback,
runs through an FFT and a beat detector, and feeds the lighting engine. WPF is used only for the
tray and the settings window. The full reasoning is in
[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md).

```
src/Illuminase.Core/        settings, Oklab colour engine, display enumeration, logging
src/Illuminase.Rendering/   D3D11 + DirectComposition, HLSL glow shader, lighting engine
src/Illuminase.Audio/       WASAPI loopback capture, FFT, band analysis, beat detection
src/Illuminase.Media/       now-playing via SMTC, album-art colour extraction
src/Illuminase.App/         WPF tray app, settings UI, notch panel
tests/Illuminase.Tests/     unit tests for the pure logic, plus a shader compile test
docs/                 architecture, reference analysis, build, testing, privacy
```

Dependencies point inward toward `Illuminase.Core`, which references nothing but the framework.

```bash
dotnet build Illuminase.sln
dotnet test
```

## Troubleshooting

**The light does not appear.** Check `%APPDATA%\Illuminase\logs\illuminase.log`. If it reports falling back
to the WARP software rasteriser, the graphics driver refused a hardware device. Update it.

**The light does not react to music.** Open Settings → Music. The status line names the output
device Illuminase is listening to. Illuminase hears what is *played*, so muting the system silences it too.

**The bottom edge is partly hidden.** The Windows taskbar composites above the overlay. There is
no way around this for a normal application.

**Nothing shows over my game.** Exclusive-fullscreen applications composite past every other
window. Illuminase detects this and pauses; you can change that in Settings → General.

**The light is on the wrong monitor.** Settings → Display. Resolutions there are in physical
pixels, which on a scaled display are larger than the numbers Windows shows.

## Status

Version 0.5. Overlay, renderer, animation, tray, settings, system-audio reactivity,
now-playing and album-art colours, profiles and the per-user installer all work. Anything not
implemented is either absent from the UI or labelled as such. Standing limitations are listed in
[`docs/REFERENCE_ANALYSIS.md`](docs/REFERENCE_ANALYSIS.md#8-known-limitations-of-this-recreation).
Lyrics are a possible future addition.

## Credits

- Inspired by [Lumn](https://www.trylumn.xyz/) for macOS
- Launch video made with [/brag](https://github.com/latent-spaces/brag)
- Rendering: [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) · Audio:
  [NAudio](https://github.com/naudio/NAudio) · Tray:
  [Hardcodet.NotifyIcon.Wpf](https://github.com/hardcodet/wpf-notifyicon) · Installer:
  [Velopack](https://github.com/velopack/velopack)

## Contributing

Issues and pull requests are welcome. Run `dotnet test` before opening a PR, and see
[`docs/TESTING.md`](docs/TESTING.md) for the manual checklist.

## License

MIT. See [`LICENSE`](LICENSE).
