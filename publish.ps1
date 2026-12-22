# Builds MintMic into one self-contained, windowed exe: .\publish\MintMic.exe
# Usage:  powershell -ExecutionPolicy Bypass -File .\publish.ps1
#         ... -OpenSource   leaves out the Community tab and builds into .\publish-open-source
param([switch]$OpenSource)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# Use a dotnet that can build: the one on PATH may be runtime-only, so fall back to the per-user SDK.
$local = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
$dotnet = @((Get-Command dotnet -ErrorAction SilentlyContinue).Source, $local) |
    Where-Object { $_ -and (Test-Path $_) -and (& $_ --list-sdks | Where-Object { $_ -like '10.*' }) } |
    Select-Object -First 1
if (-not $dotnet) { throw 'The .NET 10 SDK was not found. Install it from https://dotnet.microsoft.com/download/dotnet/10.0' }
$env:DOTNET_ROOT = Split-Path $dotnet

# Build next to the old copy and swap only when it worked, so a failed build never leaves you without an exe.
$name = if ($OpenSource) { 'publish-open-source' } else { 'publish' }
$final = Join-Path $root $name
$out = Join-Path $root "$name-new"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

# Without this the project decides itself: the Community tab is in when its folder is there.
$community = @(if ($OpenSource) { '-p:HasCommunity=false' })
& $dotnet publish (Join-Path $root 'src\MintMic\MintMic.csproj') `
    -c Release -r win-x64 --self-contained true -o $out -nologo `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:PublishReadyToRun=true `
    -p:DebugType=none `
    -p:GenerateDocumentationFile=false `
    @community
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

New-Item -ItemType Directory -Force $final | Out-Null
try { Get-ChildItem $out | Move-Item -Destination $final -Force -ErrorAction Stop }
catch { throw "Built fine, but the old copy in $final is in use. Quit MintMic from its tray icon and run this again. The new build is in $out." }
Remove-Item $out -Recurse -Force

$exe = Join-Path $final 'MintMic.exe'
'{0}  {1:N1} MB' -f $exe, ((Get-Item $exe).Length / 1MB)
