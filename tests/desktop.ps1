param([Parameter(Mandatory)][string]$Rclone,[switch]$Mount,[switch]$Pool)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$out=Join-Path $root '.sandbox\desktop-test'
& "$root\desktop\build.ps1" -Smoke
$letter=$env:DRIVE_TEST_LETTER
$local=$env:LOCALAPPDATA
$binary=$env:DRIVE_MOUNT_RCLONE
try {
    $env:DRIVE_MOUNT_RCLONE=(Resolve-Path -LiteralPath $Rclone).Path
    $env:LOCALAPPDATA=Join-Path $out ([guid]::NewGuid().ToString('N'))
    $cfg=Join-Path $env:LOCALAPPDATA 'DriveMount'
    New-Item $cfg -ItemType Directory -Force | Out-Null
    "[lab]","type = alias","remote = $cfg\Demo" | Set-Content "$cfg\rclone.conf" -Encoding ascii
    'lab','G:','game','ro' | Set-Content "$cfg\panel.txt" -Encoding ascii
    $env:DRIVE_TEST_LETTER=$null
    if($Mount){
        $env:DRIVE_TEST_LETTER=90..68 | ForEach-Object {[string][char]$_} | Where-Object { ![IO.DriveInfo]::GetDrives().Name.Contains($_+":\") } | Select-Object -First 1
        if(!$env:DRIVE_TEST_LETTER){throw 'No free drive letter'}
        New-Item "$cfg\Demo" -ItemType Directory | Out-Null
        if($Pool){
            New-Item "$cfg\Extra" -ItemType Directory|Out-Null
            "[first]","type = alias","remote = $cfg\Demo","[second]","type = alias","remote = $cfg\Extra" | Set-Content "$cfg\rclone.conf" -Encoding utf8NoBOM
            & "$out\drive-mount.exe" pool lab first second --confirm
            if($LASTEXITCODE){throw 'Pool creation failed'}
            [IO.File]::WriteAllText("$cfg\Extra\DriveMountPools\lab\hello.txt","ok")
        }else{[IO.File]::WriteAllText("$cfg\Demo\hello.txt","ok")}
    }
    $proc=Start-Process -FilePath "$out\DriveMount.exe" -WorkingDirectory $out -WindowStyle Hidden -PassThru
    if(!$proc.WaitForExit(26000)){throw "Timeout"}
    $panel=Get-Content "$out\panel-test.log"
    $tray=Get-Content "$out\tray-test.log"
    $panel
    $tray
    if($Mount -and $tray -notmatch "mountRead=True"){throw "Mount test failed"}
    if($proc.ExitCode -or $panel -notmatch 'label=True drivesParsed=True group=True startup=True restored=True duplicate=True rclone=True drives=[1-9]\d* source=lab ' -or $tray -notmatch 'passes=2 panelClosed=True'){throw "Desktop check failed"}
} finally {
    $env:DRIVE_TEST_LETTER=$letter
    $env:LOCALAPPDATA=$local
    $env:DRIVE_MOUNT_RCLONE=$binary
}
