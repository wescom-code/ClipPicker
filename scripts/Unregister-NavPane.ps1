param(
    [string]$Guid = "{8F4C7A2B-3D91-4E8A-9B5C-2E1F0D7A6C41}"
)

$ErrorActionPreference = "Stop"

$clsidRoot = "HKCU:\Software\Classes\CLSID\$Guid"
$nsRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\$Guid"

if (Test-Path $nsRoot) {
    Remove-Item -Path $nsRoot -Recurse -Force
}

if (Test-Path $clsidRoot) {
    Remove-Item -Path $clsidRoot -Recurse -Force
}

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class ShellRefresh {
    [DllImport("shell32.dll")]
    public static extern void SHChangeNotify(int wEventId, int uFlags, IntPtr dwItem1, IntPtr dwItem2);
}
"@
[ShellRefresh]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)

Write-Host "Unregistered ClipPicker navigation pane item ($Guid)." -ForegroundColor Yellow
