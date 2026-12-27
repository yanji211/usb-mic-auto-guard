' USB Mic Auto Guard - One-click elevated installer
' Double-click this file and approve the UAC prompt once.
Option Explicit
Dim fso, sh, dir, ps1
Set fso = CreateObject("Scripting.FileSystemObject")
Set sh = CreateObject("WScript.Shell")
dir = fso.GetParentFolderName(WScript.ScriptFullName)
ps1 = dir & "\install-usb-mic-service.ps1"

If WScript.Arguments.Count < 1 Or WScript.Arguments(0) <> "elevated" Then
    Dim ret
    ret = sh.ShellExecute("wscript.exe", """" & WScript.ScriptFullName & """ elevated", "", "runas", 0)
    If ret <= 32 Then
        MsgBox "Administrator approval is required to install the background service." & vbCrLf & "Please click Yes on the UAC prompt.", 48, "USB Mic Guard"
    End If
    WScript.Quit 0
End If

sh.ShellExecute "powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File """ & ps1 & """", "", "", 0
WScript.Quit 0
