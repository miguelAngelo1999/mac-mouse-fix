# Sanctioned, idempotent installer for the Mac Mouse Fix Virtual Precision
# Touchpad driver (MmfVhfPtp / Root\MmfVhfPtp).
# Never bypasses Windows KMCS or UEFI Secure Boot.
#
# Exit codes:
#   0  - Success (installed/updated, or Test Mode enabled + RunOnce scheduled)
#   5  - Not running with Administrator privileges
#   6  - Required driver package files missing
#   10 - Secure Boot is enabled; cannot enable Windows Test Mode
#   11 - Test Mode is off and driver is test-signed (re-run with -EnableTestMode)
#   12 - bcdedit /set testsigning on failed
#   13 - pnputil or devcon installation failed
param(
    [string]$AppDir = $null,
    [switch]$EnableTestMode,
    [switch]$Reboot,
    [switch]$Silent
)

$ErrorActionPreference = "Stop"

$scriptPath = $MyInvocation.MyCommand.Path
$scriptDir = Split-Path -Parent $scriptPath
if ([string]::IsNullOrWhiteSpace($AppDir)) {
    $AppDir = $scriptDir
}
$AppDir = $AppDir.TrimEnd('\', '/')
$logPath = Join-Path $env:TEMP "mmf_driver_install.log"

function Write-Log {
    param([string]$Message)
    $ts = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss")
    $line = "[$ts] $Message"
    try { Add-Content -Path $logPath -Value $line -Encoding UTF8 -ErrorAction SilentlyContinue } catch {}
    if (-not $Silent) {
        Write-Host $line
    }
}

function Test-IsAdministrator {
    try {
        $id = [Security.Principal.WindowsIdentity]::GetCurrent()
        $principal = New-Object Security.Principal.WindowsPrincipal($id)
        return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } catch {
        return $false
    }
}

function Get-NativeArchFolder {
    try {
        $machineArch = [System.Environment]::GetEnvironmentVariable("PROCESSOR_ARCHITECTURE", "Machine")
        if ($machineArch -and ($machineArch.ToUpperInvariant() -like "*ARM64*")) {
            return "arm64"
        }
    } catch {}
    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
        if ($os -and $os.OSArchitecture -and ($os.OSArchitecture.ToUpperInvariant() -like "*ARM*")) {
            return "arm64"
        }
    } catch {}
    if (($env:PROCESSOR_ARCHITECTURE -like "*ARM64*") -or ($env:PROCESSOR_ARCHITEW6432 -like "*ARM64*")) {
        return "arm64"
    }
    return "x64"
}

function Test-TestSigningOn {
    try {
        $opts = (Get-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Control" -Name "SystemStartOptions" -ErrorAction SilentlyContinue).SystemStartOptions
        if ($opts -and ($opts -match '(^|\s)TESTSIGNING(\s|$)')) {
            return $true
        }
    } catch {}
    try {
        $bcd = (& bcdedit.exe /enum "{current}" 2>&1 | Out-String)
        if ($bcd -match 'testsigning\s+Yes') {
            return $true
        }
    } catch {}
    return $false
}

function Test-SecureBootOn {
    try {
        $val = (Get-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot\State" -Name "UEFISecureBootEnabled" -ErrorAction SilentlyContinue).UEFISecureBootEnabled
        if ($null -ne $val) {
            return ([int]$val -eq 1)
        }
    } catch {}
    try {
        return [bool](Confirm-SecureBootUEFI -ErrorAction Stop)
    } catch {
        return $false
    }
}

function Test-IsCatalogProductionSigned {
    param([string]$CatalogPath)
    if (-not (Test-Path $CatalogPath)) { return $false }
    try {
        $sig = Get-AuthenticodeSignature -FilePath $CatalogPath -ErrorAction Stop
        if ($sig.Status -ne "Valid" -or $null -eq $sig.SignerCertificate) {
            return $false
        }
        $subj = [string]$sig.SignerCertificate.Subject
        $issuer = [string]$sig.SignerCertificate.Issuer
        if (($subj -match "MacMouseFixTestDriver") -or ($issuer -match "MacMouseFixTestDriver")) {
            return $false
        }
        if ($subj -eq $issuer) {
            return $false
        }
        return ($issuer -match "Microsoft")
    } catch {
        return $false
    }
}

function Ensure-CertTrusted {
    param([string]$CerPath)
    if (-not (Test-Path $CerPath)) {
        Write-Log "Test certificate not present at $CerPath (skipping cert trust)."
        return
    }
    $cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($CerPath)
    $thumb = $cert.Thumbprint.ToUpperInvariant()
    Write-Log "Checking certificate trust for thumbprint $thumb ($($cert.Subject))."

    $rootMatch = Get-ChildItem "Cert:\LocalMachine\Root" -ErrorAction SilentlyContinue |
        Where-Object { $_.Thumbprint -and ($_.Thumbprint.ToUpperInvariant() -eq $thumb) } |
        Select-Object -First 1
    if (-not $rootMatch) {
        Write-Log "Importing certificate into LocalMachine\Root via certutil..."
        & certutil.exe -f -addstore Root $CerPath | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "certutil -addstore Root failed with exit code $LASTEXITCODE"
        }
    } else {
        Write-Log "Certificate already trusted in LocalMachine\Root."
    }

    $pubMatch = Get-ChildItem "Cert:\LocalMachine\TrustedPublisher" -ErrorAction SilentlyContinue |
        Where-Object { $_.Thumbprint -and ($_.Thumbprint.ToUpperInvariant() -eq $thumb) } |
        Select-Object -First 1
    if (-not $pubMatch) {
        Write-Log "Importing certificate into LocalMachine\TrustedPublisher via certutil..."
        & certutil.exe -f -addstore TrustedPublisher $CerPath | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "certutil -addstore TrustedPublisher failed with exit code $LASTEXITCODE"
        }
    } else {
        Write-Log "Certificate already trusted in LocalMachine\TrustedPublisher."
    }
}

Write-Log "=== Mac Mouse Fix Driver Setup started (AppDir=$AppDir, EnableTestMode=$EnableTestMode, Reboot=$Reboot, Silent=$Silent) ==="

if (-not (Test-IsAdministrator)) {
    Write-Log "ERROR: Administrator privileges are required to install the trackpad driver."
    exit 5
}

$arch = Get-NativeArchFolder
$driverDir = Join-Path (Join-Path $AppDir "drivers") $arch
$infPath = Join-Path $driverDir "MmfVhfPtp.inf"
$sysPath = Join-Path $driverDir "MmfVhfPtp.sys"
$catPath = Join-Path $driverDir "MmfVhfPtp.cat"

$cerCandidates = @(
    (Join-Path $driverDir "MacMouseFixTestDriver.cer"),
    (Join-Path (Join-Path $AppDir "drivers") "MacMouseFixTestDriver.cer")
)
$cerPath = $cerCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

$devconCandidates = @(
    (Join-Path $driverDir "devcon.exe"),
    (Join-Path (Join-Path $AppDir "drivers") "devcon.exe"),
    (Join-Path $AppDir "devcon.exe")
)
$devconPath = $devconCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

Write-Log "Detected native architecture: $arch (driverDir=$driverDir)"

if (-not ((Test-Path $infPath) -and (Test-Path $sysPath) -and (Test-Path $catPath))) {
    Write-Log "ERROR: Required driver files missing under $driverDir (need MmfVhfPtp.inf, MmfVhfPtp.sys, MmfVhfPtp.cat)."
    exit 6
}

$isWhql = Test-IsCatalogProductionSigned -CatalogPath $catPath
$testSigningOn = Test-TestSigningOn
$secureBootOn = Test-SecureBootOn
Write-Log "State: isWhql=$isWhql testSigningOn=$testSigningOn secureBootOn=$secureBootOn"

$runOnceKey = "HKLM:\Software\Microsoft\Windows\CurrentVersion\RunOnce"
$runOnceName = "MacMouseFixDriverSetup"

if ($EnableTestMode -and (-not $testSigningOn) -and (-not $isWhql)) {
    if ($secureBootOn) {
        Write-Log "ERROR: UEFI Secure Boot is enabled. Disable Secure Boot in firmware settings before enabling Windows Test Mode."
        exit 10
    }

    Write-Log "Enabling Windows Test Mode via bcdedit /set testsigning on..."
    & bcdedit.exe /set testsigning on | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Log "ERROR: bcdedit /set testsigning on failed (exit=$LASTEXITCODE)."
        exit 12
    }

    $runOnceCmd = "powershell.exe -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$scriptPath`" -AppDir `"$AppDir`" -Silent"
    if (-not (Test-Path $runOnceKey)) {
        New-Item -Path $runOnceKey -Force | Out-Null
    }
    Set-ItemProperty -Path $runOnceKey -Name $runOnceName -Value $runOnceCmd -Type String
    Write-Log "Registered RunOnce post-reboot driver setup: $runOnceCmd"

    if ($Reboot) {
        Write-Log "Scheduling restart in 5 seconds..."
        & shutdown.exe /r /t 5 /c "Mac Mouse Fix enabled Windows Test Mode and will finish installing the Virtual Touchpad Driver after restart." | Out-Null
    } else {
        Write-Log "Test Mode enabled. Please restart Windows to complete driver installation automatically."
    }
    exit 0
}

if ((-not $testSigningOn) -and (-not $isWhql)) {
    Write-Log "ERROR: Windows Test Mode is OFF and driver is test-signed. Re-run with -EnableTestMode (after disabling Secure Boot) or use SmoothWheel mode."
    exit 11
}

# Trust test-signing certificate idempotently only after Secure Boot / Test Mode checks pass.
if (-not $isWhql -and $cerPath) {
    Ensure-CertTrusted -CerPath $cerPath
}

# Stage and install driver package into Windows Driver Store.
Write-Log "Running pnputil /add-driver $infPath /install ..."
$pnpOut = (& pnputil.exe /add-driver $infPath /install 2>&1 | Out-String)
$pnpCode = $LASTEXITCODE
Write-Log ("pnputil exit=" + $pnpCode + " output=" + ($pnpOut -replace '[\r\n]+', ' | '))
if (($pnpCode -ne 0) -and ($pnpCode -ne 259) -and ($pnpCode -ne 3010)) {
    Write-Log "ERROR: pnputil /add-driver failed with exit code $pnpCode."
    exit 13
}

# Create or update the Root\MmfVhfPtp root-enumerated device node in place.
# Query by hardware ID (Root\MmfVhfPtp) so we never create duplicate nodes.
if ($devconPath) {
    Write-Log "Using devcon at $devconPath"
    $existing = (& $devconPath findall "Root\MmfVhfPtp" 2>&1 | Out-String)
    Write-Log ("devcon findall: " + ($existing -replace '[\r\n]+', ' | '))
    if (($existing -match 'Root\\MmfVhfPtp') -or ($existing -match 'Mac Mouse Fix')) {
        Write-Log "Existing Root\MmfVhfPtp node found; updating in place..."
        $dcOut = (& $devconPath update $infPath "Root\MmfVhfPtp" 2>&1 | Out-String)
    } else {
        Write-Log "No existing Root\MmfVhfPtp node found; creating device node..."
        $dcOut = (& $devconPath install $infPath "Root\MmfVhfPtp" 2>&1 | Out-String)
    }
    $dcCode = $LASTEXITCODE
    Write-Log ("devcon exit=" + $dcCode + " output=" + ($dcOut -replace '[\r\n]+', ' | '))
    if (($dcCode -ne 0) -and ($dcCode -ne 1)) {
        # devcon returns 0 on success, 1 when reboot is required.
        Write-Log "ERROR: devcon failed with exit code $dcCode."
        exit 13
    }
} else {
    Write-Log "WARNING: devcon.exe not found under $driverDir; driver was added to the store via pnputil only."
}

# Clear any pending post-reboot RunOnce value once installation completes.
try {
    Remove-ItemProperty -Path $runOnceKey -Name $runOnceName -ErrorAction SilentlyContinue
} catch {}

Write-Log "=== Mac Mouse Fix Driver Setup completed successfully ==="
exit 0
