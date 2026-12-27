Option Explicit
Dim sh, cmd
Set sh = CreateObject("Shell.Application")
cmd = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File ""C:\Users\yanji211\WorkBuddy\2026-12-27-11-37-45\usb-mic-guard.ps1"""
sh.ShellExecute "powershell.exe", cmd, "", "runas", 0
