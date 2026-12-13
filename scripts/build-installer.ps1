#Requires -Version 5.1
<#
    Builds a distributable Illuminase installer with Velopack (vpk).

    Chosen over WiX/MSI specifically because it produces a per-user install that needs no
    administrator rights - see docs/BUILD.md's Installer section and
    docs/REFERENCE_ANALYSIS.md §6 for why. Both steps below - publishing and packing - are
    plain file operations with no elevation prompt, so this runs end to end on a machine with
    no admin rights, which is also why it is safe to run on the machine this was built on.

    Usage: pwsh ./scripts/build-installer.ps1 [-Version <string>]
#>
param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

try {
    if (-not $Version) {
        $propsContent = Get-Content (Join-Path $repoRoot 'Directory.Build.props') -Raw
        if ($propsContent -notmatch '<Version>([^<]+)</Version>') {
            throw 'Could not read <Version> from Directory.Build.props; pass -Version explicitly.'
        }
        $Version = $Matches[1]
    }

    Write-Host "Building Illuminase installer, version $Version" -ForegroundColor Cyan

    $publishDir = Join-Path $repoRoot 'publish\standalone'
    if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

    Write-Host "`n-- Publishing a self-contained, ReadyToRun build --" -ForegroundColor Cyan
    dotnet publish (Join-Path $repoRoot 'src\Illuminase.App') `
        -c Release -r win-x64 --self-contained true `
        -p:PublishReadyToRun=true `
        -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

    Write-Host "`n-- Packing with Velopack (per-user, no elevation) --" -ForegroundColor Cyan
    dotnet tool run vpk pack `
        --packId Illuminase `
        --packVersion $Version `
        --packDir $publishDir `
        --packTitle 'Illuminase for Windows' `
        --packAuthors 'Illuminase for Windows contributors' `
        --mainExe Illuminase.exe `
        --icon (Join-Path $repoRoot 'assets\illuminase.ico') `
        --instLocation PerUser `
        --shortcuts StartMenuRoot
    if ($LASTEXITCODE -ne 0) { throw 'vpk pack failed.' }

    Write-Host "`nDone. Installer is under Releases\." -ForegroundColor Green
}
finally {
    Pop-Location
}
