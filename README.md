# Lumn for Windows

Ambient lighting around the edge of your display, reacting to whatever you are listening to.

An independent Windows implementation of the [Lumn](https://www.trylumn.xyz/) concept — an
ambient perimeter light that follows your music. Not affiliated with, endorsed by, or derived
from the original macOS application; no proprietary code, assets or branding are reproduced.
See [`docs/REFERENCE_ANALYSIS.md`](docs/REFERENCE_ANALYSIS.md) for what was studied and how it
was adapted to Windows.

---

## What it does

- Paints a soft band of light around the inside edge of your display. The centre of the screen
  is never touched, and the light is completely click-through.
- Reacts to **system audio** — what your speakers are playing. Amplitude, frequency bands and
  detected beats all drive the light.
- Two-colour gradients interpolated in Oklab, with adjustable balance, glow and thickness.
- Six animation modes: static, breathing, flow, pulse, rainbow, and fully music-reactive.
- Five music-sync modes: off, pulse, beat, spectrum (bass to the bottom edge, mids to the
  sides, treble to the top) and full reactive.
- Multi-monitor: primary, a specific display, or all of them.
- Lives in the system tray. Closing the settings window does not stop the light.
- Pauses itself for fullscreen apps, on a locked session, and optionally on low battery.
- Drops to a lower frame rate and dimmer glow on battery.

Everything runs locally. No account, no cloud, no telemetry, no network requests.

## Requirements

| | |
|---|---|
| OS | Windows 11, or Windows 10 1809+ with reduced media features |
| Architecture | x64 |
| Graphics | Any Direct3D 11 capable GPU, including integrated |
| Runtime | .NET 9 Desktop Runtime (or build self-contained) |
| Permissions | **None.** No administrator rights, no microphone permission |

## Measured performance

On the development machine — an Intel Iris Xe integrated GPU driving 1920×1200 at 150% scaling:

| State | CPU | Working set |
|---|---|---|
| Idle (static light, music sync off) | **0.12%** | 144 MB |
| Music reactive, audio playing, 60 fps | **0.54%** | 166 MB |
| Settings window open, animating, live meters | 1.31% | 225 MB |

The idle figure is the interesting one, and it is a design property rather than a tuning
result: when nothing is animating the renderer stops presenting frames entirely and DWM keeps
compositing the last one for free. A static glow therefore costs almost nothing to leave on
all day.

## Installation

Download `Lumn-win-Setup.exe` from the releases page and run it — no administrator rights
needed, it installs per-user. See [`docs/BUILD.md`](docs/BUILD.md#installer) to build it
yourself. To run from source instead, build and launch `Lumn.exe` directly. Either way, it
puts an icon in the notification area and starts lighting immediately.

Settings live in `%APPDATA%\Lumn\`:

```
config.json     your settings
profiles/       named profiles
logs/           rolling log, 3 files, 2 MB each
cache/          unused - album-art colours are kept in memory only
```

Deleting that folder resets everything, or use About > Remove all Lumn data in the app itself.

## Development setup

```bash
git clone <this repo>
cd Lumn-Windows-Recreation
dotnet build LumnWindows.sln
dotnet run --project src/Lumn.App
```

You need the **.NET 9 SDK**. Nothing else — no Windows SDK, no Visual Studio workloads. The
HLSL shader is compiled at runtime via `D3DCompile`, so `fxc.exe` is not required.

`--minimised` starts without opening the settings window; this is what the startup entry uses.

## Building

See [`docs/BUILD.md`](docs/BUILD.md) for release builds and self-contained publishing.

## Project layout

```
src/Lumn.Core/        settings, Oklab colour engine, display enumeration, logging
src/Lumn.Rendering/   D3D11 + DirectComposition, HLSL glow shader, lighting engine
src/Lumn.Audio/       WASAPI loopback capture, FFT, band analysis, beat detection
src/Lumn.Media/       now-playing via SMTC, album-art colour extraction
src/Lumn.App/         WPF tray app, settings UI, live preview
tests/Lumn.Tests/     unit tests for the pure logic
docs/                 architecture, reference analysis, build, testing, privacy
```

Dependencies point inward toward `Lumn.Core`, which references nothing but the framework.

## Troubleshooting

**The light does not appear.** Check `%APPDATA%\Lumn\logs\lumn.log`. If it reports falling back
to the WARP software rasteriser, the graphics driver refused a hardware device — update it, or
leave GPU acceleration on and accept the slower path.

**The light does not react to music.** Open Settings → Music. The status line names the output
device Lumn is listening to. If it says no device was found, Windows has no default playback
endpoint. Note that Lumn hears what is *played*, so muting the system silences it too.

**The bottom edge is partly hidden.** The Windows taskbar composites above the overlay. There is
no way around this for a normal application.

**Nothing shows over my game.** Exclusive-fullscreen applications composite past every other
window. Lumn detects this and pauses; you can change that in Settings → General.

**The light is on the wrong monitor.** Settings → Display. Resolutions there are in real
physical pixels, which on a scaled display are larger than the numbers Windows shows.

## Status

All 8 phases of the build plan are complete: overlay, renderer, animation, tray, settings UI,
system-audio reactivity, now-playing/album-art via SMTC, profiles, and an expanded automated
test suite, plus a per-user installer.

Anything not implemented is either absent from the UI or labelled as such in it. Nothing in the
interface claims to do something it does not — see
[`docs/REFERENCE_ANALYSIS.md`](docs/REFERENCE_ANALYSIS.md) §8 for the standing limitations.
Lyrics are a possible future addition, not yet started.

## Licence

MIT. See [`LICENSE`](LICENSE).
