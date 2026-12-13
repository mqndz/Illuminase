# Privacy

Illuminase does everything on your machine. This document says exactly what it touches and, just as
importantly, what it cannot touch.

## What Illuminase reads

| | |
|---|---|
| **System audio output** | Via WASAPI loopback on the default render endpoint — the audio Windows is already sending to your speakers or headphones. |
| **Display topology** | Monitor names, resolutions, refresh rates and DPI, so the overlay can be positioned correctly. |
| **Power state** | Whether you are on mains or battery, and the battery percentage, for the battery optimisations. |
| **Foreground window geometry** | The class name, owning process name and rectangle of the foreground window, only to decide whether a fullscreen app is running. Window *contents* are never read. |
| **Now-playing metadata** | Title, artist, album, playback state and artwork, from whatever app currently owns the Windows System Media Transport Controls session (Spotify, a browser, etc.), via the built-in `Windows.Media.Control` API. This is an OS-level broadcast every SMTC-registered app already publishes to the system - Illuminase does not integrate with Spotify or any other player specifically, needs no login, and makes no network request to get it. Album-art colours are extracted from the artwork bytes locally and are never written to disk. |

## What Illuminase cannot do

These are structural properties of how it is built, not promises about behaviour:

- **The microphone is never opened.** The audio code only ever constructs
  `WasapiLoopbackCapture`, which attaches to an *output* device. There is no code path in the
  application that can reach a capture endpoint. You can verify this: Windows shows a microphone
  indicator in the system tray whenever any application has one open, and Illuminase never triggers it.
  Settings → Privacy → Microphone will also never list Illuminase.
- **The screen is never captured.** Illuminase calls no screen-capture, duplication or recording API.
  It draws *onto* the screen and never reads back from it.
- **Nothing is recorded.** Audio lives in a single fixed-size ring buffer of about one second,
  which is continuously overwritten. It is never written to disk, never copied elsewhere, and is
  gone when the process exits.
- **There is no network code.** The application makes no HTTP requests, opens no sockets, and
  contains no telemetry, analytics or crash-reporting SDK. The one place a network request is
  even contemplated is an explicit, user-initiated update check, which in this build reports that
  no update feed is configured rather than contacting anything.
- **There is no account.** Nothing to sign into, and no licence check.

## What Illuminase writes

Everything under `%APPDATA%\Illuminase\`:

| Path | Contents |
|---|---|
| `config.json` | Your settings. Colours, sliders, chosen display, performance options. |
| `profiles/` | Named profiles - the same settings, saved under a name so you can switch between them. |
| `logs/` | A rolling log — 3 files, 2 MB each. Diagnostics only: device names, resolutions, errors. No audio, no window titles, no personal data. |
| `cache/` | Unused. Album-art colours are kept in memory only, for as long as a track is playing, and are never written to disk. |

One registry value, only if you turn on "Start with Windows":

```
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run
    Illuminase = "<path to Illuminase.exe>" --minimised
```

Per-user, so it needs no administrator rights. Turning the setting off deletes it.

Deleting `%APPDATA%\Illuminase\` and that registry value removes every trace of Illuminase from the system.

## Permissions required

**None.** Illuminase runs `asInvoker` — no elevation, no UAC prompt, no Windows capability or privacy
permission of any kind. WASAPI loopback needs no consent because it captures output rather than
input, which is a genuine advantage over the macOS original, where system-audio capture requires
either a virtual audio driver or an explicit permission grant.

## A note on the development harness

The repository history mentions a DXGI Desktop Duplication test harness, used during development
to verify that the overlay was actually compositing (ordinary GDI screen capture cannot see
DirectComposition content). That harness was a throwaway tool kept outside the repository. **No
screen-capture code ships in the application**, and none is present anywhere under `src/`.
