# Run in a separate PowerShell 7 process. Only local test stores.
param([Parameter(Mandatory)][string]$Rclone)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$cli=Join-Path $root 'target/release/drive-mount.exe'
$env:LOCALAPPDATA=Join-Path $root ('.sandbox/'+[guid]::NewGuid().ToString('N'))
$r=$env:DRIVE_MOUNT_RCLONE=(Resolve-Path -LiteralPath $Rclone).Path
$base=$env:LOCALAPPDATA
$cfg=Join-Path $base 'DriveMount/rclone.conf'
New-Item "$base/left","$base/right","$base/DriveMount" -ItemType Directory|Out-Null
"[alpha]","type = alias","remote = $base/left","[beta]","type = alias","remote = $base/right"|Set-Content $cfg -Encoding utf8NoBOM
$env:DRIVE_MOUNT_BATCH=1
& $cli pool pair alpha beta --confirm
if($LASTEXITCODE){throw 'pool creation'}
& $cli catalog
$left="$base/left/DriveMountPools/pair"
$right="$base/right/DriveMountPools/pair"
'outside' | Set-Content "$base/left/outside.txt"
'left' | Set-Content "$left/a.txt"
'right' | Set-Content "$right/b.txt"
$seen=& $r lsf pair: --config $cfg
if($LASTEXITCODE -or $seen -notcontains 'a.txt' -or $seen -notcontains 'b.txt' -or $seen -contains 'outside.txt'){throw 'scope mismatch'}
$stats=& $cli space pair
if($LASTEXITCODE -or !($stats -match '"free"')){throw 'quota failed'}
'new item'|Set-Content "$base/sample.txt"
& $r copyto "$base/sample.txt" pair:nested/new.txt --config $cfg --retries 1
if($LASTEXITCODE){throw 'write failed'}
if((Test-Path "$left/nested/new.txt") -eq (Test-Path "$right/nested/new.txt")){throw 'expected one copy'}
& $cli forget alpha --confirm 2>$null|Out-Null
if(!$LASTEXITCODE){throw 'Dependency check failed'}
& $cli forget pair --confirm
if($LASTEXITCODE -or !(Test-Path "$left/a.txt") -or !(Test-Path "$right/b.txt")){throw 'Unexpected change to source'}
'PASS: both stores visible, outside files excluded, quota reported, single write, member protected, group detached'
