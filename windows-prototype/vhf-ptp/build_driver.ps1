# Build MmfVhfPtp.sys (ARM64 kernel driver) directly with cl.exe + link.exe
# against the mounted MMF toolchain ISO (no MSBuild, no full WDK install).
#
# Prereq: the toolchain ISO is mounted and D:\SETUP_ENV.ps1 (or the drive this
# script finds) has set INCLUDE / LIB / PATH. If not already set, pass -IsoDrive.
#
# Usage (from C:\mmf-win-proto\vhf-ptp):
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

$msvcVer = $env:MMF_VCROOT
$kit     = $env:MMF_KITROOT
$sdkVer  = $env:MMF_SDKVER
$wdfVer  = $env:MMF_WDFVER
if (-not $kit) { throw 'toolchain env not set (MMF_KITROOT empty)' }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$obj = Join-Path $OutDir 'Driver.obj'
$sys = Join-Path $OutDir 'MmfVhfPtp.sys'

# --- Compile ------------------------------------------------------------------
# /kernel      : kernel-mode C, disables C++ EH / RTTI, picks kernel CRT model
# /GS          : buffer security checks (links BufferOverflowFastFailK.lib)
# /Gm-         : no minimal rebuild
# /O2 /Oy-     : optimize, keep frame pointers
# /D_KERNEL_MODE etc: kernel + KMDF + ARM64 defines
# Arch + version macros exactly as the WDK's kernel build sets them for ARM64.
# Crucially: define _ARM64_ and STD_CALL only; do NOT also define _AMD64_ or
# bare ARM64/WIN32 (that makes ntddk.h/wdm.h compile BOTH the generic port-IO
# path and the ARM64 path, causing hundreds of redefinition errors). The ARM64
# cl.exe already predefines _M_ARM64. KMDF version macros select the WDF ABI.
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
Write-Host "== cl.exe =="
& cl.exe @clArgs
if ($LASTEXITCODE -ne 0) { throw "cl.exe failed ($LASTEXITCODE)" }

# --- Link ---------------------------------------------------------------------
# KMDF drivers: entry FxDriverEntry (from WdfDriverEntry.lib), NATIVE subsystem,
# link WdfDriverEntry.lib + WdfLdr.lib + kernel import libs.
# libcntpr.lib = kernel-mode minimal C runtime. It provides the ARM64 intrinsic
# support thunks (_InterlockedIncrement etc) and GS cookie helpers
# (__security_push_cookie/__security_pop_cookie) that Driver.obj and VhfKm.lib
# reference. It is the correct kernel CRT (NOT user-mode libcmt.lib).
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
    ('/PDB:' + (Join-Path $OutDir 'MmfVhfPtp.pdb')),
    ('/OUT:' + $sys),
    $obj
) + $libs
Write-Host "== link.exe =="
& link.exe @linkArgs
if ($LASTEXITCODE -ne 0) { throw "link.exe failed ($LASTEXITCODE)" }

Write-Host ("BUILD_OK " + $sys)
(Get-Item $sys) | Select-Object FullName,Length,LastWriteTime | Format-List
