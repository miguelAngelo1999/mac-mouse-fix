# Clean, idempotent uninstaller for the Mac Mouse Fix Virtual Precision
# Touchpad driver (Root\MmfVhfPtp / MmfVhfPtp.inf ONLY).
# NEVER touches Root\MmfVhfMouse or any unrelated HID/touchpad devices.
param(
    [string]$AppDir = $null,
    [switch]$Silent
)

$ErrorActionPreference = "Continue"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($AppDir)) {
    $AppDir = $scriptDir
}
$AppDir = $AppDir.TrimEnd('\', '/')
$logPath = Join-Path $env:TEMP "mmf_driver_uninstall.log"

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
    if (($env:PROCESSOR_ARCHITECTURE -like "*ARM64*") -or ($env:PROCESSOR_ARCHITEW6432 -like "*ARM64*")) {
        return "arm64"
    }
    return "x64"
}

Write-Log "=== Mac Mouse Fix Driver Uninstall started (AppDir=$AppDir) ==="

if (-not (Test-IsAdministrator)) {
    Write-Log "Not running as Administrator; skipping kernel driver removal."
    exit 0
}

# Remove any pending post-reboot RunOnce registration.
try {
    Remove-ItemProperty -Path "HKLM:\Software\Microsoft\Windows\CurrentVersion\RunOnce" -Name "MacMouseFixDriverSetup" -ErrorAction SilentlyContinue
} catch {}

$arch = Get-NativeArchFolder
$driverDir = Join-Path (Join-Path $AppDir "drivers") $arch
$devconCandidates = @(
    (Join-Path $driverDir "devcon.exe"),
    (Join-Path (Join-Path $AppDir "drivers") "devcon.exe"),
    (Join-Path $AppDir "devcon.exe")
)
$devconPath = $devconCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

# 1. Remove ONLY the Root\MmfVhfPtp device node (never Root\MmfVhfMouse).
if ($devconPath) {
    $existing = (& $devconPath findall "Root\MmfVhfPtp" 2>&1 | Out-String)
    if ($existing -match 'Root\\MmfVhfPtp') {
        Write-Log "Removing Root\MmfVhfPtp device node via devcon..."
        $rmOut = (& $devconPath remove "Root\MmfVhfPtp" 2>&1 | Out-String)
        Write-Log ("devcon remove exit=" + $LASTEXITCODE + " output=" + ($rmOut -replace '[\r\n]+', ' | '))
    } else {
        Write-Log "No Root\MmfVhfPtp device node present."
    }
} else {
    Write-Log "devcon.exe not found; using pnputil driver store cleanup only."
}

# 2. Remove ONLY OEM driver store entries whose Original Name is MmfVhfPtp.inf.
try {
    $enumOut = (& pnputil.exe /enum-drivers 2>&1 | Out-String)
    $blocks = $enumOut -split '(\r?\n){2,}'
    $oemInfs = @()
    foreach ($block in $blocks) {
        if ($block -match 'Original Name\s*:\s*mmfvhfptp\.inf\b') {
            if ($block -match 'Published Name\s*:\s*(oem\d+\.inf)') {
                $oemInfs += $Matches[1]
            }
        }
    }
    foreach ($oem in ($oemInfs | Select-Object -Unique)) {
        Write-Log "Deleting driver store package $oem (Original Name: mmfvhfptp.inf)..."
        $delOut = (& pnputil.exe /delete-driver $oem /uninstall /force 2>&1 | Out-String)
        Write-Log ("pnputil delete $oem exit=" + $LASTEXITCODE + " output=" + ($delOut -replace '[\r\n]+', ' | '))
    }
    if ($oemInfs.Count -eq 0) {
        Write-Log "No MmfVhfPtp.inf packages found in Driver Store."
    }
} catch {
    Write-Log ("Driver store enumeration warning: " + $_.Exception.Message)
}

# 3. If Mac Mouse Fix installed ROOT\USBIP_WIN2\UDE, remove ONLY that root
#    device instance and usbip2_ude.inf (NEVER touch physical USB hubs or usbip2_filter).
try {
    $mmfRegPath = "HKLM:\SOFTWARE\MacMouseFix"
    $usbipMarker = Get-ItemProperty -Path $mmfRegPath -Name "UsbipInstalledByMmf" -ErrorAction SilentlyContinue
    if ($usbipMarker -and ($usbipMarker.UsbipInstalledByMmf -eq 1)) {
        Write-Log "UsbipInstalledByMmf=1 detected; cleaning up ROOT\USBIP_WIN2\UDE and usbip2_ude.inf..."

        $usbipFinderSrc = @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class UsbipUdeFinder
{
    private const uint DIGCF_ALLCLASSES = 0x00000004;
    private const uint SPDRP_HARDWAREID = 0x00000001;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        byte[] propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInstanceIdW(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        StringBuilder deviceInstanceId,
        uint deviceInstanceIdSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    public static string[] FindRootInstanceIdsByHardwareId(string hwId)
    {
        List<string> matches = new List<string>();
        IntPtr devInfo = SetupDiGetClassDevsW(IntPtr.Zero, "ROOT", IntPtr.Zero, DIGCF_ALLCLASSES);
        if (devInfo == INVALID_HANDLE_VALUE || devInfo == IntPtr.Zero)
        {
            return matches.ToArray();
        }
        try
        {
            uint idx = 0;
            byte[] buf = new byte[2048];
            while (true)
            {
                SP_DEVINFO_DATA data = new SP_DEVINFO_DATA();
                data.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                if (!SetupDiEnumDeviceInfo(devInfo, idx, ref data))
                {
                    break;
                }
                idx++;
                uint regType;
                uint req;
                if (SetupDiGetDeviceRegistryPropertyW(devInfo, ref data, SPDRP_HARDWAREID, out regType, buf, (uint)buf.Length, out req))
                {
                    int len = (int)Math.Min(req, (uint)buf.Length);
                    string multi = Encoding.Unicode.GetString(buf, 0, len);
                    string[] ids = multi.Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
                    bool matched = false;
                    for (int i = 0; i < ids.Length; i++)
                    {
                        if (string.Equals(ids[i], hwId, StringComparison.OrdinalIgnoreCase))
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (matched)
                    {
                        StringBuilder idBuf = new StringBuilder(512);
                        uint idReq;
                        if (SetupDiGetDeviceInstanceIdW(devInfo, ref data, idBuf, (uint)idBuf.Capacity, out idReq))
                        {
                            matches.Add(idBuf.ToString());
                        }
                    }
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
        return matches.ToArray();
    }
}
"@
        try {
            Add-Type -TypeDefinition $usbipFinderSrc -Language CSharp | Out-Null
            $instIds = [UsbipUdeFinder]::FindRootInstanceIdsByHardwareId("ROOT\USBIP_WIN2\UDE")
            if ($instIds -and $instIds.Count -gt 0) {
                foreach ($instId in $instIds) {
                    Write-Log "Removing device instance $instId (HardwareID: ROOT\USBIP_WIN2\UDE)..."
                    $rmDevOut = (& pnputil.exe /remove-device $instId 2>&1 | Out-String)
                    Write-Log ("pnputil /remove-device exit=" + $LASTEXITCODE + " output=" + ($rmDevOut -replace '[\r\n]+', ' | '))
                }
            } else {
                Write-Log "No ROOT\USBIP_WIN2\UDE device instances found."
            }
        } catch {
            Write-Log ("WARNING: Failed enumerating/removing ROOT\USBIP_WIN2\UDE instance(s): " + $_.Exception.Message)
        }

        try {
            $enumUsbipOut = (& pnputil.exe /enum-drivers 2>&1 | Out-String)
            $usbipBlocks = $enumUsbipOut -split '(\r?\n){2,}'
            $usbipOems = @()
            foreach ($block in $usbipBlocks) {
                if ($block -match 'Original Name\s*:\s*usbip2_ude\.inf\b') {
                    if ($block -match 'Published Name\s*:\s*(oem\d+\.inf)') {
                        $usbipOems += $Matches[1]
                    }
                }
            }
            foreach ($oem in ($usbipOems | Select-Object -Unique)) {
                Write-Log "Deleting driver store package $oem (Original Name: usbip2_ude.inf)..."
                $delUsbipOut = (& pnputil.exe /delete-driver $oem /uninstall /force 2>&1 | Out-String)
                Write-Log ("pnputil delete $oem exit=" + $LASTEXITCODE + " output=" + ($delUsbipOut -replace '[\r\n]+', ' | '))
            }
            if ($usbipOems.Count -eq 0) {
                Write-Log "No usbip2_ude.inf packages found in Driver Store."
            }
        } catch {
            Write-Log ("WARNING: usbip2_ude.inf driver store cleanup warning: " + $_.Exception.Message)
        }

        try {
            Remove-ItemProperty -Path $mmfRegPath -Name "UsbipInstalledByMmf" -ErrorAction SilentlyContinue
            Write-Log "Removed HKLM:\SOFTWARE\MacMouseFix\UsbipInstalledByMmf value."
        } catch {
            Write-Log ("WARNING: Failed removing UsbipInstalledByMmf value: " + $_.Exception.Message)
        }
    } else {
        Write-Log "UsbipInstalledByMmf marker not set to 1; leaving any existing usbip2_ude installation untouched."
    }
} catch {
    Write-Log ("WARNING: USB/IP uninstall check failed: " + $_.Exception.Message)
}

Write-Log "=== Mac Mouse Fix Driver Uninstall finished ==="
exit 0
