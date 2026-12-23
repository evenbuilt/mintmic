# Tests and builds MintMic's native parts, then puts them where the app picks them up:
#   mintmic-voice   the voice stages (also a plugin for those still using Equalizer APO)
#   mintmic-engine  the sound engine between the mic and the virtual mic, twice: the ordinary one that everyone gets, and
#                   the studio one with the bigger noise removal, which the installer adds for those who tick it
# Only needed after changing something in here; the built files are kept in the project.
$ErrorActionPreference = 'Stop'
$assets = Join-Path $PSScriptRoot '..\src\MintMic\Assets'
# Rust writes the full paths of its sources into what it builds. Shorten them, so nobody's user name ends up in MintMic.
$cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $env:USERPROFILE '.cargo' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$flags = "target.x86_64-pc-windows-msvc.rustflags=['--remap-path-prefix=$cargoHome=cargo', '--remap-path-prefix=$root=mintmic']"
foreach ($part in @(
    @{ Crate = 'mintmic-voice'; Built = 'mintmic_voice.dll'; To = 'Plugins' },
    @{ Crate = 'mintmic-engine'; Built = 'mintmic-engine.exe'; To = 'Engine' },
    @{ Crate = 'mintmic-engine'; Built = 'mintmic-engine.exe'; To = 'Studio'; As = 'mintmic-engine-studio.exe'; Features = 'studio' })) {
    $crate = Join-Path $PSScriptRoot $part.Crate
    # Kept apart, or the two engines would overwrite each other and build from scratch every time.
    $out = if ($part.Features) { 'target-' + $part.Features } else { 'target' }
    $more = @('--release', '--target-dir', $out) + $(if ($part.Features) { '--features', $part.Features })
    Push-Location $crate
    try {
        cargo --config $flags test @more
        if ($LASTEXITCODE -ne 0) { throw "$($part.Crate) failed its tests." }
        cargo --config $flags build @more
        if ($LASTEXITCODE -ne 0) { throw "$($part.Crate) did not build." }
    } finally { Pop-Location }
    $target = Join-Path $assets $part.To
    $built = Join-Path $crate "$out\release\$($part.Built)"
    $name = if ($part.As) { $part.As } else { $part.Built }
    New-Item -ItemType Directory -Force $target | Out-Null
    if ([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($built)).Contains($env:USERPROFILE)) { throw "$($part.Built) still holds a path from this PC." }
    Copy-Item $built (Join-Path $target $name) -Force
    Write-Host "Updated $((Resolve-Path (Join-Path $target $name)).Path)"
}
