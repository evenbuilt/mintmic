# Puts every license of what's inside MintMic into LICENSES.txt, for the installer and the website.
# Usage:  powershell -ExecutionPolicy Bypass -File .\licenses.ps1     (after adding or updating a library)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dotnet = Join-Path $env:USERPROFILE '.dotnet'
function Read-Text($path) { (Get-Content $path -Raw -Encoding UTF8) -replace "`r`n", "`n" }
$line = '=' * 78
$parts = @(
    @('NAudio 2.2.1 (MIT) https://github.com/naudio/NAudio', "$root\installer\licenses\naudio.txt"),
    @('Inter (SIL Open Font License 1.1) https://github.com/rsms/inter', "$root\src\MintMic\Assets\Fonts\OFL-Inter.txt"),
    @('Lucide (ISC and MIT) https://github.com/lucide-icons/lucide', "$root\installer\licenses\lucide.txt"),
    @('.NET for Windows (Microsoft .NET Library license, source under MIT) https://github.com/dotnet/runtime', "$dotnet\LICENSE.txt"),
    @('WPF (MIT) https://github.com/dotnet/wpf', "$root\installer\licenses\wpf.txt"),
    @('RNNoise plugin 1.22 by werman (GNU GPL 3.0) https://github.com/werman/noise-suppression-for-voice', "$root\src\MintMic\Assets\Plugins\RNNOISE-LICENSE.txt"),
    @('Studio noise removal: DeepFilterNet 3 and what it is built with', "$root\src\MintMic\Assets\Studio\LICENSES.txt"),
    @('What .NET itself contains', "$dotnet\ThirdPartyNotices.txt")
)
$text = "The licenses of everything inside MintMic.`n`n" + (Read-Text "$root\src\MintMic\Assets\Engine\LICENSES.txt").TrimEnd() + "`n"
foreach ($p in $parts) { $text += "`n$line`n$($p[0])`n$('-' * 78)`n" + (Read-Text $p[1]).Trim() + "`n" }
[IO.File]::WriteAllText((Join-Path $root 'LICENSES.txt'), $text, (New-Object Text.UTF8Encoding $false))
"{0:N0} KB" -f ((Get-Item (Join-Path $root 'LICENSES.txt')).Length / 1KB)
