# Tests and builds MintMic's native parts, then puts them where the app picks them up:
#   mintmic-voice   the voice stages (also a plugin for those still using Equalizer APO)
#   mintmic-engine  the sound engine between the mic and the virtual mic
# Only needed after changing something in here; the built files are kept in the project.
$ErrorActionPreference = 'Stop'
$assets = Join-Path $PSScriptRoot '..\src\MintMic\Assets'
# Rust writes the full paths of its sources into what it builds. Shorten them, so nobody's user name ends up in MintMic.
$cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $env:USERPROFILE '.cargo' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$flags = "target.x86_64-pc-windows-msvc.rustflags=['--remap-path-prefix=$cargoHome=cargo', '--remap-path-prefix=$root=mintmic']"
foreach ($part in @(
    @{ Crate = 'mintmic-voice'; Built = 'mintmic_voice.dll'; To = 'Plugins' },
    @{ Crate = 'mintmic-engine'; Built = 'mintmic-engine.exe'; To = 'Engine' })) {
    $crate = Join-Path $PSScriptRoot $part.Crate
    Push-Location $crate
    try {
        cargo --config $flags test --release
        if ($LASTEXITCODE -ne 0) { throw "$($part.Crate) failed its tests." }
        cargo --config $flags build --release
        if ($LASTEXITCODE -ne 0) { throw "$($part.Crate) did not build." }
    } finally { Pop-Location }
    $target = Join-Path $assets $part.To
    $built = Join-Path $crate "target\release\$($part.Built)"
    if ([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($built)).Contains($env:USERPROFILE)) { throw "$($part.Built) still holds a path from this PC." }
    Copy-Item $built $target -Force
    Write-Host "Updated $((Resolve-Path (Join-Path $target $part.Built)).Path)"
}
