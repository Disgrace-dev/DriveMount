param([switch]$Smoke,[switch]$Stage)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$out=if($Smoke){Join-Path $root '.sandbox\desktop-test'}elseif($Stage){Join-Path $root '.sandbox/release'}else{Join-Path $root 'dist'}
New-Item $out -ItemType Directory -Force | Out-Null
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler=Join-Path $fx 'csc.exe'
$wpf=Join-Path $fx 'WPF'
$common=@('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll')
& "$PSScriptRoot\icon.ps1" "$out\DriveMount.ico"
$common+="/win32icon:$out\DriveMount.ico"
if($Smoke){$common+="/define:CHECK_TRAY"}
& $compiler @common "/out:$out\DrivePanel.exe" /r:System.Runtime.Serialization.dll "/resource:$PSScriptRoot\Panel.xaml,Panel.xaml" "/r:$wpf\WindowsBase.dll" "/r:$wpf\PresentationCore.dll" "/r:$wpf\PresentationFramework.dll" "/r:$fx\System.Xaml.dll" "$PSScriptRoot\Panel.cs" "$PSScriptRoot\Appearance.cs"
if ($LASTEXITCODE) {throw 'Panel build failed'}
& $compiler @common "/out:$out\DriveMount.exe" "$PSScriptRoot\Tray.cs" "$PSScriptRoot\Appearance.cs"
if ($LASTEXITCODE) {throw 'Tray build failed'}
Copy-Item "$root\target\release\drive-mount.exe","$root\README.md","$root\NOTICE.md","$root\LICENSE" -Destination $out
