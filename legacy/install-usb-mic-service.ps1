# One-click installer for USB Mic Auto Guard Windows Service (must run elevated)
$ErrorActionPreference = 'Continue'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$log = Join-Path $dir 'usb-mic-guard-install.log'
$src = Join-Path $dir 'UsbMicGuardSvc.cs'
$exe = Join-Path $dir 'UsbMicGuardSvc.exe'
$svc = 'UsbMicGuard'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

function W([string]$m) {
    $line = ('{0} {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m)
    $line | Out-File -FilePath $log -Append -Encoding ascii
    Write-Host $line
}

W '=== INSTALL START ==='
$id = [Security.Principal.WindowsIdentity]::GetCurrent()
$admin = ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
W ("USER={0} ADMIN={1}" -f $id.Name, $admin)
if (-not $admin) { W 'ABORT: administrator required'; exit 1 }

# 1. Stop legacy user-mode PowerShell guard
$old = @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -like '*-File*usb-mic-guard.ps1*' })
foreach ($p in $old) {
    try { Stop-Process -Id $p.ProcessId -Force -ErrorAction Stop; W ("STOPPED legacy guard PID={0}" -f $p.ProcessId) }
    catch { W ("STOP legacy guard failed PID={0} : {1}" -f $p.ProcessId, $_.Exception.Message) }
}

# 2. Compile the service EXE using the built-in .NET Framework compiler
if (-not (Test-Path $csc)) { W "ABORT: compiler not found: $csc"; exit 1 }
$argsCsc = @('/nologo', '/target:winexe', "/out:$exe", '/reference:System.ServiceProcess.dll', $src)
$out = & $csc @argsCsc 2>&1
$code = $LASTEXITCODE
foreach ($l in $out) { W ("CSC: " + $l) }
W ("CSC_EXIT={0}" -f $code)
if ($code -ne 0 -or -not (Test-Path $exe)) { W 'ABORT: compilation failed'; exit 1 }
W ("EXE_OK={0} bytes" -f (Get-Item $exe).Length)

# 3. Remove previous service instance if any
$existing = & sc.exe query $svc 2>&1
if ($LASTEXITCODE -eq 0) {
    & sc.exe stop $svc 2>&1 | Out-Null
    Start-Sleep -Seconds 2
    & sc.exe delete $svc 2>&1 | Out-Null
    Start-Sleep -Seconds 1
    W 'REMOVED previous service'
}

# 4. Create auto-start service
$bin = 'binPath= "{0}"' -f $exe
& sc.exe create $svc $bin 'start= auto' 'DisplayName= USB Mic Auto Guard' 2>&1 | ForEach-Object { W ("SC: " + $_) }
if ($LASTEXITCODE -ne 0) { W 'ABORT: service creation failed'; exit 1 }
& sc.exe failure $svc 'reset= 86400' 'actions= restart/5000' 2>&1 | ForEach-Object { W ("SC: " + $_) }

# 5. Start it
& sc.exe start $svc 2>&1 | ForEach-Object { W ("SC: " + $_) }
Start-Sleep -Seconds 3
& sc.exe query $svc 2>&1 | ForEach-Object { W ("QUERY: " + $_) }
$state = (& sc.exe query $svc 2>&1 | Out-String)
if ($state -match 'RUNNING') {
    W '=== INSTALL DONE: SERVICE RUNNING ==='
    $msg = 'USB Mic Auto Guard installed and running.' + [Environment]::NewLine + 'Starts automatically at boot, no window, auto-recovers the microphone on drop.'
} else {
    W '=== INSTALL DONE: SERVICE NOT RUNNING, CHECK LOG ==='
    $msg = 'Service was created but is not running. See usb-mic-guard-install.log'
}
try {
    Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
    [System.Windows.Forms.MessageBox]::Show($msg, 'USB Mic Guard', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
} catch { }
