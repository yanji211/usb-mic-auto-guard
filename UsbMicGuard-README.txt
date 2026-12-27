USB Mic Auto Guard - Portable Installer
=======================================

WHAT IT DOES
- Installs a Windows background service named "UsbMicGuard" (auto-start, no window).
- Dynamically binds to the CURRENT DEFAULT USB microphone (Core Audio default capture
  endpoint + SetupAPI USB audio device enumeration). No hardcoded VID/PID, endpoint
  GUID, hub or port. Works after moving to another PC or moving the mic to another port.
- Every 2 seconds checks whether that USB microphone is still present and active.
- On silent USB drop (2 consecutive checks), runs a 3-stage automatic recovery:
  1) IOCTL_USB_HUB_CYCLE_PORT on the parent hub port (software unplug/replug);
  2) pnputil /restart-device on the parent USB root hub;
  3) pnputil /restart-device on the parent PCI xHCI host controller (found
     dynamically via CM_Get_Parent, never hardcoded).
  Stages 2/3 briefly reconnect other USB devices on that hub/controller (2-5s);
  no OS reboot. Win10 21H2+ / Win11 return ERROR_NOT_SUPPORTED (50) when the
  device already dropped off the bus, so stage 1 is skipped straight to stage 2.
  30s cooldown, 20s recovery wait per stage.
- Logs to %ProgramData%\UsbMicGuard\usb-mic-guard.log and Windows Application event
  log (source UsbMicGuard). Heartbeat every 30 minutes.

INSTALL - MSI (recommended, any Windows 10/11 x64)
1. Double-click UsbMicGuard-Setup.msi, click Yes on the UAC prompt, finish the wizard.
2. The service "USB Mic Auto Guard" is installed to %ProgramData%\UsbMicGuard,
   set to Automatic and started immediately.
3. A Chinese "USB Mic Auto Guard - 安装成功" dialog appears on completion, showing
   the bound microphone. Click OK to close it.
4. Uninstall via Settings > Apps > Installed apps > USB Mic Auto Guard, or:
   msiexec /x UsbMicGuard-Setup.msi

INSTALL - Portable self-compiling package (alternative)
1. Copy UsbMicGuard-Setup.vbs and UsbMicGuard-Setup.ps1 to the same folder.
2. Double-click UsbMicGuard-Setup.vbs, click Yes on the UAC prompt.
3. Wait for the "installed and running" message. A completion summary is shown.

UNINSTALL (portable installer only)
Double-click UsbMicGuard-Uninstall.vbs (next to UsbMicGuard-Setup.ps1), approve UAC.
Logs and config under %ProgramData%\UsbMicGuard are kept.

BUILD FROM SOURCE (Visual Studio / .NET SDK)
  dotnet build UsbMicGuardSvc.csproj -c Release
  wix build Product.wxs -o UsbMicGuard-Setup.msi -d "SourceDir=<this folder>"
  build-setup.ps1 regenerates the self-contained UsbMicGuard-Setup.ps1 from UsbMicGuardSvc.cs

CONFIGURATION (optional)
File: %ProgramData%\UsbMicGuard\UsbMicGuard.config
  FollowDefault=1                  # 1 = follow Windows default input (recommended)
                                   # 0 = ignore default input, rely on VidPid/only mic
  VidPid=USB\VID_0112&PID_0200     # leave blank for automatic; set to pin one mic
  IntervalSec=2                    # poll interval (1-60)
  WaitRecoverSec=20                # recovery wait after port cycle (5-120)
Restart the service after editing:
  sc.exe stop UsbMicGuard & sc.exe start UsbMicGuard

TROUBLESHOOTING
- setup.log and usb-mic-guard.log in %ProgramData%\UsbMicGuard
- "BOUND ..." line shows the auto-detected microphone, hub and port.
- "TARGET_CHANGED ..." means the default input or physical port changed and the
  guard re-bound automatically.
- "CYCLE ... err=50" means the device already vanished from the USB bus; escalation
  stages (ESCALATE1/ESCALATE2) run automatically.
- "AUTO_RECOVERED stage=..." shows which stage brought the microphone back.
- "NEED_UNPLUG" means all 3 automatic stages failed: try another USB cable / another
  rear USB 2.0 port, or replace the microphone itself.

NOTES
- Requires administrator rights at install time only (UAC).
- Uses only .NET Framework 4.x, SetupAPI, CfgMgr32 and Core Audio, all built into Windows.
- Source: %ProgramData%\UsbMicGuard\UsbMicGuardSvc.cs
