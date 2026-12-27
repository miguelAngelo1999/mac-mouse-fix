$ErrorActionPreference = "Stop"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $dir

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    Write-Error "csc.exe not found at $csc"
    exit 1
}

# WebView2 SDK assemblies live under lib\ next to this script. The settings window
# (MmfSettingsUi.cs) hosts Microsoft Edge WebView2, so Core + WinForms wrappers must
# be referenced at compile time and shipped next to the exe at runtime.
$webView2Core = Join-Path $dir "lib\Microsoft.Web.WebView2.Core.dll"
$webView2WinForms = Join-Path $dir "lib\Microsoft.Web.WebView2.WinForms.dll"
# The exe is built /platform:x64, so it runs as an x64 (emulated on ARM64) process
# and must load the x64 native loader. The ARM64 loader triggers 0x8007000B
# (ERROR_BAD_EXE_FORMAT) when a WebView2 environment is created.
$webView2Loader = Join-Path $dir "lib\WebView2Loader_x64.dll"

# /platform:x64 pins the process to 64-bit so the MSLLHOOKSTRUCT / MOUSEINPUT
# struct offsets (8-byte IntPtr dwExtraInfo) match what WH_MOUSE_LL delivers.
# A 32-bit (AnyCPU->x86) process would read mouseData at the wrong offset.
# Embed the Win32 application manifest so Per-Monitor-v2 DPI awareness is declared
# at process creation (the OS reads it before any managed code runs). A runtime
# SetProcessDpiAwarenessContext call returned UNAWARE on the Parallels VM, which
# DPI-virtualized the host window while the hosted WebView2 rendered in physical
# pixels, so real mouse clicks on the Settings page missed every control.
$win32Manifest = Join-Path $dir "MmfWinBridge.exe.manifest"
if (-not (Test-Path $win32Manifest)) {
    Write-Error "Win32 manifest not found at $win32Manifest"
    exit 1
}

# Locate official icon assets (..\assets\ primary, .\assets\ fallback).
$assetsCandidates = @(
    (Join-Path (Split-Path -Parent $dir) "assets"),
    (Join-Path $dir "assets")
)
$assetsDir = $assetsCandidates | Where-Object { Test-Path (Join-Path $_ "app.ico") } | Select-Object -First 1
if (-not $assetsDir) {
    Write-Error "Icon assets directory not found (checked: $($assetsCandidates -join ', '))"
    exit 1
}
$appIcon = Join-Path $assetsDir "app.ico"
$trayActiveIcon = Join-Path $assetsDir "mmf-tray-active.ico"
$trayPausedIcon = Join-Path $assetsDir "mmf-tray-paused.ico"
foreach ($icoPath in @($appIcon, $trayActiveIcon, $trayPausedIcon)) {
    if (-not (Test-Path $icoPath)) {
        Write-Error "Required icon asset not found at $icoPath"
        exit 1
    }
}

& $csc /nologo /optimize+ /warn:4 /platform:x64 `
    ("/win32manifest:" + $win32Manifest) `
    ("/win32icon:" + $appIcon) `
    ("/resource:" + $trayActiveIcon + ",MmfWinBridge.mmf-tray-active.ico") `
    ("/resource:" + $trayPausedIcon + ",MmfWinBridge.mmf-tray-paused.ico") `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    /r:System.Web.Extensions.dll `
    /r:System.Management.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    /r:"$webView2Core" `
    /r:"$webView2WinForms" `
    /out:"MmfWinBridge.exe" `
    "Curves.cs" `
    "DragInertiaEngine.cs" `
    "PointerFreeze.cs" `
    "AppMatcher.cs" `
    "LogitechHidpp.cs" `
    "PtpTransport.cs" `
    "VhfPtpClient.cs" `
    "SyntheticPtpClient.cs" `
    "UsbipVhciClient.cs" `
    "UsbipPtpClient.cs" `
    "PtpScrollSession.cs" `
    "PtpGestureSession.cs" `
    "MediaControl.cs" `
    "HudOverlay.cs" `
    "ExposeOverlay.cs" `
    "ScrollAnalyzer.cs" `
    "ScrollDebugLog.cs" `
    "InputDebugStream.cs" `
    "MmfConfig.cs" `
    "ProfileManager.cs" `
    "DriverSetupHelper.cs" `
    "TelemetryClient.cs" `
    "DiagnosticsExporter.cs" `
    "AutoUpdater.cs" `
    "SmoothWheelSession.cs" `
    "RemapEngine.cs" `
    "MmfSettingsUi.cs" `
    "MmfWinBridge.cs"

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Built MmfWinBridge.exe successfully."

# Copy the WebView2 runtime assemblies next to the exe so it runs cleanly from its
# output folder. WebView2Loader.dll is the native loader the managed wrappers P/Invoke.
$runtimeDlls = @($webView2Core, $webView2WinForms)
foreach ($dll in $runtimeDlls) {
    if (Test-Path $dll) {
        Copy-Item -Path $dll -Destination $dir -Force
    } else {
        Write-Warning "WebView2 dependency not found (not copied): $dll"
    }
}
# Ship the x64 native loader under the WebView2Loader.dll name the wrapper P/Invokes.
if (Test-Path $webView2Loader) {
    Copy-Item -Path $webView2Loader -Destination (Join-Path $dir "WebView2Loader.dll") -Force
} else {
    Write-Warning "WebView2 native loader not found (not copied): $webView2Loader"
}

& ".\MmfWinBridge.exe" --status
