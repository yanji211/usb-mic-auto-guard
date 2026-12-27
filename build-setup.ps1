# Builds self-contained UsbMicGuard-Setup.ps1 with embedded C# service source (Base64).
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csPath = Join-Path $dir 'UsbMicGuardSvc.cs'
$outPath = Join-Path $dir 'UsbMicGuard-Setup.ps1'
$b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($csPath))

$template = @'
# ====================================================================
# USB Mic Auto Guard - Portable Self-Contained Installer
# Works on Windows 10/11 x64 without extra runtimes (.NET Framework 4.x built-in).
# Dynamically binds to the current default USB microphone; no hardcoded VID/PID/hub/port.
# Double-click UsbMicGuard-Setup.vbs (UAC approve), or run:
#   powershell.exe -ExecutionPolicy Bypass -File UsbMicGuard-Setup.ps1
# Uninstall: run with -Uninstall (or double-click UsbMicGuard-Uninstall.vbs)
# ====================================================================
param(
    [string]$InstallDir = (Join-Path $env:ProgramData 'UsbMicGuard'),
    [switch]$Uninstall
)
$ErrorActionPreference = 'Continue'
$svc = 'UsbMicGuard'
$installLog = Join-Path $InstallDir 'setup.log'
$csB64 = '__CS_B64__'

function W([string]$m) {
    $line = ('{0} {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m)
    try {
        if (-not (Test-Path $InstallDir)) { New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null }
        $line | Out-File -FilePath $installLog -Append -Encoding ascii
    } catch {}
    Write-Host $line
}
function Notify([string]$m) {
    try {
        Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
        [System.Windows.Forms.MessageBox]::Show($m, 'USB Mic Auto Guard', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
    } catch {}
}

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { W 'ABORT: administrator privileges required'; Notify 'Administrator privileges required. Please approve UAC or right-click Run as administrator.'; exit 1 }
W ("INSTALLER START dir={0} uninstall={1}" -f $InstallDir, [bool]$Uninstall)

$existing = & sc.exe query $svc 2>&1
if ($LASTEXITCODE -eq 0) {
    & sc.exe stop $svc 2>&1 | Out-Null
    Start-Sleep -Seconds 2
    & sc.exe delete $svc 2>&1 | Out-Null
    Start-Sleep -Seconds 1
    W 'REMOVED previous service'
}

if ($Uninstall) {
    W 'UNINSTALL DONE (program directory kept for logs)'
    Notify 'USB Mic Auto Guard service removed.'
    exit 0
}

# Stop legacy user-mode guards if present
$old = @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -like '*usb-mic-guard.ps1*' -and $_.CommandLine -like '*-File*' })
foreach ($p in $old) {
    try { Stop-Process -Id $p.ProcessId -Force -ErrorAction Stop; W ("STOPPED legacy guard PID={0}" -f $p.ProcessId) } catch {}
}

try {
    if (-not (Test-Path $InstallDir)) { New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null }
    $cs = Join-Path $InstallDir 'UsbMicGuardSvc.cs'
    $exe = Join-Path $InstallDir 'UsbMicGuardSvc.exe'
    $cfg = Join-Path $InstallDir 'UsbMicGuard.config'
    [IO.File]::WriteAllBytes($cs, [Convert]::FromBase64String($csB64))
    if (-not (Test-Path $cfg)) {
        $cfgText = "# USB Mic Auto Guard configuration`r`n# FollowDefault=1 binds automatically to the Windows default input device.`r`n# VidPid=USB\VID_xxxx&PID_xxxx pins one specific microphone (leave blank for auto).`r`nFollowDefault=1`r`nVidPid=`r`nIntervalSec=2`r`nWaitRecoverSec=20`r`n"
        [IO.File]::WriteAllText($cfg, $cfgText, [Text.Encoding]::ASCII)
    }
    $csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (-not (Test-Path $csc)) { throw ('Compiler not found: ' + $csc) }
    $out = & $csc /nologo /target:winexe "/out:$exe" /reference:System.ServiceProcess.dll /reference:System.Windows.Forms.dll $cs 2>&1
    foreach ($l in $out) { W ("CSC: " + $l) }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $exe)) { throw 'Compilation failed; see CSC lines above' }
    W ("EXE_OK bytes={0}" -f (Get-Item $exe).Length)

    $bin = 'binPath= "{0}"' -f $exe
    & sc.exe create $svc $bin 'start= auto' 'DisplayName= USB Mic Auto Guard' 2>&1 | ForEach-Object { W ("SC: " + $_) }
    if ($LASTEXITCODE -ne 0) { throw 'Service creation failed' }
    & sc.exe failure $svc 'reset= 86400' 'actions= restart/5000' 2>&1 | ForEach-Object { W ("SC: " + $_) }
    & sc.exe start $svc 2>&1 | ForEach-Object { W ("SC: " + $_) }
    Start-Sleep -Seconds 4
    $q = (& sc.exe query $svc 2>&1 | Out-String)
    W ("QUERY: " + ($q -replace '\s+', ' ').Trim())

    $logFile = Join-Path $InstallDir 'usb-mic-guard.log'
    $tail = ''
    if (Test-Path $logFile) { $tail = ((Get-Content $logFile -Tail 6 -ErrorAction SilentlyContinue) -join "`r`n") }
    if ($q -match 'RUNNING') {
        W 'INSTALL DONE: SERVICE RUNNING'
        Notify ("USB Mic Auto Guard installed and running." + [Environment]::NewLine + "Default USB microphone is bound automatically." + [Environment]::NewLine + [Environment]::NewLine + $tail)
    } else {
        W 'INSTALL WARNING: SERVICE NOT RUNNING'
        Notify ("Installed but service is not running. See " + $installLog)
    }
} catch {
    W ("INSTALL FAILED: " + $_.Exception.Message)
    Notify ("Installation failed: " + $_.Exception.Message + [Environment]::NewLine + "See " + $installLog)
    exit 1
}
'@

$out = $template.Replace('__CS_B64__', $b64)
[IO.File]::WriteAllText($outPath, $out, (New-Object System.Text.UTF8Encoding($false)))
"BUILD_OK $outPath bytes=$((Get-Item $outPath).Length) csB64Len=$($b64.Length)"
