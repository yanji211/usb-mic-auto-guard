' USB Mic Auto Guard - Portable Setup Launcher
' Double-click and approve UAC once. Works on any Windows 10/11 x64 machine.
Option Explicit
Dim fso, sh, dir, ps1, ret
Set fso = CreateObject("Scripting.FileSystemObject")
Set sh = CreateObject("WScript.Shell")
dir = fso.GetParentFolderName(WScript.ScriptFullName)
ps1 = dir & "\UsbMicGuard-Setup.ps1"

If WScript.Arguments.Count < 1 Or WScript.Arguments(0) <> "elevated" Then
    ret = sh.ShellExecute("wscript.exe", """" & WScript.ScriptFullName & """ elevated", "", "runas", 0)
    If ret <= 32 Then
        MsgBox "Administrator approval is required to install the background service." & vbCrLf & "Please click Yes on the UAC prompt.", 48, "USB Mic Auto Guard"
    End If
    WScript.Quit 0
End If

sh.ShellExecute "powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File """ & ps1 & """", "", "", 0
WScript.Quit 0
