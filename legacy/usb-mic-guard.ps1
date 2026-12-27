# USB Microphone Auto-Guard
# Monitors VID_0112&PID_0200 (USB Audio 1.0) and power-cycles its USB hub port on silent drop.
# Admin mode  : automatic port power cycle (IOCTL_USB_HUB_CYCLE_PORT) = software replug.
# User mode   : detects drop, logs, shows desktop notification to replug manually (no reboot needed).
param(
    [int]$IntervalSec = 2,
    [int]$WaitRecoverSec = 20
)

$ErrorActionPreference = 'Stop'
$baseDir = 'C:\Users\yanji211\WorkBuddy\2026-12-27-11-37-45'
$logPath = Join-Path $baseDir 'usb-mic-guard.log'
$cachePath = Join-Path $baseDir 'usb-mic-guard.port'
$devKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{bf99e59a-e052-4237-b479-3809d41f0c39}'
$enumId = 'USB\VID_0112&PID_0200\20170726905926'
$hubGuid = '{f18a0e88-c30c-11d0-8815-00a0c906bed8}'
$defaultParent = 'USB\ROOT_HUB30\4&c7355c0&0&0'
$defaultPort = 2

function Write-Log([string]$msg) {
    $line = ('{0} {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $msg)
    $line | Out-File -FilePath $logPath -Append -Encoding ascii
}

function Test-MicOnline {
    try {
        $state = (Get-ItemProperty -LiteralPath $devKey -ErrorAction SilentlyContinue).DeviceState
        $pnp = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue |
            Where-Object { $_.InstanceId -match 'VID_0112&PID_0200' -and $_.Status -eq 'OK' }).Count
        return ($state -eq 1 -and $pnp -ge 1)
    } catch {
        return $false
    }
}

function Get-LivePortInfo {
    try {
        $parent = (Get-PnpDeviceProperty -InstanceId $enumId -KeyName 'DEVPKEY_Device_Parent' -ErrorAction Stop).Data
        $addr = (Get-PnpDeviceProperty -InstanceId $enumId -KeyName 'DEVPKEY_Device_Address' -ErrorAction Stop).Data
        if ($parent -and $addr) {
            return @($parent, [int]$addr)
        }
    } catch {
    }
    return $null
}

function Show-Notice([string]$text) {
    try {
        Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
        Add-Type -AssemblyName System.Drawing -ErrorAction Stop
        $icon = New-Object System.Windows.Forms.NotifyIcon
        $icon.Icon = [System.Drawing.SystemIcons]::Warning
        $icon.Visible = $true
        $icon.ShowBalloonTip(10000, 'USB Mic Guard', $text, [System.Windows.Forms.ToolTipIcon]::Warning)
        Start-Sleep -Milliseconds 1500
        $icon.Dispose()
    } catch {
    }
}

Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -like '*usb-mic-guard.ps1*' -and $_.ProcessId -ne $PID } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

$canCycle = $false
try {
if (-not ('UsbPortCycle' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class UsbPortCycle {
    [StructLayout(LayoutKind.Sequential)]
    public struct USB_CYCLE_PORT_PARAMS {
        public uint ConnectionIndex;
        public uint StatusReturned;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess,
        uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode,
        ref USB_CYCLE_PORT_PARAMS lpInBuffer, uint nInBufferSize,
        IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr hObject);
    public static string Cycle(string hubInstanceId, uint port, out uint statusReturned, out int err) {
        statusReturned = 0; err = 0;
        string path = @"\\.\" + hubInstanceId.Replace('\\', '#') + "#" +
            "{f18a0e88-c30c-11d0-8815-00a0c906bed8}";
        IntPtr h = CreateFileW(path, 0x40000000, 0x00000001 | 0x00000002,
            IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h == IntPtr.Zero || h == new IntPtr(-1)) {
            err = Marshal.GetLastWin32Error();
            return "CreateFile failed err=" + err + " path=" + path;
        }
        try {
            USB_CYCLE_PORT_PARAMS p = new USB_CYCLE_PORT_PARAMS();
            p.ConnectionIndex = port;
            uint bytes = 0;
            bool ok = DeviceIoControl(h, 0x220044, ref p,
                (uint)Marshal.SizeOf(typeof(USB_CYCLE_PORT_PARAMS)),
                IntPtr.Zero, 0, out bytes, IntPtr.Zero);
            statusReturned = p.StatusReturned;
            if (!ok) {
                err = Marshal.GetLastWin32Error();
                return "DeviceIoControl failed err=" + err + " usbdStatus=" + p.StatusReturned;
            }
            return "OK usbdStatus=" + p.StatusReturned;
        } finally {
            CloseHandle(h);
        }
    }
}
'@
}
$canCycle = $true
} catch {
    Write-Log ("CYCLE_UNAVAILABLE " + $_.Exception.Message)
}

$parent = $defaultParent
$port = $defaultPort
$live = Get-LivePortInfo
if ($live) {
    $parent = $live[0]
    $port = $live[1]
    ("{0}|{1}" -f $parent, $port) | Out-File -FilePath $cachePath -Encoding ascii
} elseif (Test-Path $cachePath) {
    $cached = (Get-Content $cachePath -TotalCount 1 -ErrorAction SilentlyContinue).Trim()
    if ($cached -match '^(.+)\|(\d+)$') {
        $parent = $Matches[1]
        $port = [int]$Matches[2]
    }
}

Write-Log ("START admin={0} canCycle={1} hub={2} port={3} interval={4}s" -f $isAdmin, $canCycle, $parent, $port, $IntervalSec)

$miss = 0
$lastAction = [DateTime]::MinValue
$cycleCount = 0

while ($true) {
    try {
        if (Test-MicOnline) {
            if ($miss -ge 2) {
                Write-Log ("RECOVERED externally after {0} checks" -f $miss)
                Show-Notice 'USB microphone is back online.'
            }
            $miss = 0
            $liveNow = Get-LivePortInfo
            if ($liveNow -and ($liveNow[0] -ne $parent -or $liveNow[1] -ne $port)) {
                $parent = $liveNow[0]
                $port = $liveNow[1]
                ("{0}|{1}" -f $parent, $port) | Out-File -FilePath $cachePath -Encoding ascii
                Write-Log ("PORT_UPDATED hub={0} port={1}" -f $parent, $port)
            }
            Start-Sleep -Seconds $IntervalSec
            continue
        }

        $miss++
        if ($miss -lt 2) {
            Start-Sleep -Seconds $IntervalSec
            continue
        }

        Write-Log ("DROP detected hub={0} port={1}" -f $parent, $port)
        $recovered = $false

        if ($isAdmin -and $canCycle -and ((Get-Date) - $lastAction).TotalSeconds -gt 30) {
            $lastAction = Get-Date
            $status = 0
            $err = 0
            $res = [UsbPortCycle]::Cycle($parent, [uint32]$port, [ref]$status, [ref]$err)
            $cycleCount++
            Write-Log ("CYCLE #{0} result={1}" -f $cycleCount, $res)
            $deadline = (Get-Date).AddSeconds($WaitRecoverSec)
            while ((Get-Date) -lt $deadline) {
                if (Test-MicOnline) {
                    $recovered = $true
                    Write-Log ("AUTO_RECOVERED after port power cycle (usbdStatus={0})" -f $status)
                    Show-Notice 'USB microphone automatically recovered.'
                    break
                }
                Start-Sleep -Seconds 1
            }
        }

        if (-not $recovered) {
            if ($isAdmin -and $canCycle) {
                Write-Log 'NEED_UNPLUG port cycle did not restore device'
                Show-Notice 'USB microphone dropped. Port cycle did not help - please unplug and replug once (no reboot needed).'
            } else {
                Write-Log 'NEED_UNPLUG (run guard as Administrator for automatic port power cycle)'
                Show-Notice 'USB microphone dropped. Please unplug and replug once (no reboot needed). Run guard as Admin for auto-recovery.'
            }
        }

        $miss = 0
        Start-Sleep -Seconds 5
    } catch {
        Write-Log ("ERROR " + $_.Exception.Message)
        Start-Sleep -Seconds 5
    }
}
