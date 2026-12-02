param(
    [string]$TargetFolder = "$env:LOCALAPPDATA\ClipPicker\Root",
    [string]$DisplayName = "ClipPicker",
    [string]$Guid = "{8F4C7A2B-3D91-4E8A-9B5C-2E1F0D7A6C41}",
    [string]$IconPath = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($IconPath)) {
    $deployedIco = "$env:LOCALAPPDATA\ClipPicker\clippicker.ico"
    $repoIco = Join-Path $PSScriptRoot "..\src\ClipPicker.BackgroundHost\Assets\clippicker.ico"
    if (Test-Path $deployedIco) {
        $IconPath = "$deployedIco,0"
    } elseif (Test-Path $repoIco) {
        $IconPath = "$(Resolve-Path $repoIco),0"
    } else {
        $IconPath = "$env:SystemRoot\System32\shell32.dll,260"
    }
}

if (-not (Test-Path $TargetFolder)) {
    New-Item -ItemType Directory -Path $TargetFolder -Force | Out-Null
}

$clsidRoot = "HKCU:\Software\Classes\CLSID\$Guid"
$nsRoot = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\$Guid"

New-Item -Path $clsidRoot -Force | Out-Null
Set-ItemProperty -Path $clsidRoot -Name "(Default)" -Value $DisplayName
Set-ItemProperty -Path $clsidRoot -Name "System.IsPinnedToNameSpaceTree" -Value 1 -Type DWord
Set-ItemProperty -Path $clsidRoot -Name "SortOrderIndex" -Value 0x42 -Type DWord

New-Item -Path "$clsidRoot\DefaultIcon" -Force | Out-Null
Set-ItemProperty -Path "$clsidRoot\DefaultIcon" -Name "(Default)" -Value $IconPath

New-Item -Path "$clsidRoot\InProcServer32" -Force | Out-Null
Set-ItemProperty -Path "$clsidRoot\InProcServer32" -Name "(Default)" -Value "$env:SystemRoot\system32\shell32.dll"
Set-ItemProperty -Path "$clsidRoot\InProcServer32" -Name "ThreadingModel" -Value "Both"

New-Item -Path "$clsidRoot\Instance" -Force | Out-Null
Set-ItemProperty -Path "$clsidRoot\Instance" -Name "CLSID" -Value "{0E5AAE11-A475-4c5b-AB00-C66DE400274E}"

New-Item -Path "$clsidRoot\Instance\InitPropertyBag" -Force | Out-Null
Set-ItemProperty -Path "$clsidRoot\Instance\InitPropertyBag" -Name "Attributes" -Value 0x11 -Type DWord
Set-ItemProperty -Path "$clsidRoot\Instance\InitPropertyBag" -Name "TargetFolderPath" -Value $TargetFolder -Type String

New-Item -Path "$clsidRoot\ShellFolder" -Force | Out-Null
Set-ItemProperty -Path "$clsidRoot\ShellFolder" -Name "FolderValueFlags" -Value 0x28 -Type DWord
Set-ItemProperty -Path "$clsidRoot\ShellFolder" -Name "Attributes" -Value ([int]0xF080004D) -Type DWord

New-Item -Path $nsRoot -Force | Out-Null
Set-ItemProperty -Path $nsRoot -Name "(Default)" -Value $DisplayName

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class ShellRefresh {
    [DllImport("shell32.dll")]
    public static extern void SHChangeNotify(int wEventId, int uFlags, IntPtr dwItem1, IntPtr dwItem2);
}
"@
[ShellRefresh]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)

Write-Host "Registered ClipPicker navigation pane item ($DisplayName) -> $TargetFolder (Icon: $IconPath)" -ForegroundColor Green
