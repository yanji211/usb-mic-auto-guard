# Uninstall USB Mic Auto Guard Windows Service (must run elevated)
$ErrorActionPreference = 'Continue'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$log = Join-Path $dir 'usb-mic-guard-install.log'
$svc = 'UsbMicGuard'
function W([string]$m) {
    $line = ('{0} {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m)
    $line | Out-File -FilePath $log -Append -Encoding ascii
    Write-Host $line
}
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { W 'UNINSTALL ABORT: administrator required'; exit 1 }
$existing = & sc.exe query $svc 2>&1
if ($LASTEXITCODE -eq 0) {
    & sc.exe stop $svc 2>&1 | ForEach-Object { W ("SC: " + $_) }
    Start-Sleep -Seconds 2
    & sc.exe delete $svc 2>&1 | ForEach-Object { W ("SC: " + $_) }
    W 'UNINSTALL DONE'
} else {
    W 'SERVICE NOT FOUND'
}
