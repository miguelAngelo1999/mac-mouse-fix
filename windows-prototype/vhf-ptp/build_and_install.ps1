# Build, self-sign, and install MmfVhfPtp KMDF+VHF Precision Touchpad driver on ARM64 Windows 11.
# Run in an elevated PowerShell prompt inside C:\mmf-win-proto\vhf-ptp\ after testsigning is ON.
param(
    [string]$Configuration = "Release",
    [string]$Platform = "ARM64"
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $scriptDir

# 1. Check testsigning
$bcd = bcdedit /enum "{current}" | Out-String
if ($bcd -notmatch "testsigning\s+Yes") {
    Write-Warning "testsigning is not ON. Run .\enable_testsigning.ps1 first after disabling Secure Boot."
}

# 2. Locate MSBuild (Visual Studio Build Tools / Community with WDK)
$msbuild = Get-ChildItem "C:\Program Files*\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\*\MSBuild.exe" -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $msbuild) {
    Write-Error "MSBuild not found. Install Visual Studio Build Tools with C++ ARM64 + Windows 11 WDK (VhfKm.lib)."
    exit 1
}

Write-Host "Using MSBuild: $msbuild"
& $msbuild "MmfVhfPtp.vcxproj" /p:Configuration=$Configuration /p:Platform=$Platform /t:Rebuild
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$outDir = Join-Path $scriptDir "$Platform\$Configuration\MmfVhfPtp"
if (-not (Test-Path $outDir)) {
    $outDir = Join-Path $scriptDir "$Platform\$Configuration"
}
$sysPath = Join-Path $outDir "MmfVhfPtp.sys"
$infPath = Join-Path $outDir "MmfVhfPtp.inf"

# 3. Create / reuse self-signed test certificate
$certSubject = "CN=MacMouseFixTestDriver"
$cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $certSubject } | Select-Object -First 1
if (-not $cert) {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $certSubject -CertStoreLocation "Cert:\CurrentUser\My" -NotAfter (Get-Date).AddYears(5)
    Write-Host "Created test cert: $($cert.Thumbprint)"
}

# Trust cert in Root & TrustedPublisher
$cerPath = Join-Path $env:TEMP "mmf_test_driver.cer"
Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\LocalMachine\Root" | Out-Null
Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\LocalMachine\TrustedPublisher" | Out-Null

# 4. Sign .sys and generate/sign .cat
$signtool = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin\*\*\signtool.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
$inf2cat = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin\*\*\inf2cat.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName

if ($signtool -and (Test-Path $sysPath)) {
    & $signtool sign /v /s My /n "MacMouseFixTestDriver" /fd SHA256 $sysPath
}
if ($inf2cat) {
    $osFlag = if ($Platform -eq "ARM64") { "10_ARM64" } else { "10_X64" }
    & $inf2cat /driver:$outDir /os:$osFlag
    $catPath = Join-Path $outDir "MmfVhfPtp.cat"
    if (Test-Path $catPath) {
        & $signtool sign /v /s My /n "MacMouseFixTestDriver" /fd SHA256 $catPath
    }
}

# 5. Install root-enumerated device via pnputil + devcon (if present)
pnputil /add-driver $infPath /install
$devcon = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\Tools\*\*\devcon.exe" -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty FullName
if ($devcon) {
    & $devcon install $infPath "Root\MmfVhfPtp"
} else {
    Write-Host "INF added to driver store. Use devcon install $infPath Root\MmfVhfPtp (or Device Manager -> Add legacy hardware) to create the Root\MmfVhfPtp node."
}

Write-Host "Verify in Settings -> Bluetooth & devices -> Touchpad."
