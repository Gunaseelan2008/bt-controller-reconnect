$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$refs = @(
    "/r:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.InteropServices.WindowsRuntime.dll",
    "/r:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.dll",
    "/r:C:\Windows\System32\WinMetadata\Windows.Devices.winmd",
    "/r:C:\Windows\System32\WinMetadata\Windows.Foundation.winmd",
    "/r:System.Management.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Drawing.dll"
)

$coreSrc = Join-Path $scriptDir "ControllerBluetoothCore.cs"
$cliSrc  = Join-Path $scriptDir "ReconnectControllerCli.cs"
$traySrc = Join-Path $scriptDir "ControllerAutoReconnectTray.cs"

$cliOut  = Join-Path $scriptDir "ReconnectController.exe"
$trayOut = Join-Path $scriptDir "ControllerAutoReconnectTray.exe"

Write-Host "Building ReconnectController.exe..."
& $csc /nologo /target:exe /optimize+ /platform:anycpu /out:$cliOut @refs $coreSrc $cliSrc
if ($LASTEXITCODE -ne 0) {
    throw "Failed to compile ReconnectController.exe (exit code $LASTEXITCODE)"
}

Write-Host "Building ControllerAutoReconnectTray.exe..."
& $csc /nologo /target:winexe /optimize+ /platform:anycpu /out:$trayOut @refs $coreSrc $traySrc
if ($LASTEXITCODE -ne 0) {
    throw "Failed to compile ControllerAutoReconnectTray.exe (exit code $LASTEXITCODE)"
}

Write-Host "Build succeeded!"
Get-Item $cliOut, $trayOut | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
