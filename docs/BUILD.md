# Building Illuminase for Windows

## Prerequisites

**The .NET 9 SDK, and nothing else.**

That is worth stating plainly, because a Direct3D application normally implies a Windows SDK
install. Illuminase compiles its HLSL at runtime through `D3DCompile` (shipped in `d3dcompiler_47.dll`,
present on every Windows 10 and 11 machine), so there is no `fxc.exe` dependency and no build-time
shader step. Visual Studio is optional; the whole solution builds from the command line.

| | |
|---|---|
| .NET SDK | 9.0.100 or later |
| OS to build on | Windows 10 1809+ / Windows 11, x64 |
| Windows SDK | **not required** |
| Visual Studio | optional |

Check what you have:

```bash
dotnet --list-sdks
```

## Debug build

```bash
dotnet build Illuminase.sln
dotnet run --project src/Illuminase.App
```

Debug builds compile the shader with `ShaderFlags.Debug | SkipOptimization`, which makes it
readable in a graphics debugger such as PIX or RenderDoc at some cost in fill rate. Release builds
use `OptimizationLevel3`.

Useful arguments:

| Argument | Effect |
|---|---|
| `--minimised` | Start in the tray without opening the settings window. This is what the startup registry entry uses. |

## Release build

```bash
dotnet build Illuminase.sln -c Release
```

Output lands in `src/Illuminase.App/bin/Release/net9.0-windows10.0.19041.0/`.

## Publishing

### Framework-dependent (small, needs the runtime installed)

```bash
dotnet publish src/Illuminase.App -c Release -r win-x64 --self-contained false -o publish/framework
```

Roughly 5 MB. Requires the [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)
on the target machine.

### Self-contained (larger, runs anywhere)

```bash
dotnet publish src/Illuminase.App -c Release -r win-x64 --self-contained true -o publish/standalone
```

Roughly 150 MB, or about 70 MB with trimming. **Do not enable trimming without testing**: WPF is
only partially trim-compatible, and the reflection-based parts of XAML resource loading break in
ways that only show up at runtime. The settings serialiser already uses a source-generated
`JsonSerializerContext`, so that part is safe either way.

Single-file publishing (`-p:PublishSingleFile=true`) works, but WPF still extracts native
components to a temporary directory on first run, so it is a packaging convenience rather than a
genuine single binary.

### Ready-to-run

```bash
dotnet publish src/Illuminase.App -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o publish/r2r
```

Cuts cold-start time noticeably, which matters for something launched at login.

## Tests

```bash
dotnet test
```

The suite covers the pure logic — colour conversion, envelope followers, beat detection against
synthetic signals, configuration round-tripping, and monitor geometry. Rendering and audio capture
need a GPU and a sound device, so they are covered by the manual checklist in
[`TESTING.md`](TESTING.md) instead.

## Installer

Built with [Velopack](https://velopack.io/), installed as a local .NET tool (`.config/dotnet-tools.json`,
already committed):

```bash
dotnet tool restore
pwsh ./scripts/build-installer.ps1
```

The script publishes a self-contained, ReadyToRun `win-x64` build and packs it with `vpk`. Output
lands in `Releases/`: `Illuminase-win-Setup.exe` (the installer), `Illuminase-win-Portable.zip`, and the
`.nupkg`/`RELEASES` files a future update feed would serve.

Velopack was chosen over WiX/MSI because it produces a **per-user** installer that needs no
administrator rights, and supports delta updates — the closest Windows equivalent to the Sparkle
updater the macOS original uses. See `REFERENCE_ANALYSIS.md` §6. `--instLocation PerUser` is
passed explicitly so the installer never prompts for or requires elevation, matching this
project's own no-admin-rights build environment as well as the target user's machine.

**WPF integration note:** Velopack needs `VelopackApp.Build().Run()` to execute before anything
else in the process, including WPF's own startup — so `Illuminase.App.csproj` reclassifies `App.xaml`
from `ApplicationDefinition` to `Page` and `Program.cs` supplies an explicit `Main()` that calls
it first, then constructs and runs the WPF `Application`. This is a no-op on every launch except
the ones the installer performs for its install/update/uninstall hooks.

Verified end to end on this machine: `scripts/build-installer.ps1` runs to completion with no
UAC prompt, and `vpk pack` confirms the `VelopackApp.Run()` call is present
(`Verified VelopackApp.Run() in 'System.Void Illuminase.App.Program::Main()'`) before producing
`Illuminase-win-Setup.exe`. Running the resulting installer and exercising install/uninstall end to
end is part of the manual checklist in `docs/TESTING.md` rather than this build script, since it
actually installs the application.

## Troubleshooting the build

**`NETSDK1045` or an unknown target framework.** The SDK is older than 9.0. `dotnet --list-sdks`.

**Restore fails behind a corporate proxy.** Check `dotnet nuget list source` points at
`https://api.nuget.org/v3/index.json` and that the proxy allows it.

**`Vortice.*` will not resolve.** The rendering project pins exact versions; do not float them.
Vortice tracks Direct3D fairly closely and minor versions have changed enum names before.

**XAML `MC4111: Cannot find the Trigger target`.** A `Setter` inside a `ControlTemplate.Triggers`
cannot target a `Freezable` such as a transform by name. Animate it with a `Storyboard` instead —
`Theme/Controls.xaml` does exactly this for the slider thumb.
