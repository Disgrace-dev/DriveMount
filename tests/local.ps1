# PowerShell 7. Uses only synthetic data inside .sandbox and an ephemeral loopback listener.
param([Parameter(Mandatory)][string]$Rclone)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$bin = Join-Path $root 'target/release/drive-mount.exe'
$Rclone = (Resolve-Path -LiteralPath $Rclone).Path
$folder = Join-Path $root ('.sandbox/' + [guid]::NewGuid().ToString('N'))
$cfg = Join-Path $folder 'DriveMount/rclone.conf'
$local = Join-Path $folder 'Cloud'
$before = $env:LOCALAPPDATA
$oldRclone = $env:DRIVE_MOUNT_RCLONE
$server = $null
try {
    $env:LOCALAPPDATA = $folder
    $env:DRIVE_MOUNT_RCLONE = $Rclone
    New-Item -ItemType Directory -Path $local, (Split-Path $cfg -Parent) | Out-Null
    Set-Content -LiteralPath $cfg -Value "[lab]`ntype = alias`nremote = $local" -Encoding utf8NoBOM
    & $bin init lab
    if ($LASTEXITCODE -or !(Test-Path "$local/DriveMount")) { throw 'init failed' }
    & $bin check lab
    if ($LASTEXITCODE) { throw 'check failed' }
    $plan = & $bin plan lab G game
    if ($LASTEXITCODE) { throw 'plan failed' }
    $flags = $plan[-1] | ConvertFrom-Json
    if ($flags[0] -ne '--volname') { throw 'unexpected plan' }
    $start = [Diagnostics.ProcessStartInfo]::new($Rclone)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardError = $true
    foreach ($k in @($start.Environment.Keys)) { if ($k -like 'RCLONE_*') { $start.Environment.Remove($k) | Out-Null } }
    $password = [guid]::NewGuid().ToString('N')
    $start.Environment['RCLONE_USER'] = 'test'
    $start.Environment['RCLONE_PASS'] = $password
    foreach ($arg in (@('serve','webdav','lab:DriveMount','--config',$cfg,'--addr','127.0.0.1:0')+$flags[2..($flags.Count-1)])) {
        $start.ArgumentList.Add($arg)
    }
    $server = [Diagnostics.Process]::Start($start)
    $url=$null
    for ($i=0; $i -lt 12; $i++) {
        $line=$server.StandardError.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        if ($null -eq $line) {break}
        if ($line -match 'http://127\.0\.0\.1:\d+/') { $url=$Matches[0]; break }
        Write-Output $line
    }
    if (!$url) { throw 'VFS startup failed' }
    $headers=@{Authorization='Basic '+[Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("test:$password"))}
    $name='пример 01.txt'
    $uri=$url+[uri]::EscapeDataString($name)
    $bytes=[Text.Encoding]::UTF8.GetBytes('Проверка кэша 0123456789')
    Invoke-WebRequest -Method Put -Uri $uri -Headers $headers -Body $bytes -NoProxy | Out-Null
    $data=(Invoke-WebRequest -Uri $uri -Headers $headers -NoProxy).RawContentStream.ToArray()
    if ([Convert]::ToBase64String($data) -ne [Convert]::ToBase64String($bytes)) { throw 'Read mismatch' }
    $server.Refresh()
    $cpu=$server.TotalProcessorTime.TotalMilliseconds
    Start-Sleep -Seconds 8
    $server.Refresh()
    $path=Join-Path "$local/DriveMount" $name
    if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($path)) -ne [Convert]::ToBase64String($bytes)) {throw 'Writeback mismatch'}
    Write-Output ("PASS local VFS: read + writeback, rclone {0:N1} MiB working set, {1:N1} CPU ms in 8 s" -f ($server.WorkingSet64/1MB),($server.TotalProcessorTime.TotalMilliseconds-$cpu))
} finally {
    if ($server -and !$server.HasExited) { $server.Kill(); $server.WaitForExit() }
    $env:LOCALAPPDATA = $before
    $env:DRIVE_MOUNT_RCLONE = $oldRclone
}
