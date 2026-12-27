# build_qa.ps1 -- Compiles the MMF automated QA suite using inbox .NET 4.8 csc.exe
# (pure C# 5.0, /platform:x64, zero NuGet).
#
# Builds:
#   - MmfVhfMouseSmoke.exe (Day-0 kernel virtual mouse driver smoke test)
#   - MmfQaTarget.exe      (WebView2 + Win32 quantitative telemetry test target)
#   - MmfQaOther.exe       (Identical copy of MmfQaTarget.exe for multi-app S13 tests)
#   - MmfQaRunner.exe      (Suites 1..6 automated E2E QA harness, 71 tests)
#
# Usage (from C:\mmf-win-proto\mmf-qa-suite):
#   powershell -ExecutionPolicy Bypass -File .\build_qa.ps1
param(
    [string]$BridgeLibDir = $null
)
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $dir

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$uiaClient = Join-Path $wpfDir 'UIAutomationClient.dll'
$uiaTypes  = Join-Path $wpfDir 'UIAutomationTypes.dll'
$winBase   = Join-Path $wpfDir 'WindowsBase.dll'
foreach ($ref in @($uiaClient, $uiaTypes, $winBase)) {
    if (-not (Test-Path $ref)) { throw "Required WPF/UIA assembly missing: $ref" }
}

if (-not $BridgeLibDir) {
    $BridgeLibDir = Join-Path (Split-Path -Parent $dir) 'mmf-win-bridge\lib'
}
$wv2Core     = Join-Path $BridgeLibDir 'Microsoft.Web.WebView2.Core.dll'
$wv2WinForms = Join-Path $BridgeLibDir 'Microsoft.Web.WebView2.WinForms.dll'
$wv2Loader   = Join-Path $BridgeLibDir 'WebView2Loader_x64.dll'
foreach ($ref in @($wv2Core, $wv2WinForms)) {
    if (-not (Test-Path $ref)) { throw "WebView2 assembly missing: $ref" }
}

$manifest = Join-Path $dir 'MmfQa.exe.manifest'
if (-not (Test-Path $manifest)) { throw "Manifest missing: $manifest" }

Write-Host '== Building MmfVhfMouseSmoke.exe =='
& $csc /nologo /optimize+ /warn:4 /codepage:65001 /platform:x64 `
    /win32manifest:"$manifest" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    /out:"MmfVhfMouseSmoke.exe" `
    "VhfMouseClient.cs" `
    "MmfVhfMouseSmoke.cs"
if ($LASTEXITCODE -ne 0) { throw "MmfVhfMouseSmoke.exe build failed ($LASTEXITCODE)" }

Write-Host '== Building MmfQaTarget.exe =='
& $csc /nologo /optimize+ /warn:4 /codepage:65001 /platform:x64 `
    /win32manifest:"$manifest" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    /r:System.Web.Extensions.dll `
    /r:"$wv2Core" `
    /r:"$wv2WinForms" `
    /out:"MmfQaTarget.exe" `
    "MmfQaTarget.cs"
if ($LASTEXITCODE -ne 0) { throw "MmfQaTarget.exe build failed ($LASTEXITCODE)" }

# Copy identical binary under a distinct process name for S13 Per-App isolation tests.
Copy-Item -Path (Join-Path $dir 'MmfQaTarget.exe') -Destination (Join-Path $dir 'MmfQaOther.exe') -Force

# Stage WebView2 runtime DLLs alongside MmfQaTarget.exe / MmfQaOther.exe.
Copy-Item -Path $wv2Core     -Destination $dir -Force
Copy-Item -Path $wv2WinForms -Destination $dir -Force
if (Test-Path $wv2Loader) {
    Copy-Item -Path $wv2Loader -Destination (Join-Path $dir 'WebView2Loader.dll') -Force
}

$bridgeSrcDir     = Join-Path (Split-Path -Parent $dir) 'mmf-win-bridge'
$bridgeAutoUpdate = Join-Path $bridgeSrcDir 'AutoUpdater.cs'
$bridgeTelemetry  = Join-Path $bridgeSrcDir 'TelemetryClient.cs'
$bridgeDiag       = Join-Path $bridgeSrcDir 'DiagnosticsExporter.cs'
$bridgeDriverHelp = Join-Path $bridgeSrcDir 'DriverSetupHelper.cs'
$bridgePtpTrans   = Join-Path $bridgeSrcDir 'PtpTransport.cs'
$bridgeVhfPtp     = Join-Path $bridgeSrcDir 'VhfPtpClient.cs'
$bridgeSynthPtp   = Join-Path $bridgeSrcDir 'SyntheticPtpClient.cs'
$bridgeUsbipVhci  = Join-Path $bridgeSrcDir 'UsbipVhciClient.cs'
$bridgeCurves     = Join-Path $bridgeSrcDir 'Curves.cs'
$bridgeConfig     = Join-Path $bridgeSrcDir 'MmfConfig.cs'
$bridgeInertia    = Join-Path $bridgeSrcDir 'DragInertiaEngine.cs'
$bridgeFreeze     = Join-Path $bridgeSrcDir 'PointerFreeze.cs'
$bridgeAppMatcher = Join-Path $bridgeSrcDir 'AppMatcher.cs'
$bridgePtpGesture = Join-Path $bridgeSrcDir 'PtpGestureSession.cs'
foreach ($src in @(
    $bridgeAutoUpdate, $bridgeTelemetry, $bridgeDiag, $bridgeDriverHelp,
    $bridgePtpTrans, $bridgeVhfPtp, $bridgeSynthPtp, $bridgeUsbipVhci,
    $bridgeCurves, $bridgeConfig, $bridgeInertia, $bridgeFreeze,
    $bridgeAppMatcher, $bridgePtpGesture)) {
    if (-not (Test-Path $src)) { throw "Required bridge source missing: $src" }
}

Write-Host '== Building MmfQaRunner.exe =='
& $csc /nologo /optimize+ /warn:4 /codepage:65001 /platform:x64 `
    /win32manifest:"$manifest" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    /r:System.Web.Extensions.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    /r:"$winBase" `
    /r:"$uiaClient" `
    /r:"$uiaTypes" `
    /out:"MmfQaRunner.exe" `
    "$bridgeAutoUpdate" `
    "$bridgeTelemetry" `
    "$bridgeDiag" `
    "$bridgeDriverHelp" `
    "$bridgePtpTrans" `
    "$bridgeVhfPtp" `
    "$bridgeSynthPtp" `
    "$bridgeUsbipVhci" `
    "$bridgeCurves" `
    "$bridgeConfig" `
    "$bridgeInertia" `
    "$bridgeFreeze" `
    "$bridgeAppMatcher" `
    "$bridgePtpGesture" `
    "VhfMouseClient.cs" `
    "QaCommon.cs" `
    "QaSuite1Gui.cs" `
    "QaSuite2Scroll.cs" `
    "QaSuite3Buttons.cs" `
    "QaSuite4RealWorld.cs" `
    "QaSuite5ForkParity.cs" `
    "QaSuite6Shipping.cs" `
    "MmfQaRunner.cs"
if ($LASTEXITCODE -ne 0) { throw "MmfQaRunner.exe build failed ($LASTEXITCODE)" }

$tracesFile = Join-Path $dir 'm720_real_traces.json'
if (-not (Test-Path $tracesFile)) {
    throw "Required Suite 4 fixture missing alongside MmfQaRunner.exe: $tracesFile"
}

Write-Host 'QA_BUILD_OK'
Get-Item 'MmfVhfMouseSmoke.exe','MmfQaTarget.exe','MmfQaOther.exe','MmfQaRunner.exe','m720_real_traces.json' |
    Select-Object Name,Length,LastWriteTime | Format-Table -Auto
