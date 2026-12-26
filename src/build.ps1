# Builds Pulse.exe with the C# compiler that ships with Windows. Nothing gets installed.
#   build.ps1            builds and puts the new Pulse.exe in place
#   build.ps1 -NoSwap    only builds to src\obj, for testing
#   build.ps1 -SwapOnly  puts the last build in place
param([switch]$NoSwap, [switch]$SwapOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$obj = Join-Path $PSScriptRoot 'obj'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"

if (-not $SwapOnly) {
    New-Item -ItemType Directory -Force $obj | Out-Null
    if (-not (Test-Path "$root\pulse.ico") -or -not (Test-Path "$root\folder.ico")) { & "$PSScriptRoot\icons.ps1" -Out $root }
    $refs = 'System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Xml.Linq.dll', 'System.Xaml.dll', 'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll' |
        ForEach-Object { "/reference:$fw\$_" }
    & "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /codepage:65001 `
        "/out:$obj\Pulse.exe" "/win32icon:$root\pulse.ico" "/win32manifest:$PSScriptRoot\app.manifest" `
        "/resource:$PSScriptRoot\Window.xaml,Window.xaml" $refs (Get-ChildItem "$PSScriptRoot\*.cs").FullName
    if ($LASTEXITCODE -ne 0) { throw "Build fehlgeschlagen ($LASTEXITCODE)" }
    "Gebaut: $obj\Pulse.exe"
}
if (-not $NoSwap) {
    # Windows allows renaming a running program, so an open Pulse simply keeps running until it is closed.
    Get-ChildItem "$root\Pulse.old*.exe" -Force | ForEach-Object { try { Remove-Item $_.FullName -Force -Confirm:$false } catch { } }
    if (Test-Path "$root\Pulse.exe") {
        $old = "$root\Pulse.old$(Get-Date -Format HHmmss).exe"
        Move-Item "$root\Pulse.exe" $old
        try { Remove-Item $old -Force -Confirm:$false } catch { (Get-Item $old).Attributes = 'Hidden, Archive' }
    }
    Copy-Item "$obj\Pulse.exe" "$root\Pulse.exe"
    "Fertig: $root\Pulse.exe"
}
