# Builds the installer: .\installer\out\MintMicSetup.exe
# Usage:  powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
#   -WithVbCable          puts VB-CABLE inside. Needs VB-Audio's written agreement, see installer\README.md
#   -Certificate <thumb>  signs the app, its engine and the installer with that certificate from your store
#   -Test                 a separate "MintMic Test" copy that needs no admin rights, for trying the installer
# Needs the .NET 10 SDK and Inno Setup 6.7 or newer (https://jrsoftware.org/isdl.php).
param([switch]$WithVbCable, [string]$Certificate, [switch]$Test, [string]$TimestampUrl = 'http://timestamp.digicert.com')
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$here = Join-Path $root 'installer'
$work = Join-Path $here $(if ($Test) { 'work-test' } else { 'work' })
$out = Join-Path $here 'out'
$cable = Join-Path $here 'vb-cable'

function Find-First([string[]]$paths, [string]$missing) {
    $found = $paths | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $found) { throw $missing }
    $found
}

$iscc = Find-First @((Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source, "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") 'Inno Setup was not found. Get it from https://jrsoftware.org/isdl.php'
$local = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
$dotnet = @((Get-Command dotnet -ErrorAction SilentlyContinue).Source, $local) |
    Where-Object { $_ -and (Test-Path $_) -and (& $_ --list-sdks | Where-Object { $_ -like '10.*' }) } | Select-Object -First 1
if (-not $dotnet) { throw 'The .NET 10 SDK was not found. Install it from https://dotnet.microsoft.com/download/dotnet/10.0' }
$env:DOTNET_ROOT = Split-Path $dotnet

# ------------------------------------------------------------------ VB-CABLE, only when that's allowed
if ($WithVbCable) {
    # Its license: "It is not allowed to integrate the VB-CABLE package in another software installation procedure without Author agreement."
    if (-not (Get-ChildItem $cable -Filter 'agreement.*' -ErrorAction SilentlyContinue)) {
        throw "VB-CABLE may only go into an installer with VB-Audio's agreement. Put their written answer into $cable as agreement.pdf, .eml or .txt first."
    }
    foreach ($file in 'VBCABLE_Setup_x64.exe', 'vbaudio_cable64_win10.sys', 'vbaudio_cable64_win10.cat') {
        $path = Join-Path $cable "package\$file"
        if (-not (Test-Path $path)) { throw "Extract VB-CABLE's whole zip into $cable\package first ($file is missing)." }
        $signature = Get-AuthenticodeSignature $path
        $by = if ($file -like '*.exe') { 'BUREL VINCENT' } else { 'Microsoft Windows Hardware Compatibility Publisher' }
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike "*$by*") { throw "$file isn't signed the way it should be. Download VB-CABLE again from https://vb-audio.com/Cable/" }
    }
}

# ------------------------------------------------------------------ signing
$signtool = $null
if ($Certificate) {
    $signtool = Find-First @((Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1).FullName) 'signtool.exe was not found. It comes with the Windows SDK.'
    $Certificate = $Certificate -replace '\s', ''
}
$signArgs = @('sign', '/sha1', $Certificate, '/fd', 'SHA256')
if ($TimestampUrl) { $signArgs += '/tr', $TimestampUrl, '/td', 'SHA256' }
function Add-Signature([string]$file) {
    & $signtool @signArgs $file | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Signing $file failed." }
}

# ------------------------------------------------------------------ the app
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $work, $out | Out-Null
$engine = Join-Path $root 'src\MintMic\Assets\Engine\mintmic-engine.exe'
$plain = Join-Path $work 'engine-unsigned.exe'
$project = Join-Path $root 'src\MintMic\MintMic.csproj'
try {
    if ($signtool) {
        # The engine sits inside MintMic.exe, so it is signed before that is built. The project keeps the unsigned one.
        Copy-Item $engine $plain
        Add-Signature $engine
    }
    & $dotnet publish $project -c $(if ($Test) { 'Debug' } else { 'Release' }) -r win-x64 --self-contained true -o (Join-Path $work 'app') -nologo -v q `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false -p:PublishReadyToRun=true -p:DebugType=none -p:GenerateDocumentationFile=false
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
} finally { if (Test-Path $plain) { Move-Item $plain $engine -Force } }
$exe = Join-Path $work 'app\MintMic.exe'
$studio = Join-Path $work 'mintmic-engine-studio.exe'
Copy-Item (Join-Path $root 'src\MintMic\Assets\Studio\mintmic-engine-studio.exe') $studio
# Nothing of this PC may go out to other people: no user name, no folder. Looked for as plain text and as Windows writes it.
$private = @($env:USERPROFILE, $root) + @(@($env:USERNAME, $env:COMPUTERNAME) | Where-Object { $_.Length -ge 4 }) # a shorter one is part of ordinary words
foreach ($file in @(Get-ChildItem (Join-Path $work 'app') -Recurse -File) + (Get-Item $studio)) {
    $bytes = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($file.FullName))
    foreach ($word in $private) {
        if ($bytes.IndexOf($word, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $bytes.IndexOf(($word -replace '(.)', "`$1`0"), [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            throw "$($file.Name) holds something from this PC, so no installer was made. Look for: $word"
        }
    }
}
if ($signtool) { Add-Signature $exe; Add-Signature $studio }
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

# ------------------------------------------------------------------ the texts, for the installer's pages
function ConvertTo-Rtf([string]$markdown) {
    $rtf = New-Object Text.StringBuilder
    [void]$rtf.Append('{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\fs18 ')
    foreach ($line in $markdown -split '\r?\n') {
        if (-not $line.Trim()) { continue }
        $text = $line -replace '([\\{}])', '\$1'
        $text = -join ($text.ToCharArray() | ForEach-Object { if ([int]$_ -gt 126) { '\u{0}?' -f [int]$_ } else { $_ } })
        $text = $text -replace '\*\*(.+?)\*\*', '{\b $1}'
        [void]$rtf.Append($(switch -Regex ($text) {
            '^# (.+)'  { "\pard\sa140{\b\fs26 $($Matches[1])}\par " }
            '^## (.+)' { "\pard\sb160\sa80{\b\fs20 $($Matches[1])}\par " }
            '^- (.+)'  { "\pard\li280\fi-180\sa60\bullet  $($Matches[1])\par " }
            default    { "\pard\sa120 $text\par " }
        }))
    }
    $rtf.Append('}').ToString()
}
$open = @()
foreach ($name in 'terms', 'privacy', 'open-source') {
    $source = Get-Content (Join-Path $root "$($name.ToUpper()).md") -Raw -Encoding UTF8
    [IO.File]::WriteAllText((Join-Path $work "$name.rtf"), (ConvertTo-Rtf $source), [Text.Encoding]::ASCII)
    if ($source -match 'DRAFT' -or $source -cmatch '\[[A-Z][A-Z ,]+\]') { $open += "$($name.ToUpper()).md" }
}

# ------------------------------------------------------------------ the installer
$options = @("/DAppVersion=$version", "/DAppDir=$work\app", "/DWork=$work", "/DOut=$out", '/Q')
if ($WithVbCable) { $options += '/DWithVbCable' }
if ($Test) { $options += '/DTest' }
if ($signtool) { $options += '/DSign', ('/Smintmic=$q' + $signtool + '$q ' + ($signArgs -join ' ') + ' $f') }
& $iscc @options (Join-Path $here 'MintMic.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)" }
Remove-Item $work -Recurse -Force

$setup = Join-Path $out $(if ($Test) { 'MintMicSetup-test.exe' } else { 'MintMicSetup.exe' })
'{0}  {1:N1} MB, version {2}' -f $setup, ((Get-Item $setup).Length / 1MB), $version
'SHA-256  ' + (Get-FileHash $setup -Algorithm SHA256).Hash.ToLower()
'VB-CABLE ' + $(if ($WithVbCable) { 'is inside.' } else { 'is not inside. MintMic guides people to it.' })
if (-not $signtool) { 'Not signed. Windows will warn people when they open it.' }
if ($open) { "Not ready to share yet: $($open -join ' and ') still say DRAFT or have [blanks] to fill in." }
