# Stamp, catalog, test-sign, and install MmfVhfPtp.sys + create the ROOT\MmfVhfPtp
# device node, using the mounted MMF toolchain ISO. Run elevated (SYSTEM via
# prlctl is fine). testsigning must already be ON.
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

$sys = Join-Path $BuildDir 'MmfVhfPtp.sys'
$inf = Join-Path $BuildDir 'MmfVhfPtp.inf'
$cat = Join-Path $BuildDir 'MmfVhfPtp.cat'
if (-not (Test-Path $sys)) { throw "missing $sys - build first" }

# Place the INF next to the .sys so Inf2Cat catalogs the whole package dir.
Copy-Item (Join-Path $scriptDir 'MmfVhfPtp.inf') $inf -Force

# 1. Stamp the INF DriverVer (fresh date/time + version) so the catalog matches.
#    The version MUST increase every rebuild, otherwise pnputil /add-driver sees
#    the package as "up-to-date" (exit 259) and the devnode keeps running the OLD
#    .sys from the DriverStore. Derive a monotonic build number from the clock:
#    1.0.<MMdd>.<HHmm> so each rebuild in a given minute is strictly newer than
#    any earlier day/time.
$ver = '1.0.' + (Get-Date -Format 'MMdd') + '.' + (Get-Date -Format 'HHmm')
Write-Host ('== stampinf (DriverVer version ' + $ver + ') ==')
& stampinf.exe -f $inf -d '*' -v $ver -a 'ARM64'
if ($LASTEXITCODE -ne 0) { throw "stampinf failed ($LASTEXITCODE)" }

# 2. Generate the catalog for ARM64. This Inf2Cat's valid ARM64 OS tokens are
#    10_VB_ARM64 / 10_CO_ARM64 / 10_NI_ARM64 / 10_GE_ARM64 (there is NO bare
#    '10_ARM64'). The target VM is Win11 build 2620x (Germanium), so target the
#    broad set from Vibranium (21H2) through Germanium for compatibility.
Write-Host '== Inf2Cat =='
$osList = '10_VB_ARM64,10_CO_ARM64,10_NI_ARM64,10_GE_ARM64'
& Inf2Cat.exe /driver:$BuildDir /os:$osList /verbose
if ($LASTEXITCODE -ne 0) {
    Write-Warning "Inf2Cat /os:$osList failed ($LASTEXITCODE); retrying with 10_GE_ARM64 only"
    & Inf2Cat.exe /driver:$BuildDir /os:10_GE_ARM64 /verbose
    if ($LASTEXITCODE -ne 0) { throw "Inf2Cat failed ($LASTEXITCODE)" }
}
if (-not (Test-Path $cat)) { throw "catalog not produced: $cat" }

# 3. Create / reuse the test code-signing cert, trusted in Root + TrustedPublisher.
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
# Use certutil for the machine Root/TrustedPublisher stores: the PowerShell
# Import-Certificate provider can return E_ACCESSDENIED writing LocalMachine\Root
# even as SYSTEM, whereas certutil -addstore writes them reliably.
& certutil.exe -f -addstore Root $cerPath | Out-Null
& certutil.exe -f -addstore TrustedPublisher $cerPath | Out-Null
$thumb = $cert.Thumbprint

# 4. SHA256-sign the .sys and .cat with the test cert.
Write-Host '== signtool sign .sys =='
& signtool.exe sign /v /fd SHA256 /sha1 $thumb /s My $sys
if ($LASTEXITCODE -ne 0) {
    # LocalMachine\My is store 'My' at machine scope; use /sm for machine store.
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

# 5. Install the driver package into the store, then create the ROOT\MmfVhfPtp
#    device node (pnputil alone does NOT create a root-enumerated devnode).
Write-Host '== pnputil add-driver =='
& pnputil.exe /add-driver $inf /install
Write-Host ('pnputil exit=' + $LASTEXITCODE)

# Detect an existing node by HARDWARE ID (Root\MmfVhfPtp), NOT by instance id:
# PnP assigns the instance as ROOT\HIDCLASS\NNNN, so a `devcon find
# 'ROOT\MmfVhfPtp'` (instance pattern) never matches and the old code then took
# the `install` branch and created a DUPLICATE node (ROOT\HIDCLASS\0001 in Error
# state). `devcon find =HID *Root\MmfVhfPtp*` / hwid match is the correct probe.
Write-Host '== devcon: find existing node by hardware id =='
$existing = (& devcon.exe findall 'Root\MmfVhfPtp' 2>&1 | Out-String)
Write-Host $existing
if ($existing -match 'Root\\MmfVhfPtp' -or $existing -match 'Mac Mouse Fix') {
    Write-Host 'node exists; UPDATING in place (no new node)'
    # Update every node bound to this hardware id in place.
    & devcon.exe update $inf 'Root\MmfVhfPtp'
} else {
    Write-Host 'no node; creating one'
    & devcon.exe install $inf 'Root\MmfVhfPtp'
}
Write-Host ('devcon exit=' + $LASTEXITCODE)

Start-Sleep -Seconds 2
Write-Host '== Get-PnpDevice MmfVhfPtp =='
Get-PnpDevice -FriendlyName '*Mac Mouse Fix*' -ErrorAction SilentlyContinue |
    Select-Object Status,Class,FriendlyName,InstanceId | Format-Table -Auto | Out-String
Write-Host 'INSTALL_DONE'
