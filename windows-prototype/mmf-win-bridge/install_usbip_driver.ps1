# Sanctioned, idempotent installer for the Microsoft-signed usbip-win2 virtual
# USB Host Controller (usbip2_ude.inf / ROOT\USBIP_WIN2\UDE).
#
# IMPORTANT SAFETY CONSTRAINTS:
# - Installs ONLY usbip2_ude.{inf,sys,cat}.
# - NEVER installs usbip2_filter.sys.
# - NEVER restarts USB 3 root hubs or physical USB controllers.
#
# Exit codes:
#   0  - Success (driver staged and ROOT\USBIP_WIN2\UDE node ready)
#   5  - Not running with Administrator privileges
#   6  - Required usbip2_ude package files missing
#   13 - pnputil or SetupAPI/NewDev installation failed
param(
    [string]$AppDir = $null,
    [string]$InfPath = $null,
    [switch]$Silent
)

$ErrorActionPreference = "Stop"

$scriptPath = $MyInvocation.MyCommand.Path
$scriptDir = Split-Path -Parent $scriptPath
if ([string]::IsNullOrWhiteSpace($AppDir)) {
    $AppDir = $scriptDir
}
$AppDir = $AppDir.TrimEnd('\', '/')
$logPath = Join-Path $env:TEMP "mmf_usbip_driver_install.log"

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

Write-Log "=== Mac Mouse Fix USB/IP UDE Driver Setup started (AppDir=$AppDir, Silent=$Silent) ==="

if (-not (Test-IsAdministrator)) {
    Write-Log "ERROR: Administrator privileges are required to install usbip2_ude."
    exit 5
}

$arch = Get-NativeArchFolder
$usbipDir = Join-Path (Join-Path (Join-Path $AppDir "drivers") $arch) "usbip"
if ([string]::IsNullOrWhiteSpace($InfPath)) {
    $InfPath = Join-Path $usbipDir "usbip2_ude.inf"
}
$driverDir = Split-Path -Parent $InfPath
$sysPath = Join-Path $driverDir "usbip2_ude.sys"
$catPath = Join-Path $driverDir "usbip2_ude.cat"

Write-Log "Detected native architecture: $arch (driverDir=$driverDir, inf=$InfPath)"

if (-not ((Test-Path $InfPath) -and (Test-Path $sysPath) -and (Test-Path $catPath))) {
    Write-Log "ERROR: Required usbip2_ude files missing under $driverDir (need usbip2_ude.inf, usbip2_ude.sys, usbip2_ude.cat)."
    exit 6
}

# Stage driver package into the Windows Driver Store without touching usbip2_filter.sys.
Write-Log "Running pnputil /add-driver $InfPath /install ..."
$pnpOut = (& pnputil.exe /add-driver $InfPath /install 2>&1 | Out-String)
$pnpCode = $LASTEXITCODE
Write-Log ("pnputil exit=" + $pnpCode + " output=" + ($pnpOut -replace '[\r\n]+', ' | '))
if (($pnpCode -ne 0) -and ($pnpCode -ne 259) -and ($pnpCode -ne 3010)) {
    Write-Log "ERROR: pnputil /add-driver failed with exit code $pnpCode."
    exit 13
}

# Register or update the root-enumerated ROOT\USBIP_WIN2\UDE device node in place
# via SetupAPI + NewDev (no devcon dependency, no USB root hub restarts).
$nativeSrc = @"
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class UsbipUdeInstaller
{
    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_ALLCLASSES = 0x00000004;
    private const uint SPDRP_HARDWAREID = 0x00000001;
    private const uint DICD_GENERATE_ID = 0x00000001;
    private const uint DIF_REGISTERDEVICE = 0x00000019;
    private const uint INSTALLFLAG_FORCE = 0x00000001;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
    private static readonly Guid GUID_DEVCLASS_USB = new Guid("36fc9e60-c465-11cf-8056-444553540000");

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
    private static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid classGuid, IntPtr hwndParent);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiCreateDeviceInfoW(
        IntPtr deviceInfoSet,
        string deviceName,
        ref Guid classGuid,
        string deviceDescription,
        IntPtr hwndParent,
        uint creationFlags,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiSetDeviceRegistryPropertyW(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        uint property,
        byte[] propertyBuffer,
        uint propertyBufferSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(
        uint installFunction,
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool UpdateDriverForPlugAndPlayDevicesW(
        IntPtr hwndParent,
        string hardwareId,
        string fullInfPath,
        uint installFlags,
        out bool rebootRequired);

    private static bool NodeExists(string hwId)
    {
        IntPtr devInfo = SetupDiGetClassDevsW(IntPtr.Zero, "ROOT", IntPtr.Zero, DIGCF_ALLCLASSES | DIGCF_PRESENT);
        if (devInfo == INVALID_HANDLE_VALUE || devInfo == IntPtr.Zero)
        {
            return false;
        }
        try
        {
            uint idx = 0;
            byte[] buf = new byte[1024];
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
                    string multi = Encoding.Unicode.GetString(buf, 0, (int)Math.Min(req, (uint)buf.Length));
                    string[] ids = multi.Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < ids.Length; i++)
                    {
                        if (string.Equals(ids[i], hwId, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
        return false;
    }

    public static string Install(string infPath, string hwId)
    {
        Guid usbClass = GUID_DEVCLASS_USB;
        bool existed = NodeExists(hwId);
        if (!existed)
        {
            IntPtr list = SetupDiCreateDeviceInfoList(ref usbClass, IntPtr.Zero);
            if (list == INVALID_HANDLE_VALUE || list == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCreateDeviceInfoList failed");
            }
            try
            {
                SP_DEVINFO_DATA devData = new SP_DEVINFO_DATA();
                devData.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                if (!SetupDiCreateDeviceInfoW(list, "USBIP_WIN2_UDE", ref usbClass, null, IntPtr.Zero, DICD_GENERATE_ID, ref devData))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCreateDeviceInfoW failed");
                }
                byte[] hwBytes = Encoding.Unicode.GetBytes(hwId + "\0\0");
                if (!SetupDiSetDeviceRegistryPropertyW(list, ref devData, SPDRP_HARDWAREID, hwBytes, (uint)hwBytes.Length))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiSetDeviceRegistryPropertyW(SPDRP_HARDWAREID) failed");
                }
                if (!SetupDiCallClassInstaller(DIF_REGISTERDEVICE, list, ref devData))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCallClassInstaller(DIF_REGISTERDEVICE) failed");
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(list);
            }
        }

        bool rebootRequired;
        if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hwId, infPath, INSTALLFLAG_FORCE, out rebootRequired))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateDriverForPlugAndPlayDevicesW failed");
        }
        return "existed=" + existed + " rebootRequired=" + rebootRequired;
    }
}
"@

try {
    Add-Type -TypeDefinition $nativeSrc -Language CSharp | Out-Null
    $result = [UsbipUdeInstaller]::Install($InfPath, "ROOT\USBIP_WIN2\UDE")
    Write-Log "SetupAPI/NewDev install succeeded: $result"
    if ($result -match 'existed=False') {
        try {
            $mmfRegPath = "HKLM:\SOFTWARE\MacMouseFix"
            if (-not (Test-Path $mmfRegPath)) {
                New-Item -Path $mmfRegPath -Force | Out-Null
            }
            New-ItemProperty -Path $mmfRegPath -Name "UsbipInstalledByMmf" -Value 1 -PropertyType DWord -Force | Out-Null
            Write-Log "Recorded HKLM:\SOFTWARE\MacMouseFix\UsbipInstalledByMmf = 1"
        } catch {
            Write-Log ("WARNING: Failed to record UsbipInstalledByMmf marker: " + $_.Exception.Message)
        }
    }
} catch {
    Write-Log ("ERROR: " + $_.Exception.Message)
    exit 13
}

Write-Log "=== Mac Mouse Fix USB/IP UDE Driver Setup completed successfully ==="
exit 0
