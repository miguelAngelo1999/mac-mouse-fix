# Build MmfVhfMouse.sys (ARM64 kernel driver) directly with cl.exe + link.exe
# against the mounted MMF toolchain ISO (no MSBuild, no full WDK install).
#
# Prereq: the toolchain ISO is mounted and D:\SETUP_ENV.ps1 (or -IsoDrive)
# sets INCLUDE / LIB / PATH.
#
# Usage (from C:\mmf-win-proto\vhf-mouse):
#   powershell -ExecutionPolicy Bypass -File .\build_driver.ps1 -IsoDrive D:
param(
    [string]$IsoDrive = 'D:',
    [string]$OutDir   = $null
)
$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $scriptDir
if (-not $OutDir) { $OutDir = Join-Path $scriptDir 'build\ARM64' }

# Set up the toolchain env from the ISO if cl.exe is not already on PATH.
if (-not (Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    $setup = Join-Path ($IsoDrive + '\') 'SETUP_ENV.ps1'
    if (-not (Test-Path $setup)) { throw "SETUP_ENV.ps1 not found at $setup; pass -IsoDrive" }
    . $setup
}

$kit = $env:MMF_KITROOT
if (-not $kit) { throw 'toolchain env not set (MMF_KITROOT empty)' }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$obj = Join-Path $OutDir 'Driver.obj'
$sys = Join-Path $OutDir 'MmfVhfMouse.sys'

# --- Compile ------------------------------------------------------------------
# Mirrors vhf-ptp/build_driver.ps1 exact ARM64 KMDF 1.33 kernel flags.
$clArgs = @(
    '/nologo','/c','/Zi','/W4','/WX-','/O2','/Oi','/Oy-','/Gm-','/GF','/Gy',
    '/kernel','/GS',
    '/D_ARM64_','/DSTD_CALL','/D_WIN64',
    '/DKMDF_VERSION_MAJOR=1','/DKMDF_VERSION_MINOR=33',
    '/DNTDDI_VERSION=0x0A000010','/D_WIN32_WINNT=0x0A00','/DWINVER=0x0A00',
    '/DNDEBUG','/DPOOL_NX_OPTIN=1',
    '/FS',
    ("/Fo" + $obj),
    ("/Fd" + (Join-Path $OutDir 'vc140.pdb')),
    'Driver.c'
)
Write-Host "== cl.exe (MmfVhfMouse) =="
& cl.exe @clArgs
if ($LASTEXITCODE -ne 0) { throw "cl.exe failed ($LASTEXITCODE)" }

# --- Link ---------------------------------------------------------------------
$libs = @(
    'WdfDriverEntry.lib','WdfLdr.lib',
    'ntoskrnl.lib','hal.lib','wdmsec.lib','VhfKm.lib',
    'BufferOverflowFastFailK.lib','libcntpr.lib'
)
$linkArgs = @(
    '/nologo','/DRIVER','/SUBSYSTEM:NATIVE,10.0',
    '/ENTRY:FxDriverEntry','/MACHINE:ARM64',
    '/NODEFAULTLIB','/DEBUG','/INCREMENTAL:NO','/RELEASE',
    '/OPT:REF','/OPT:ICF',
    '/MANIFEST:NO',
    ('/PDB:' + (Join-Path $OutDir 'MmfVhfMouse.pdb')),
    ('/OUT:' + $sys),
    $obj
) + $libs
Write-Host "== link.exe (MmfVhfMouse) =="
& link.exe @linkArgs
if ($LASTEXITCODE -ne 0) { throw "link.exe failed ($LASTEXITCODE)" }

Write-Host ("BUILD_OK " + $sys)
(Get-Item $sys) | Select-Object FullName,Length,LastWriteTime | Format-List
