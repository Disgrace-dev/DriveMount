# Run in a separate PowerShell 7 process. Only two new, private test services are stopped.
param([Parameter(Mandatory)][string]$Rclone)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$exe=(Resolve-Path -LiteralPath $Rclone).Path
$cli=Join-Path $root 'target/release/drive-mount.exe'
$env:LOCALAPPDATA=Join-Path $root ('.sandbox/'+[guid]::NewGuid().ToString('N'))
$env:DRIVE_MOUNT_RCLONE=$exe
$cfg=Join-Path $env:LOCALAPPDATA 'DriveMount/rclone.conf'
$store=Join-Path $env:LOCALAPPDATA 'origin'
New-Item -ItemType Directory -Path "$store/DriveMount",(Split-Path $cfg -Parent) | Out-Null
$password=[guid]::NewGuid().ToString('N')
$auth=@{Authorization='Basic '+[Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("test:$password"))}
foreach($item in Get-ChildItem Env:RCLONE_*){[Environment]::SetEnvironmentVariable($item.Name,$null)}
$env:DRIVE_MOUNT_BATCH="1"
$encoded= & $exe obscure $password
if($LASTEXITCODE){throw 'Cannot prepare temporary test account'}
function Start-TestWebDAV([string]$Target,[string]$Address,[string[]]$Flags){
    $start=[Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.RedirectStandardError=$true
    foreach($k in @($start.Environment.Keys)){if($k -like 'RCLONE_*'){$start.Environment.Remove($k) | Out-Null}}
    $start.Environment['RCLONE_USER']='test'
    $start.Environment['RCLONE_PASS']=$password
    foreach($value in (@('serve','webdav',$Target,'--addr',$Address,'--config',$cfg,'--log-level','NOTICE')+$Flags)){
        $start.ArgumentList.Add($value)
    }
    $p=[Diagnostics.Process]::Start($start)
    try{
        for($i=0;$i -lt 12;$i++){
            $line=$p.StandardError.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(15)).GetAwaiter().GetResult()
            if($null -eq $line){break}
            if($line -match 'http://127\.0\.0\.1:\d+/'){
                return @{Process=$p;Url=$Matches[0]}
            }
            Write-Host $line
        }
        throw 'Test server startup failed'
    }catch{if(!$p.HasExited){$p.Kill();$p.WaitForExit()};throw}
}
function Stop-TestWebDAV($Server){
    if($Server -and !$Server.Process.HasExited){$Server.Process.Kill();$Server.Process.WaitForExit()}
}
$origin=$null
$cache=$null
try{
    $origin=Start-TestWebDAV $store '127.0.0.1:0' @()
    $address=([uri]$origin.Url).Authority
    Set-Content -LiteralPath $cfg -Encoding utf8NoBOM -Value "[lab]`ntype = webdav`nurl = $($origin.Url)`nvendor = other`nuser = test`npass = $encoded"
    & $cli speed lab
    if($LASTEXITCODE -or (Get-ChildItem "$store/DriveMount" -Force)){throw 'Benchmark or cleanup failed'}
    $plan=& $cli plan lab G game
    $flags=$plan[-1] | ConvertFrom-Json
    $cache=Start-TestWebDAV 'lab:DriveMount' '127.0.0.1:0' $flags[2..($flags.Count-1)]
    $bytes=[Text.Encoding]::UTF8.GetBytes('Данные при обрыве связи')
    $uri=$cache.Url+'offline.txt'
    Invoke-WebRequest -Method Put -Uri $uri -Headers $auth -Body $bytes -NoProxy | Out-Null
    Stop-TestWebDAV $origin
    Start-Sleep -Seconds 9
    $path=Join-Path "$store/DriveMount" 'offline.txt'
    if(Test-Path $path){throw 'File reached storage before simulated failure'}
    $origin=Start-TestWebDAV $store $address @()
    for($i=0;$i -lt 65;$i++){if(Test-Path $path){break};Start-Sleep -Seconds 1}
    if(!(Test-Path $path)){throw 'No upload after reconnect'}
    if([Convert]::ToBase64String([IO.File]::ReadAllBytes($path)) -ne [Convert]::ToBase64String($bytes)){throw 'Bytes changed after reconnect'}
    Write-Output "PASS: upload recovered after 9 s outage. Exact byte match."
}finally{
    Stop-TestWebDAV $cache
    Stop-TestWebDAV $origin
}
