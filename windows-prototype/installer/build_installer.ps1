# Stages Mac Mouse Fix Windows binaries, WebView2 dependencies, driver scripts,
# ARM64 (and optional x64) MmfVhfPtp driver packages, test cert, and devcon.exe,
# then builds the Inno Setup 6 installer and writes its .sha256 sidecar.
#
# Usage (from C:\mmf-win-proto\installer):
#   powershell -ExecutionPolicy Bypass -File .\build_installer.ps1 -Version 1.0.0 -Channel stable
param(
    [string]$Version = "1.0.0",
    [ValidateSet("stable", "beta")]
    [string]$Channel = "stable",
    [switch]$SkipBridgeBuild,
    [string]$OutDir = $null,
    [string]$IsoDrive = "D:",
    [string]$IsccPath = $null
)

$ErrorActionPreference = "Stop"

$installerDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$protoDir = Split-Path -Parent $installerDir
$bridgeDir = Join-Path $protoDir "mmf-win-bridge"
$assetsDir = Join-Path $protoDir "assets"
$ptpDir = Join-Path $protoDir "vhf-ptp"
$stageDir = Join-Path $installerDir "stage"

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $installerDir "dist"
}

Write-Host "==> Mac Mouse Fix Windows Installer Build"
Write-Host "    Version : $Version"
Write-Host "    Channel : $Channel"
Write-Host "    Stage   : $stageDir"
Write-Host "    OutDir  : $OutDir"

# 1. Build MmfWinBridge.exe unless -SkipBridgeBuild was specified.
if (-not $SkipBridgeBuild) {
    $bridgeBuildScript = Join-Path $bridgeDir "build_bridge.ps1"
    if (-not (Test-Path $bridgeBuildScript)) {
        throw "build_bridge.ps1 not found at $bridgeBuildScript"
    }
    Write-Host "==> Building MmfWinBridge.exe..."
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $bridgeBuildScript
    if ($LASTEXITCODE -ne 0) {
        throw "build_bridge.ps1 failed with exit code $LASTEXITCODE"
    }
}

# 2. Prepare clean staging directory.
if (Test-Path $stageDir) {
    Remove-Item -Path $stageDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function Copy-RequiredFile {
    param(
        [string[]]$Candidates,
        [string]$DestPath,
        [string]$Label
    )
    foreach ($c in $Candidates) {
        if ($c -and (Test-Path $c)) {
            $parent = Split-Path -Parent $DestPath
            if (-not (Test-Path $parent)) {
                New-Item -ItemType Directory -Force -Path $parent | Out-Null
            }
            Copy-Item -Path $c -Destination $DestPath -Force
            Write-Host "  [+] Staged $Label <- $c"
            return
        }
    }
    throw "Required file missing for $Label. Checked: $($Candidates -join ', ')"
}

# 3. Stage core MmfWinBridge app + WebView2 runtime assemblies + driver helper scripts.
Write-Host "==> Staging application files..."
Copy-RequiredFile -Candidates @((Join-Path $bridgeDir "MmfWinBridge.exe")) -DestPath (Join-Path $stageDir "MmfWinBridge.exe") -Label "MmfWinBridge.exe"
Copy-RequiredFile -Candidates @((Join-Path $bridgeDir "MmfSettingsApp.html")) -DestPath (Join-Path $stageDir "MmfSettingsApp.html") -Label "MmfSettingsApp.html"
Copy-RequiredFile -Candidates @((Join-Path $bridgeDir "MmfWinBridge.exe.manifest")) -DestPath (Join-Path $stageDir "MmfWinBridge.exe.manifest") -Label "MmfWinBridge.exe.manifest"
Copy-RequiredFile -Candidates @((Join-Path $assetsDir "app.ico"), (Join-Path $bridgeDir "assets\app.ico")) -DestPath (Join-Path $stageDir "app.ico") -Label "app.ico"
Copy-RequiredFile -Candidates @((Join-Path $bridgeDir "Microsoft.Web.WebView2.Core.dll"), (Join-Path $bridgeDir "lib\Microsoft.Web.WebView2.Core.dll")) -DestPath (Join-Path $stageDir "Microsoft.Web.WebView2.Core.dll") -Label "Microsoft.Web.WebView2.Core.dll"
Copy-RequiredFile -Candidates @((Join-Path $bridgeDir "Microsoft.Web.WebView2.WinForms.dll"), (Join-Path $bridgeDir "lib\Microsoft.Web.WebView2.WinForms.dll")) -DestPath (Join-Path $stageDir "Microsoft.Web.WebView2.WinForms.dll") -Label "Microsoft.Web.WebView2.WinForms.dll"
Copy-RequiredFile -Candidates @((Join-Path $bridgeDir "WebView2Loader.dll"), (Join-Path $bridgeDir "lib\WebView2Loader_x64.dll")) -DestPath (Join-Path $stageDir "WebView2Loader.dll") -Label "WebView2Loader.dll"
Copy-RequiredFile -Candidates @((Join-Path $installerDir "install_driver.ps1")) -DestPath (Join-Path $stageDir "install_driver.ps1") -Label "install_driver.ps1"
Copy-RequiredFile -Candidates @((Join-Path $installerDir "uninstall_driver.ps1")) -DestPath (Join-Path $stageDir "uninstall_driver.ps1") -Label "uninstall_driver.ps1"
Copy-RequiredFile -Candidates @((Join-Path $bridgeDir "install_usbip_driver.ps1")) -DestPath (Join-Path $stageDir "install_usbip_driver.ps1") -Label "install_usbip_driver.ps1"

# Stage Microsoft-signed Zero-Test-Mode usbip-win2 UDE driver packages (both x64 and arm64) + license.
Write-Host "==> Staging signed usbip-win2 UDE driver packages..."
Copy-RequiredFile -Candidates @((Join-Path $bridgeDir "drivers\usbip-win2-LICENSE.txt")) -DestPath (Join-Path $stageDir "drivers\usbip-win2-LICENSE.txt") -Label "drivers\usbip-win2-LICENSE.txt"
foreach ($usbipArch in @("x64", "arm64")) {
    foreach ($usbipFile in @("usbip2_ude.inf", "usbip2_ude.sys", "usbip2_ude.cat")) {
        $rel = "drivers\$usbipArch\usbip\$usbipFile"
        Copy-RequiredFile -Candidates @((Join-Path $bridgeDir $rel)) -DestPath (Join-Path $stageDir $rel) -Label $rel
    }
}

function Find-Devcon {
    param([string]$ArchToken)
    $isoRoot = $IsoDrive.TrimEnd('\') + "\"
    $directCandidates = @(
        (Join-Path $protoDir "devcon.exe"),
        (Join-Path $ptpDir "devcon.exe"),
        (Join-Path $ptpDir ("build\" + $ArchToken + "\devcon.exe")),
        (Join-Path "C:\mmf-win-proto" "devcon.exe"),
        (Join-Path $isoRoot "devcon.exe"),
        (Join-Path $isoRoot ("tools\" + $ArchToken + "\devcon.exe"))
    )
    foreach ($c in $directCandidates) {
        if (Test-Path $c) { return $c }
    }
    if (Test-Path $isoRoot) {
        $found = Get-ChildItem -Path $isoRoot -Filter "devcon.exe" -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match $ArchToken } |
            Select-Object -First 1 -ExpandProperty FullName
        if ($found) { return $found }
        $anyIso = Get-ChildItem -Path $isoRoot -Filter "devcon.exe" -Recurse -ErrorAction SilentlyContinue |
            Select-Object -First 1 -ExpandProperty FullName
        if ($anyIso) { return $anyIso }
    }
    $wdk = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\Tools\*\*\devcon.exe" -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match $ArchToken } |
        Select-Object -First 1 -ExpandProperty FullName
    if ($wdk) { return $wdk }
    return $null
}

function Export-TestDriverCert {
    param([string]$DestCerPath)
    $subject = "CN=MacMouseFixTestDriver"
    $cert = Get-ChildItem "Cert:\LocalMachine\My" -ErrorAction SilentlyContinue |
        Where-Object { $_.Subject -eq $subject } |
        Select-Object -First 1
    if (-not $cert) {
        $cert = Get-ChildItem "Cert:\CurrentUser\My" -ErrorAction SilentlyContinue |
            Where-Object { $_.Subject -eq $subject } |
            Select-Object -First 1
    }
    if ($cert) {
        Export-Certificate -Cert $cert -FilePath $DestCerPath -Force | Out-Null
        Write-Host "  [+] Exported test cert ($($cert.Thumbprint)) -> $DestCerPath"
        return $true
    }
    $fallbackCer = Join-Path $env:TEMP "mmf_test_driver.cer"
    if (Test-Path $fallbackCer) {
        Copy-Item -Path $fallbackCer -Destination $DestCerPath -Force
        Write-Host "  [+] Copied cached test cert -> $DestCerPath"
        return $true
    }
    Write-Warning "CN=MacMouseFixTestDriver certificate not found in LocalMachine\My or CurrentUser\My."
    return $false
}

function Stage-DriverArch {
    param(
        [string]$ArchFolder,
        [string]$BuildSubDir
    )
    $srcDir = Join-Path $ptpDir $BuildSubDir
    $sys = Join-Path $srcDir "MmfVhfPtp.sys"
    $inf = Join-Path $srcDir "MmfVhfPtp.inf"
    $cat = Join-Path $srcDir "MmfVhfPtp.cat"

    if (-not ((Test-Path $sys) -and (Test-Path $inf) -and (Test-Path $cat))) {
        Write-Host "  [-] Skipping $ArchFolder driver staging (incomplete package in $srcDir)."
        return $false
    }

    $destDir = Join-Path (Join-Path $stageDir "drivers") $ArchFolder
    New-Item -ItemType Directory -Force -Path $destDir | Out-Null
    Copy-Item -Path $sys -Destination (Join-Path $destDir "MmfVhfPtp.sys") -Force
    Copy-Item -Path $inf -Destination (Join-Path $destDir "MmfVhfPtp.inf") -Force
    Copy-Item -Path $cat -Destination (Join-Path $destDir "MmfVhfPtp.cat") -Force
    Write-Host "  [+] Staged $ArchFolder MmfVhfPtp.{sys,inf,cat} <- $srcDir"

    Export-TestDriverCert -DestCerPath (Join-Path $destDir "MacMouseFixTestDriver.cer") | Out-Null

    $devcon = Find-Devcon -ArchToken $ArchFolder
    if ($devcon) {
        Copy-Item -Path $devcon -Destination (Join-Path $destDir "devcon.exe") -Force
        Write-Host "  [+] Staged $ArchFolder devcon.exe <- $devcon"
    } else {
        Write-Warning "devcon.exe not found for $ArchFolder; install_driver.ps1 will add driver via pnputil only."
    }
    return $true
}

# 4. Stage ARM64 driver (primary on Lux-Tiny11-ARM) and optional x64 driver.
Write-Host "==> Staging MmfVhfPtp driver packages..."
$arm64Staged = Stage-DriverArch -ArchFolder "arm64" -BuildSubDir "build\ARM64"
$x64Staged = Stage-DriverArch -ArchFolder "x64" -BuildSubDir "build\x64"
if (-not $arm64Staged -and -not $x64Staged) {
    Write-Warning "No MmfVhfPtp driver packages were staged. Installer will ship app-only (SmoothWheel mode)."
}

# 5. Locate Inno Setup 6 compiler (ISCC.exe).
$isccCandidates = @()
if (-not [string]::IsNullOrWhiteSpace($IsccPath)) { $isccCandidates += $IsccPath }
$isccCandidates += @(
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$cmdIscc = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
if ($cmdIscc) { $isccCandidates += $cmdIscc.Source }

$resolvedIscc = $isccCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $resolvedIscc) {
    throw "Inno Setup 6 compiler (ISCC.exe) not found. Install Inno Setup 6 (e.g. innosetup-6.x.x.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART) or pass -IsccPath."
}
Write-Host "==> Compiling installer with $resolvedIscc ..."

$issFile = Join-Path $installerDir "setup.iss"
if (-not (Test-Path $issFile)) {
    throw "setup.iss not found at $issFile"
}

& $resolvedIscc `
    ("/DAppVersion=" + $Version) `
    ("/DBuildChannel=" + $Channel) `
    ("/DStageDir=" + $stageDir) `
    ("/DOutputDir=" + $OutDir) `
    $issFile
if ($LASTEXITCODE -ne 0) {
    throw "ISCC.exe failed with exit code $LASTEXITCODE"
}

# 6. Verify output artifact, compute SHA-256, and write .sha256 sidecar.
$setupExe = Join-Path $OutDir ("MacMouseFix-" + $Version + "-Windows-Setup.exe")
if (-not (Test-Path $setupExe)) {
    throw "Expected installer output not found: $setupExe"
}

$item = Get-Item $setupExe
$hash = (Get-FileHash -Algorithm SHA256 -Path $setupExe).Hash.ToLowerInvariant()
$shaFile = $setupExe + ".sha256"
Set-Content -Path $shaFile -Value ($hash + "  " + $item.Name) -Encoding ASCII -NoNewline

Write-Host ""
Write-Host "INSTALLER_BUILD_OK"
Write-Host ("OUTPUT_PATH=" + $item.FullName)
Write-Host ("OUTPUT_SIZE=" + $item.Length)
Write-Host ("OUTPUT_SHA256=" + $hash)
Write-Host ("OUTPUT_SHA_FILE=" + $shaFile)
