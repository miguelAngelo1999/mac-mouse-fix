# Stamp, catalog, test-sign, and install MmfVhfMouse.sys + create/update the
# ROOT\MmfVhfMouse device node, using the mounted MMF toolchain ISO.
# Run elevated (SYSTEM via prlctl is fine). testsigning must already be ON.
#
# Usage: powershell -ExecutionPolicy Bypass -File .\sign_and_install.ps1 -IsoDrive D:
param(
    [string]$IsoDrive = 'D:',
    [string]$BuildDir = $null
)
$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $scriptDir
if (-not $BuildDir) { $BuildDir = Join-Path $scriptDir 'build\ARM64' }

if (-not (Get-Command signtool.exe -ErrorAction SilentlyContinue)) {
    . (Join-Path ($IsoDrive + '\') 'SETUP_ENV.ps1')
}

$sys = Join-Path $BuildDir 'MmfVhfMouse.sys'
$inf = Join-Path $BuildDir 'MmfVhfMouse.inf'
$cat = Join-Path $BuildDir 'MmfVhfMouse.cat'
if (-not (Test-Path $sys)) { throw "missing $sys - build first" }

# Place the INF next to the .sys so Inf2Cat catalogs the whole package dir.
Copy-Item (Join-Path $scriptDir 'MmfVhfMouse.inf') $inf -Force
(Get-Item $inf).IsReadOnly = $false

# 1. Stamp the INF DriverVer with a monotonic version (1.0.<MMdd>.<HHmm>).
$ver = '1.0.' + (Get-Date -Format 'MMdd') + '.' + (Get-Date -Format 'HHmm')
Write-Host ('== stampinf (DriverVer version ' + $ver + ') ==')
& stampinf.exe -f $inf -d '*' -v $ver -a 'ARM64'
if ($LASTEXITCODE -ne 0) { throw "stampinf failed ($LASTEXITCODE)" }

# 2. Generate the ARM64 catalog.
Write-Host '== Inf2Cat =='
$osList = '10_VB_ARM64,10_CO_ARM64,10_NI_ARM64,10_GE_ARM64'
& Inf2Cat.exe /driver:$BuildDir /os:$osList /verbose
if ($LASTEXITCODE -ne 0) {
    Write-Warning "Inf2Cat /os:$osList failed ($LASTEXITCODE); retrying with 10_GE_ARM64 only"
    & Inf2Cat.exe /driver:$BuildDir /os:10_GE_ARM64 /verbose
    if ($LASTEXITCODE -ne 0) { throw "Inf2Cat failed ($LASTEXITCODE)" }
}
if (-not (Test-Path $cat)) { throw "catalog not produced: $cat" }

# 3. Reuse (or create) the trusted CN=MacMouseFixTestDriver certificate.
$subject = 'CN=MacMouseFixTestDriver'
$cert = Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.Subject -eq $subject } | Select-Object -First 1
if (-not $cert) {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject `
        -CertStoreLocation 'Cert:\LocalMachine\My' -KeyUsage DigitalSignature `
        -KeyExportPolicy Exportable -NotAfter (Get-Date).AddYears(5) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3')
    Write-Host ("created cert " + $cert.Thumbprint)
}
$cerPath = Join-Path $env:TEMP 'mmf_test_driver.cer'
Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
& certutil.exe -f -addstore Root $cerPath | Out-Null
& certutil.exe -f -addstore TrustedPublisher $cerPath | Out-Null
$thumb = $cert.Thumbprint

# 4. SHA256-sign the .sys and .cat with the test cert.
Write-Host '== signtool sign .sys =='
& signtool.exe sign /v /fd SHA256 /sha1 $thumb /s My $sys
if ($LASTEXITCODE -ne 0) {
    & signtool.exe sign /v /sm /fd SHA256 /sha1 $thumb /s My $sys
    if ($LASTEXITCODE -ne 0) { throw "sign .sys failed" }
}
Write-Host '== signtool sign .cat =='
& signtool.exe sign /v /sm /fd SHA256 /sha1 $thumb /s My $cat
if ($LASTEXITCODE -ne 0) { throw "sign .cat failed" }

Write-Host '== signtool verify .sys =='
& signtool.exe verify /v /pa $sys
Write-Host '== signtool verify .cat =='
& signtool.exe verify /v /pa /c $cat $sys

# 5. Stage package into DriverStore, then create or update ROOT\MmfVhfMouse.
Write-Host '== pnputil add-driver =='
& pnputil.exe /add-driver $inf /install
Write-Host ('pnputil exit=' + $LASTEXITCODE)

Write-Host '== devcon: find existing Root\MmfVhfMouse node by hardware id =='
$existing = (& devcon.exe findall 'Root\MmfVhfMouse' 2>&1 | Out-String)
Write-Host $existing
if (($existing -notmatch 'No matching devices found') -and
    ($existing -match 'Root\\MmfVhfMouse' -or $existing -match 'Virtual Mouse')) {
    Write-Host 'node exists; UPDATING in place (no duplicate node)'
    & devcon.exe update $inf 'Root\MmfVhfMouse'
} else {
    Write-Host 'no node; creating Root\MmfVhfMouse'
    & devcon.exe install $inf 'Root\MmfVhfMouse'
}
Write-Host ('devcon exit=' + $LASTEXITCODE)

Start-Sleep -Seconds 2
Write-Host '== Get-PnpDevice MmfVhfMouse (+ PTP status) =='
Get-PnpDevice -FriendlyName '*Mac Mouse Fix*' -ErrorAction SilentlyContinue |
    Select-Object Status,Class,FriendlyName,InstanceId | Format-Table -Auto | Out-String
Get-PnpDevice -InstanceId '*VID_1209&PID_4D4E*' -ErrorAction SilentlyContinue |
    Select-Object Status,Class,FriendlyName,InstanceId | Format-Table -Auto | Out-String
Write-Host 'INSTALL_DONE'
