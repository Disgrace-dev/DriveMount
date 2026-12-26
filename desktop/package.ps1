# Run after building the release binaries with cargo and desktop/build.ps1.
param([switch]$Stage)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$out=if($Stage){Join-Path $root '.sandbox/release'}else{Join-Path $root 'dist'}
$files='DriveMount.exe','DrivePanel.exe','drive-mount.exe','README.md','NOTICE.md','LICENSE' |
    ForEach-Object {Join-Path $out $_}
$zip=Join-Path $out 'drive-mount-windows-x64.zip'
Compress-Archive -LiteralPath $files -DestinationPath $zip -Force
$hash=(Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  drive-mount-windows-x64.zip" | Set-Content "$zip.sha256" -Encoding ascii
Get-Item $zip,"$zip.sha256" | Select-Object Name,Length
