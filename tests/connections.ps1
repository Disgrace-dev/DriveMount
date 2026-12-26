# Run in a separate PowerShell 7 process. Only synthetic local aliases are used.
param([Parameter(Mandatory)][string]$Rclone)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$cli=Join-Path $root 'target/release/drive-mount.exe'
$env:LOCALAPPDATA=Join-Path $root ('.sandbox/'+[guid]::NewGuid().ToString('N'))
$env:DRIVE_MOUNT_RCLONE=(Resolve-Path -LiteralPath $Rclone).Path
$cfg=Join-Path $env:LOCALAPPDATA 'DriveMount'
$store=Join-Path $env:LOCALAPPDATA 'store'
New-Item $store,"$cfg/Cache/whole-lab/rw","$cfg/Cache/remote-lab/ro" -ItemType Directory | Out-Null
"[lab]","type = alias","remote = $store","[keep]","type = alias","remote = $store" | Set-Content "$cfg/rclone.conf" -Encoding utf8NoBOM
'lab','G:','auto','ro','root'|Set-Content "$cfg/panel.txt" -Encoding utf8NoBOM

'pending'|Set-Content "$cfg/Cache/whole-lab/rw/pending.txt"
'original'|Set-Content "$store/file.txt"
$quota=& $cli space lab
if($LASTEXITCODE -or !($quota -match '"free"')){throw 'Missing quota'}
'local'|Set-Content "$cfg/google-lab.conf"
& $cli forget lab 2>$null | Out-Null
if(!$LASTEXITCODE){throw 'Missing confirmation accepted'}
$lock=[IO.File]::Open("$cfg/session.lock",'OpenOrCreate','ReadWrite','None')
try{
    & $cli forget lab --confirm 2>$null | Out-Null
    if(!$LASTEXITCODE){throw 'Session lock ignored'}
}finally{$lock.Dispose()}
& $cli forget lab --confirm
if($LASTEXITCODE){throw 'Forget failed'}
$list=& $cli list
if($list -contains 'lab:' -or $list -notcontains 'keep:'){throw 'Remote mismatch'}
if((Get-Content "$store/file.txt") -ne 'original'){throw 'Store changed'}
if((Test-Path "$cfg/panel.txt") -or (Test-Path "$cfg/google-lab.conf")){throw 'Stale preferences'}
if((Get-Content "$cfg/Detached/*/whole-lab/rw/pending.txt") -ne 'pending'){throw 'Cache not preserved'}
'PASS: quota, confirmation, lock, detached cache, other account and source intact'
