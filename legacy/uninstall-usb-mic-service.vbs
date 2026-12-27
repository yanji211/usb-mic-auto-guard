' USB Mic Auto Guard - One-click elevated uninstaller
Option Explicit
Dim fso, sh, dir, ps1
Set fso = CreateObject("Scripting.FileSystemObject")
Set sh = CreateObject("WScript.Shell")
dir = fso.GetParentFolderName(WScript.ScriptFullName)
ps1 = dir & "\uninstall-usb-mic-service.ps1"

If WScript.Arguments.Count < 1 Or WScript.Arguments(0) <> "elevated" Then
    sh.ShellExecute "wscript.exe", """" & WScript.ScriptFullName & """ elevated", "", "runas", 0
    WScript.Quit 0
End If

sh.ShellExecute "powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File """ & ps1 & """", "", "", 0
WScript.Quit 0
