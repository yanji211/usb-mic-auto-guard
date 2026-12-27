$n = 0
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -like '*usb-mic-guard.ps1*' -and $_.ProcessId -ne $PID } |
    ForEach-Object {
        try { Stop-Process -Id $_.ProcessId -Force -ErrorAction Stop; $n++ } catch {}
    }
Write-Host ("STOPPED=" + $n)
