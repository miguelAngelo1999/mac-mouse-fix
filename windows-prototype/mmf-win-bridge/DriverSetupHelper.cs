using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace MmfWinBridge
{
    public enum DriverSetupRecommendation
    {
        Ready = 0,
        InstallDriverNow = 1,
        EnableTestModeAndReboot = 2,
        DisableSecureBootGuide = 3,
        DriverFilesMissing = 4
    }

    public sealed class DriverSetupStatus
    {
        public bool PtpConnected;
        public bool PtpDevicePresent;
        public bool TestSigningEnabled;
        public bool SecureBootEnabled;
        public bool IsAdmin;
        public bool IsArm64;
        public string InstallScope;
        public bool DriverFilesPresent;
        public string DriverDir;
        public string CertFilePath;
        public string ActiveBackend;
        public bool SyntheticSupported;
        public int SyntheticProbeError;
        public bool UsbipDriverAvailable;
        public string UsbipDevicePath;
        public int UsbipProbeError;
        public bool UsbipFilesPresent;
        public string UsbipInfPath;
        public DriverSetupRecommendation Recommendation;
        public string SummaryText;
        public string DetailText;

        public DriverSetupStatus()
        {
            InstallScope = "per-user";
            DriverDir = "";
            CertFilePath = "";
            ActiveBackend = "";
            UsbipDevicePath = "";
            UsbipInfPath = "";
            SummaryText = "";
            DetailText = "";
        }

        public DriverSetupStatus Clone()
        {
            DriverSetupStatus copy = new DriverSetupStatus();
            copy.PtpConnected = this.PtpConnected;
            copy.PtpDevicePresent = this.PtpDevicePresent;
            copy.TestSigningEnabled = this.TestSigningEnabled;
            copy.SecureBootEnabled = this.SecureBootEnabled;
            copy.IsAdmin = this.IsAdmin;
            copy.IsArm64 = this.IsArm64;
            copy.InstallScope = this.InstallScope;
            copy.DriverFilesPresent = this.DriverFilesPresent;
            copy.DriverDir = this.DriverDir;
            copy.CertFilePath = this.CertFilePath;
            copy.ActiveBackend = this.ActiveBackend;
            copy.SyntheticSupported = this.SyntheticSupported;
            copy.SyntheticProbeError = this.SyntheticProbeError;
            copy.UsbipDriverAvailable = this.UsbipDriverAvailable;
            copy.UsbipDevicePath = this.UsbipDevicePath;
            copy.UsbipProbeError = this.UsbipProbeError;
            copy.UsbipFilesPresent = this.UsbipFilesPresent;
            copy.UsbipInfPath = this.UsbipInfPath;
            copy.Recommendation = this.Recommendation;
            copy.SummaryText = this.SummaryText;
            copy.DetailText = this.DetailText;
            return copy;
        }

        public Dictionary<string, object> ToDictionary()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["ptpConnected"] = this.PtpConnected;
            d["ptpDevicePresent"] = this.PtpDevicePresent;
            d["testSigningEnabled"] = this.TestSigningEnabled;
            d["secureBootEnabled"] = this.SecureBootEnabled;
            d["isAdmin"] = this.IsAdmin;
            d["isArm64"] = this.IsArm64;
            d["installScope"] = this.InstallScope ?? "per-user";
            d["driverFilesPresent"] = this.DriverFilesPresent;
            d["driverDir"] = this.DriverDir ?? "";
            d["certFilePath"] = this.CertFilePath ?? "";
            d["activeBackend"] = this.ActiveBackend ?? "";
            d["syntheticSupported"] = this.SyntheticSupported;
            d["syntheticProbeError"] = this.SyntheticProbeError;
            d["usbipDriverAvailable"] = this.UsbipDriverAvailable;
            d["usbipDevicePath"] = this.UsbipDevicePath ?? "";
            d["usbipProbeError"] = this.UsbipProbeError;
            d["usbipFilesPresent"] = this.UsbipFilesPresent;
            d["usbipInfPath"] = this.UsbipInfPath ?? "";
            d["recommendation"] = this.Recommendation.ToString();
            d["recommendationCode"] = (int)this.Recommendation;
            d["summaryText"] = this.SummaryText ?? "";
            d["detailText"] = this.DetailText ?? "";
            return d;
        }
    }

    /// <summary>
    /// Probes Windows Precision Touchpad driver readiness (MmfVhfPtp) and invokes
    /// sanctioned UAC-elevated setup flows via install_driver.ps1. Never attempts
    /// to bypass Windows KMCS or UEFI Secure Boot.
    /// Pure C# 5.0 / .NET Framework 4.8.
    /// </summary>
    public static class DriverSetupHelper
    {
        public const string DriverInfName = "MmfVhfPtp.inf";
        public const string DriverSysName = "MmfVhfPtp.sys";
        public const string DriverCatName = "MmfVhfPtp.cat";
        public const string TestCertFileName = "MacMouseFixTestDriver.cer";
        public const string TestCertSubjectToken = "MacMouseFixTestDriver";
        public const string HardwareIdToken = @"Root\MmfVhfPtp";
        public const string InstallScriptName = "install_driver.ps1";

        public const string UsbipInfName = "usbip2_ude.inf";
        public const string UsbipSysName = "usbip2_ude.sys";
        public const string UsbipCatName = "usbip2_ude.cat";
        public const string UsbipHardwareId = @"ROOT\USBIP_WIN2\UDE";
        public const string InstallUsbipScriptName = "install_usbip_driver.ps1";

        private const ushort ImageFileMachineArm64 = 0xAA64;
        private const int ErrorCancelled = 1223;
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_ALLCLASSES = 0x00000004;
        private const uint SPDRP_HARDWAREID = 0x00000001;
        private const uint DICD_GENERATE_ID = 0x00000001;
        private const uint DIF_REGISTERDEVICE = 0x00000019;
        private const uint INSTALLFLAG_FORCE = 0x00000001;
        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);
        private static readonly Guid GuidDevClassUsb = new Guid("36fc9e60-c465-11cf-8056-444553540000");

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool IsWow64Process2(IntPtr hProcess, out ushort processMachine, out ushort nativeMachine);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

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

        public static DriverSetupRecommendation EvaluateRecommendation(
            bool ptpConnected,
            bool driverFilesPresent,
            bool testSigningEnabled,
            bool secureBootEnabled,
            bool whqlSigned)
        {
            if (ptpConnected)
            {
                return DriverSetupRecommendation.Ready;
            }
            if (!driverFilesPresent)
            {
                return DriverSetupRecommendation.DriverFilesMissing;
            }
            if (testSigningEnabled || whqlSigned)
            {
                return DriverSetupRecommendation.InstallDriverNow;
            }
            if (!secureBootEnabled)
            {
                return DriverSetupRecommendation.EnableTestModeAndReboot;
            }
            return DriverSetupRecommendation.DisableSecureBootGuide;
        }

        public static DriverSetupStatus Probe(bool ptpConnected, string appDir)
        {
            return Probe(ptpConnected, appDir, "");
        }

        public static DriverSetupStatus Probe(bool ptpConnected, string appDir, string activeBackend)
        {
            string resolvedAppDir = ResolveAppDir(appDir);
            DriverSetupStatus st = new DriverSetupStatus();
            st.PtpConnected = ptpConnected;
            st.IsAdmin = DetectIsAdministrator();
            st.IsArm64 = DetectIsArm64Host();
            st.TestSigningEnabled = DetectTestSigningEnabled();
            st.SecureBootEnabled = DetectSecureBootEnabled();
            st.PtpDevicePresent = ptpConnected || DetectPtpDevicePresentInRegistry();
            st.InstallScope = DetectInstallScope(resolvedAppDir);

            // Probe all 3 Precision Touchpad backends without mutating system state.
            int synthErr = 0;
            bool synthOk = false;
            try
            {
                synthOk = SyntheticPtpClient.IsSupportedOnCurrentOs(out synthErr);
            }
            catch (Exception)
            {
                synthOk = false;
                synthErr = -1;
            }
            st.SyntheticSupported = synthOk;
            st.SyntheticProbeError = synthErr;

            string usbipPath = "";
            int usbipErr = 0;
            bool usbipAvail = false;
            try
            {
                usbipAvail = UsbipVhciClient.IsDriverAvailable(out usbipPath, out usbipErr);
            }
            catch (Exception)
            {
                usbipAvail = false;
                usbipPath = "";
                usbipErr = -1;
            }
            st.UsbipDriverAvailable = usbipAvail;
            st.UsbipDevicePath = usbipPath ?? "";
            st.UsbipProbeError = usbipErr;

            if (!string.IsNullOrEmpty(activeBackend))
            {
                st.ActiveBackend = activeBackend;
            }
            else if (ptpConnected)
            {
                st.ActiveBackend = "MmfVhfPtp";
            }
            else
            {
                st.ActiveBackend = "SmoothWheel";
            }

            string archSub = st.IsArm64 ? "arm64" : "x64";
            string driverDir = Path.Combine(Path.Combine(resolvedAppDir, "drivers"), archSub);
            st.DriverDir = driverDir;

            string infPath = Path.Combine(driverDir, DriverInfName);
            string sysPath = Path.Combine(driverDir, DriverSysName);
            string catPath = Path.Combine(driverDir, DriverCatName);
            string scriptPath = Path.Combine(resolvedAppDir, InstallScriptName);

            string usbipDir = Path.Combine(driverDir, "usbip");
            string usbipInf = Path.Combine(usbipDir, UsbipInfName);
            string usbipSys = Path.Combine(usbipDir, UsbipSysName);
            string usbipCat = Path.Combine(usbipDir, UsbipCatName);
            string usbipScript = Path.Combine(resolvedAppDir, InstallUsbipScriptName);
            st.UsbipInfPath = usbipInf;
            st.UsbipFilesPresent = File.Exists(usbipInf)
                && File.Exists(usbipSys)
                && File.Exists(usbipCat)
                && File.Exists(usbipScript);

            string certInArch = Path.Combine(driverDir, TestCertFileName);
            string certInRoot = Path.Combine(Path.Combine(resolvedAppDir, "drivers"), TestCertFileName);
            if (File.Exists(certInArch))
            {
                st.CertFilePath = certInArch;
            }
            else if (File.Exists(certInRoot))
            {
                st.CertFilePath = certInRoot;
            }
            else
            {
                st.CertFilePath = "";
            }

            st.DriverFilesPresent = File.Exists(infPath)
                && File.Exists(sysPath)
                && File.Exists(catPath)
                && File.Exists(scriptPath);

            bool whqlSigned = st.DriverFilesPresent && IsCatalogProductionSigned(catPath);
            string archLabel = st.IsArm64 ? "ARM64" : "x64";

            st.Recommendation = EvaluateRecommendation(
                st.PtpConnected,
                st.DriverFilesPresent,
                st.TestSigningEnabled,
                st.SecureBootEnabled,
                whqlSigned);

            switch (st.Recommendation)
            {
                case DriverSetupRecommendation.Ready:
                    if (string.Equals(st.ActiveBackend, "SyntheticTouchpad", StringComparison.OrdinalIgnoreCase))
                    {
                        st.SummaryText = "Zero-Driver Trackpad Active (Win11 Native)";
                        st.DetailText = "Windows 11 Synthetic Precision Touchpad API is active. Zero-Test-Mode active (works with Secure Boot ON & Test Mode OFF).";
                    }
                    else if (string.Equals(st.ActiveBackend, "usbip-win2", StringComparison.OrdinalIgnoreCase))
                    {
                        st.SummaryText = "USB/IP Signed Trackpad Active (Zero-Test-Mode)";
                        st.DetailText = "The Microsoft-signed usbip-win2 virtual USB Precision Touchpad backend is active. Zero-Test-Mode active (works with Secure Boot ON & Test Mode OFF).";
                    }
                    else
                    {
                        st.SummaryText = "1:1 Trackpad Driver Ready";
                        st.DetailText = "The Mac Mouse Fix Virtual Precision Touchpad driver (MmfVhfPtp) is active and delivering native 1:1 smooth scrolling and trackpad gestures.";
                    }
                    break;
                case DriverSetupRecommendation.DriverFilesMissing:
                    st.SummaryText = "Driver Files Missing (SmoothWheel Fallback Active)";
                    st.DetailText = "The " + archLabel + " driver package (" + DriverInfName + " / " + DriverSysName + " / " + DriverCatName + " and " + InstallScriptName + ") was not found in the application folder. Reinstall Mac Mouse Fix or continue using SmoothWheel mode.";
                    break;
                case DriverSetupRecommendation.InstallDriverNow:
                    st.SummaryText = "Ready to Install 1:1 Trackpad Driver";
                    if (whqlSigned)
                    {
                        st.DetailText = "A production-signed driver package is bundled for " + archLabel + ". Click Install Driver to register the Virtual Precision Touchpad (UAC administrator prompt required).";
                    }
                    else
                    {
                        st.DetailText = "Windows Test Mode is active. Click Install Driver to trust the test certificate and install the Virtual Precision Touchpad driver (UAC administrator prompt required).";
                    }
                    break;
                case DriverSetupRecommendation.EnableTestModeAndReboot:
                    st.SummaryText = "Enable Windows Test Mode to Install Trackpad Driver";
                    st.DetailText = "Secure Boot is OFF. You can enable Windows Test Mode (bcdedit /set testsigning on) and schedule automatic driver setup on the next restart, or stay on SmoothWheel mode without a kernel driver.";
                    break;
                default:
                    st.SummaryText = "Secure Boot Active (SmoothWheel Fallback Active)";
                    st.DetailText = "SmoothWheel mode works immediately without a kernel driver. Because this test-signed driver requires Windows Test Mode, first disable Secure Boot in your UEFI/BIOS firmware settings, reboot into Windows, and return here to enable Test Mode and install the driver.";
                    break;
            }

            if (!st.PtpConnected)
            {
                if (st.SyntheticSupported)
                {
                    st.DetailText = st.DetailText + " Windows 11 Zero-Driver Trackpad API is supported on this OS; set Trackpad Engine to Auto or Win11 Zero-Driver and restart the bridge.";
                }
                else if (st.UsbipDriverAvailable)
                {
                    st.DetailText = st.DetailText + " Signed usbip-win2 driver is installed; set Trackpad Engine to Auto or Signed USB/IP and restart the bridge.";
                }
                else if (st.UsbipFilesPresent)
                {
                    st.DetailText = st.DetailText + " A Microsoft-signed usbip-win2 package is bundled and can be installed with Secure Boot ON.";
                }
            }

            return st;
        }

        public static bool LaunchInstallUsbipDriverElevated(string appDir, out string error)
        {
            Process proc;
            bool ok = LaunchInstallUsbipDriverElevated(appDir, out proc, out error);
            using (proc)
            {
                return ok;
            }
        }

        public static bool LaunchInstallUsbipDriverElevated(string appDir, out Process launchedProcess, out string error)
        {
            launchedProcess = null;
            error = "";
            string resolvedAppDir = ResolveAppDir(appDir);
            string scriptPath = Path.Combine(resolvedAppDir, InstallUsbipScriptName);
            if (!File.Exists(scriptPath))
            {
                error = "USB/IP UDE installer script not found: " + scriptPath;
                return false;
            }

            string args = string.Format(
                "-NoProfile -ExecutionPolicy Bypass -File \"{0}\" -AppDir \"{1}\"",
                EscapePowerShellArg(scriptPath),
                EscapePowerShellArg(resolvedAppDir));

            return LaunchElevatedPowerShell(args, resolvedAppDir, out launchedProcess, out error);
        }

        /// <summary>
        /// Installs ONLY the Microsoft-signed usbip2_ude.inf driver for ROOT\USBIP_WIN2\UDE
        /// (never installs usbip2_filter.sys and never restarts USB 3 root hubs).
        /// Caller must hold Administrator privileges.
        /// </summary>
        public static bool InstallUsbipDriverInProcess(string infPath, out int win32Error, out string message)
        {
            win32Error = 0;
            message = "";
            if (!DetectIsAdministrator())
            {
                win32Error = 5;
                message = "Administrator privileges are required to install usbip2_ude.inf.";
                return false;
            }
            if (string.IsNullOrEmpty(infPath) || !File.Exists(infPath))
            {
                win32Error = 2;
                message = "usbip2_ude.inf not found: " + (infPath ?? "");
                return false;
            }

            Guid usbClass = GuidDevClassUsb;
            bool existed = RootDeviceHardwareIdExists(UsbipHardwareId);
            if (!existed)
            {
                IntPtr list = SetupDiCreateDeviceInfoList(ref usbClass, IntPtr.Zero);
                if (list == InvalidHandleValue || list == IntPtr.Zero)
                {
                    win32Error = Marshal.GetLastWin32Error();
                    message = "SetupDiCreateDeviceInfoList failed (Win32 " + win32Error + ").";
                    return false;
                }
                try
                {
                    SP_DEVINFO_DATA devData = new SP_DEVINFO_DATA();
                    devData.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    if (!SetupDiCreateDeviceInfoW(list, "USBIP_WIN2_UDE", ref usbClass, null, IntPtr.Zero, DICD_GENERATE_ID, ref devData))
                    {
                        win32Error = Marshal.GetLastWin32Error();
                        message = "SetupDiCreateDeviceInfoW failed (Win32 " + win32Error + ").";
                        return false;
                    }
                    byte[] hwBytes = Encoding.Unicode.GetBytes(UsbipHardwareId + "\0\0");
                    if (!SetupDiSetDeviceRegistryPropertyW(list, ref devData, SPDRP_HARDWAREID, hwBytes, (uint)hwBytes.Length))
                    {
                        win32Error = Marshal.GetLastWin32Error();
                        message = "SetupDiSetDeviceRegistryPropertyW(SPDRP_HARDWAREID) failed (Win32 " + win32Error + ").";
                        return false;
                    }
                    if (!SetupDiCallClassInstaller(DIF_REGISTERDEVICE, list, ref devData))
                    {
                        win32Error = Marshal.GetLastWin32Error();
                        message = "SetupDiCallClassInstaller(DIF_REGISTERDEVICE) failed (Win32 " + win32Error + ").";
                        return false;
                    }
                }
                finally
                {
                    SetupDiDestroyDeviceInfoList(list);
                }
            }

            bool rebootRequired;
            if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, UsbipHardwareId, infPath, INSTALLFLAG_FORCE, out rebootRequired))
            {
                win32Error = Marshal.GetLastWin32Error();
                message = "UpdateDriverForPlugAndPlayDevicesW failed (Win32 " + win32Error + ").";
                return false;
            }
            message = "usbip2_ude installed (existed=" + existed + ", rebootRequired=" + rebootRequired + ").";
            return true;
        }

        private static bool RootDeviceHardwareIdExists(string hwId)
        {
            IntPtr devInfo = SetupDiGetClassDevsW(IntPtr.Zero, "ROOT", IntPtr.Zero, DIGCF_ALLCLASSES | DIGCF_PRESENT);
            if (devInfo == InvalidHandleValue || devInfo == IntPtr.Zero)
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
                        int byteLen = (int)Math.Min(req, (uint)buf.Length);
                        string multi = Encoding.Unicode.GetString(buf, 0, byteLen);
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

        public static bool LaunchInstallDriverElevated(string appDir, out string error)
        {
            Process proc;
            bool ok = LaunchInstallDriverElevated(appDir, out proc, out error);
            using (proc)
            {
                return ok;
            }
        }

        public static bool LaunchInstallDriverElevated(string appDir, out Process launchedProcess, out string error)
        {
            launchedProcess = null;
            error = "";
            string resolvedAppDir = ResolveAppDir(appDir);
            string scriptPath = Path.Combine(resolvedAppDir, InstallScriptName);
            if (!File.Exists(scriptPath))
            {
                error = "Driver installer script not found: " + scriptPath;
                return false;
            }

            string args = string.Format(
                "-NoProfile -ExecutionPolicy Bypass -File \"{0}\" -AppDir \"{1}\"",
                EscapePowerShellArg(scriptPath),
                EscapePowerShellArg(resolvedAppDir));

            return LaunchElevatedPowerShell(args, resolvedAppDir, out launchedProcess, out error);
        }

        public static bool LaunchEnableTestModeAndScheduleInstallElevated(string appDir, bool rebootAfter, out string error)
        {
            Process proc;
            bool ok = LaunchEnableTestModeAndScheduleInstallElevated(appDir, rebootAfter, out proc, out error);
            using (proc)
            {
                return ok;
            }
        }

        public static bool LaunchEnableTestModeAndScheduleInstallElevated(string appDir, bool rebootAfter, out Process launchedProcess, out string error)
        {
            launchedProcess = null;
            error = "";
            string resolvedAppDir = ResolveAppDir(appDir);
            string scriptPath = Path.Combine(resolvedAppDir, InstallScriptName);
            if (!File.Exists(scriptPath))
            {
                error = "Driver installer script not found: " + scriptPath;
                return false;
            }

            string args = string.Format(
                "-NoProfile -ExecutionPolicy Bypass -File \"{0}\" -AppDir \"{1}\" -EnableTestMode{2}",
                EscapePowerShellArg(scriptPath),
                EscapePowerShellArg(resolvedAppDir),
                rebootAfter ? " -Reboot" : "");

            return LaunchElevatedPowerShell(args, resolvedAppDir, out launchedProcess, out error);
        }

        public static bool DetectIsAdministrator()
        {
            try
            {
                WindowsIdentity identity = WindowsIdentity.GetCurrent();
                if (identity == null)
                {
                    return false;
                }
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool DetectIsArm64Host()
        {
            // MmfWinBridge.exe runs as /platform:x64 (emulated on Windows 11 ARM64),
            // so IsWow64Process2 is the authoritative native machine check.
            try
            {
                ushort procMachine;
                ushort nativeMachine;
                if (IsWow64Process2(GetCurrentProcess(), out procMachine, out nativeMachine))
                {
                    return nativeMachine == ImageFileMachineArm64;
                }
            }
            catch (EntryPointNotFoundException)
            {
                // Pre-Win10 1709 fallback below.
            }
            catch (Exception)
            {
            }

            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey envKey = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", false))
                {
                    if (envKey != null)
                    {
                        object val = envKey.GetValue("PROCESSOR_ARCHITECTURE");
                        if (val != null && string.Equals(val.ToString().Trim(), "ARM64", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }
            catch (Exception)
            {
            }

            string envArch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
            if (!string.IsNullOrEmpty(envArch) && envArch.IndexOf("ARM64", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            string envW6432 = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432");
            if (!string.IsNullOrEmpty(envW6432) && envW6432.IndexOf("ARM64", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return false;
        }

        public static bool DetectTestSigningEnabled()
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey ctrlKey = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control", false))
                {
                    if (ctrlKey != null)
                    {
                        object val = ctrlKey.GetValue("SystemStartOptions");
                        if (val != null)
                        {
                            string opts = val.ToString();
                            string[] tokens = opts.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                            for (int i = 0; i < tokens.Length; i++)
                            {
                                if (string.Equals(tokens[i], "TESTSIGNING", StringComparison.OrdinalIgnoreCase))
                                {
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        public static bool DetectSecureBootEnabled()
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey sbKey = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", false))
                {
                    if (sbKey != null)
                    {
                        object val = sbKey.GetValue("UEFISecureBootEnabled");
                        if (val is int)
                        {
                            return ((int)val) == 1;
                        }
                        if (val != null)
                        {
                            int parsed;
                            if (int.TryParse(val.ToString(), out parsed))
                            {
                                return parsed == 1;
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        public static string DetectInstallScope(string appDir)
        {
            string norm = NormalizePathLower(appDir);
            if (string.IsNullOrEmpty(norm))
            {
                return "per-user";
            }

            string pf = NormalizePathLower(Environment.GetEnvironmentVariable("ProgramFiles"));
            string pf86 = NormalizePathLower(Environment.GetEnvironmentVariable("ProgramFiles(x86)"));

            if (norm.IndexOf(@"\program files\", StringComparison.Ordinal) >= 0
                || norm.EndsWith(@"\program files", StringComparison.Ordinal)
                || norm.IndexOf(@"\program files (x86)\", StringComparison.Ordinal) >= 0
                || norm.EndsWith(@"\program files (x86)", StringComparison.Ordinal)
                || (!string.IsNullOrEmpty(pf) && (norm == pf || norm.StartsWith(pf + @"\", StringComparison.Ordinal)))
                || (!string.IsNullOrEmpty(pf86) && (norm == pf86 || norm.StartsWith(pf86 + @"\", StringComparison.Ordinal))))
            {
                return "all-users";
            }
            return "per-user";
        }

        private static bool DetectPtpDevicePresentInRegistry()
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey hidClassKey = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\ROOT\HIDCLASS", false))
                {
                    if (hidClassKey == null)
                    {
                        return false;
                    }
                    string[] subNames = hidClassKey.GetSubKeyNames();
                    for (int i = 0; i < subNames.Length; i++)
                    {
                        using (RegistryKey devKey = hidClassKey.OpenSubKey(subNames[i], false))
                        {
                            if (devKey == null)
                            {
                                continue;
                            }
                            object hwObj = devKey.GetValue("HardwareID");
                            string[] hwIds = hwObj as string[];
                            if (hwIds != null)
                            {
                                for (int j = 0; j < hwIds.Length; j++)
                                {
                                    if (!string.IsNullOrEmpty(hwIds[j])
                                        && hwIds[j].IndexOf(HardwareIdToken, StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        return true;
                                    }
                                }
                            }
                            else if (hwObj is string)
                            {
                                string s = (string)hwObj;
                                if (s.IndexOf(HardwareIdToken, StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        private static bool IsCatalogProductionSigned(string catPath)
        {
            if (string.IsNullOrEmpty(catPath) || !File.Exists(catPath))
            {
                return false;
            }
            try
            {
                using (X509Certificate baseCert = X509Certificate.CreateFromSignedFile(catPath))
                {
                    if (baseCert == null)
                    {
                        return false;
                    }
                    using (X509Certificate2 cert2 = new X509Certificate2(baseCert))
                    {
                        string subject = cert2.Subject ?? "";
                        string issuer = cert2.Issuer ?? "";
                        if (subject.IndexOf(TestCertSubjectToken, StringComparison.OrdinalIgnoreCase) >= 0
                            || issuer.IndexOf(TestCertSubjectToken, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return false;
                        }
                        if (string.Equals(subject, issuer, StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                        // Production WHQL/Microsoft-attested catalog must carry a Microsoft signer chain.
                        bool hasMicrosoftIssuer = issuer.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!hasMicrosoftIssuer)
                        {
                            return false;
                        }
                        using (X509Chain chain = new X509Chain())
                        {
                            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                            return chain.Build(cert2);
                        }
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool LaunchElevatedPowerShell(string arguments, string workingDir, out Process launchedProcess, out string error)
        {
            launchedProcess = null;
            error = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = arguments;
                psi.WorkingDirectory = workingDir;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Normal;

                Process proc = Process.Start(psi);
                if (proc == null)
                {
                    error = "Failed to start elevated PowerShell process.";
                    return false;
                }
                launchedProcess = proc;
                return true;
            }
            catch (Win32Exception wex)
            {
                if (wex.NativeErrorCode == ErrorCancelled)
                {
                    error = "Administrator elevation was cancelled by the user.";
                }
                else
                {
                    error = "Failed to launch driver installer (Win32 " + wex.NativeErrorCode + "): " + wex.Message;
                }
                return false;
            }
            catch (Exception ex)
            {
                error = "Failed to launch driver installer: " + ex.Message;
                return false;
            }
        }

        private static string ResolveAppDir(string appDir)
        {
            string dir = appDir;
            if (string.IsNullOrEmpty(dir))
            {
                dir = AppDomain.CurrentDomain.BaseDirectory;
            }
            if (string.IsNullOrEmpty(dir))
            {
                return "";
            }
            return dir.TrimEnd('\\', '/');
        }

        private static string NormalizePathLower(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return "";
            }
            string s = raw.Trim().Replace('/', '\\').ToLowerInvariant();
            while (s.Length > 3 && s.EndsWith("\\", StringComparison.Ordinal))
            {
                s = s.Substring(0, s.Length - 1);
            }
            return s;
        }

        private static string EscapePowerShellArg(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "";
            }
            return value.Replace("\"", "\\\"");
        }
    }
}
