# Run in a separate PowerShell 7 process. No network or personal account is used.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$env:LOCALAPPDATA=Join-Path $root ('.sandbox/'+[guid]::NewGuid().ToString('N'))
New-Item $env:LOCALAPPDATA -ItemType Directory | Out-Null
$env:DRIVE_MOUNT_RCLONE=Join-Path $env:LOCALAPPDATA 'test-provider.exe'
$env:DRIVE_MOUNT_LOGIN_PIPE='1'
$env:DRIVE_MOUNT_BATCH='1'
$fixture=Join-Path $env:LOCALAPPDATA 'Fixture.cs'
@"
using System;
public class Fixture {
    public static void Main(string[] args) {
        if(Array.IndexOf(args,"listremotes")>=0)return;
        if(Array.IndexOf(args,"next")>=0)return;
        Console.Error.WriteLine("NOTICE: Waiting for code");
        Console.Error.WriteLine("NOTICE: Got code");
        System.Threading.Thread.Sleep(90000);
    }
}
"@|Set-Content $fixture
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$env:DRIVE_MOUNT_RCLONE" $fixture
if($LASTEXITCODE){throw 'Fixture failed'}
$cli=Join-Path $root 'target/release/drive-mount.exe'
$psi=[Diagnostics.ProcessStartInfo]::new($cli,"add pending onedrive")
$psi.UseShellExecute=$false
$psi.CreateNoWindow=$true
$psi.RedirectStandardInput=$true
$psi.RedirectStandardOutput=$true
$psi.RedirectStandardError=$true
$p=[Diagnostics.Process]::Start($psi)
try{
    do{
        $line=$p.StandardOutput.ReadLineAsync()
        if(!$line.Wait(5000) -or $null -eq $line.Result){throw 'Missing login stage'}
    }while($line.Result -ne 'AUTH_RECEIVED')
    $p.StandardInput.Close()
    if(!$p.WaitForExit(4000) -or !$p.ExitCode){throw 'Cancel failed'}
    if($p.StandardError.ReadToEnd() -notmatch 'отменён'){throw 'Missing cancellation message'}
    & $cli add next dropbox | Out-Null
    if($LASTEXITCODE){throw 'Session remained locked'}
    'PASS: closing the login pipe after callback released the lock and next add succeeded'
}finally{if(!$p.HasExited){$p.Kill($true)}}
