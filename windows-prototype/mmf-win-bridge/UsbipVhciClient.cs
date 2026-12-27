using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MmfWinBridge
{
    /// <summary>
    /// Direct DeviceIoControl client for usbip-win2's usbip2_ude.sys VHCI driver.
    /// Avoids spawning usbip.exe and probes multi-ABI struct layouts across
    /// 0.9.8.1, 0.9.8.0, and 0.9.7.x (including 0.9.7.8 fallback).
    /// Pure C# 5.0 compatible.
    /// </summary>
    public sealed class UsbipVhciClient : IDisposable
    {
        public static readonly Guid GuidDevInterfaceUsbipVhci =
            new Guid("B4030C06-DC5F-4FCC-87EB-E5515A0935C0");

        public const uint IOCTL_PLUGOUT_HARDWARE = 0x0022E004;
        public const uint IOCTL_GET_IMPORTED_DEVICES = 0x0022E008;
        public const uint IOCTL_STOP_ATTACH_ATTEMPTS = 0x0022E014;
        public const uint IOCTL_PLUGIN_HARDWARE_ONCE = 0x0022E018;

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;

        private const int CR_SUCCESS = 0;
        private const uint CM_GET_DEVICE_INTERFACE_LIST_PRESENT = 0;

        private const int BusIdSize = 32;
        private const int ServiceSize = 32;
        private const int HostSize = 1025;
        private const int MaxImportedProbe = 32;

        private const int AF_INET = 2;
        private const int TCP_TABLE_OWNER_PID_CONNECTIONS = 4;
        private const uint ERROR_INSUFFICIENT_BUFFER = 122;
        private const uint SystemProcessPid = 4;

        public sealed class AbiLayout
        {
            public readonly string Name;
            public readonly int LocationSize;
            public readonly int BusIdOffset;
            public readonly int PluginSize;
            public readonly int StopSize;
            public readonly int RowSize;
            public readonly int WskOffset;

            public AbiLayout(string name, int locationSize, int busIdOffset,
                             int pluginSize, int stopSize, int rowSize, int wskOffset)
            {
                Name = name;
                LocationSize = locationSize;
                BusIdOffset = busIdOffset;
                PluginSize = pluginSize;
                StopSize = stopSize;
                RowSize = rowSize;
                WskOffset = wskOffset;
            }
        }

        public sealed class ImportedDeviceInfo
        {
            public int Port;
            public string BusId;
            public string Service;
            public string Host;
        }

        private static readonly AbiLayout[] KnownLayouts = new AbiLayout[]
        {
            // v0.9.8.1+ (adds location_hash after port)
            new AbiLayout("0.9.8.1", 1100, 12, 1124, 1108, 1132, 1120),
            // v0.9.8.0 (adds wsk_events after serial)
            new AbiLayout("0.9.8.0", 1096, 8,  1120, 1104, 1128, 1116),
            // v0.9.7.x (legacy layout without wsk_events)
            new AbiLayout("0.9.7.x", 1096, 8,  1100, 1104, 1108, -1)
        };

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_List_SizeW(
            out uint pulLen,
            ref Guid InterfaceClassGuid,
            string pDeviceID,
            uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_ListW(
            ref Guid InterfaceClassGuid,
            string pDeviceID,
            char[] Buffer,
            uint BufferLen,
            uint ulFlags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            byte[] lpInBuffer,
            int nInBufferSize,
            byte[] lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            byte[] lpInBuffer,
            int nInBufferSize,
            IntPtr lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(
            IntPtr pTcpTable,
            ref int pdwSize,
            bool bOrder,
            int ulAf,
            int TableClass,
            uint Reserved);

        private readonly object _lock = new object();
        private SafeFileHandle _handle;
        private AbiLayout _layout;
        private string _devicePath;
        private volatile bool _disposed;

        public string DevicePath { get { return _devicePath; } }
        public AbiLayout Layout { get { return _layout; } }
        public bool IsOpen
        {
            get
            {
                lock (_lock)
                {
                    return !_disposed && _handle != null && !_handle.IsInvalid && !_handle.IsClosed;
                }
            }
        }

        private SafeFileHandle AcquireHandle(out AbiLayout layout, out bool refAdded)
        {
            refAdded = false;
            layout = null;
            lock (_lock)
            {
                if (_disposed || _handle == null || _handle.IsInvalid || _handle.IsClosed)
                {
                    return null;
                }
                SafeFileHandle h = _handle;
                try
                {
                    h.DangerousAddRef(ref refAdded);
                }
                catch (ObjectDisposedException)
                {
                    refAdded = false;
                    return null;
                }
                layout = _layout;
                return h;
            }
        }

        private static void ReleaseHandle(SafeFileHandle h, bool refAdded)
        {
            if (refAdded && h != null)
            {
                try
                {
                    h.DangerousRelease();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private UsbipVhciClient(SafeFileHandle handle, string devicePath, AbiLayout layout)
        {
            _handle = handle;
            _devicePath = devicePath;
            _layout = layout;
        }

        public static bool IsDriverAvailable(out string devicePath, out int lastError)
        {
            devicePath = null;
            lastError = 0;

            Guid guid = GuidDevInterfaceUsbipVhci;
            uint len;
            int cr = CM_Get_Device_Interface_List_SizeW(
                out len, ref guid, null, CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
            if (cr != CR_SUCCESS || len <= 1)
            {
                lastError = cr != CR_SUCCESS ? cr : 2; // ERROR_FILE_NOT_FOUND
                return false;
            }

            char[] buf = new char[len];
            cr = CM_Get_Device_Interface_ListW(
                ref guid, null, buf, len, CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
            if (cr != CR_SUCCESS)
            {
                lastError = cr;
                return false;
            }

            int end = Array.IndexOf(buf, '\0');
            if (end <= 0)
            {
                lastError = 2; // ERROR_FILE_NOT_FOUND
                return false;
            }

            devicePath = new string(buf, 0, end);
            lastError = 0;
            return true;
        }

        public static UsbipVhciClient TryOpen(out int lastError)
        {
            string path;
            if (!IsDriverAvailable(out path, out lastError))
            {
                return null;
            }

            SafeFileHandle h = CreateFile(
                path,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (h == null || h.IsInvalid)
            {
                lastError = Marshal.GetLastWin32Error();
                if (h != null) h.Dispose();
                return null;
            }

            AbiLayout detected = ProbeLayout(h, out lastError);
            if (detected == null)
            {
                h.Dispose();
                return null;
            }

            lastError = 0;
            return new UsbipVhciClient(h, path, detected);
        }

        private static AbiLayout ProbeLayout(SafeFileHandle h, out int lastError)
        {
            lastError = 0;
            for (int i = 0; i < KnownLayouts.Length; i++)
            {
                AbiLayout candidate = KnownLayouts[i];
                int outLen = 4 + candidate.RowSize * MaxImportedProbe;
                byte[] buf = new byte[outLen];
                // usbip-win2 checks r->size == sizeof(get_imported_devices) where
                // devices[ANYSIZE_ARRAY] has length 1 -> 4 + RowSize.
                WriteInt32LE(buf, 0, 4 + candidate.RowSize);

                uint returned;
                bool ok = DeviceIoControl(
                    h, IOCTL_GET_IMPORTED_DEVICES, buf, 4, buf, outLen, out returned, IntPtr.Zero);
                if (ok)
                {
                    lastError = 0;
                    return candidate;
                }
                lastError = Marshal.GetLastWin32Error();
            }
            return null;
        }

        private static void WriteInt32LE(byte[] buf, int offset, int value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
            buf[offset + 2] = (byte)((value >> 16) & 0xFF);
            buf[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static int ReadInt32LE(byte[] buf, int offset)
        {
            return (buf[offset])
                | (buf[offset + 1] << 8)
                | (buf[offset + 2] << 16)
                | (buf[offset + 3] << 24);
        }

        private static void WriteAsciiZ(byte[] buf, int offset, int maxLen, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            int copy = Math.Min(bytes.Length, maxLen - 1);
            if (copy > 0) Buffer.BlockCopy(bytes, 0, buf, offset, copy);
        }

        private static string ReadAsciiZ(byte[] buf, int offset, int maxLen)
        {
            int len = 0;
            while (len < maxLen && buf[offset + len] != 0) len++;
            if (len == 0) return string.Empty;
            return Encoding.ASCII.GetString(buf, offset, len);
        }

        public List<ImportedDeviceInfo> GetImportedDevices(out int lastError)
        {
            List<ImportedDeviceInfo> list = new List<ImportedDeviceInfo>();
            AbiLayout layout;
            bool refAdded;
            SafeFileHandle h = AcquireHandle(out layout, out refAdded);
            if (h == null || layout == null)
            {
                ReleaseHandle(h, refAdded);
                lastError = 6;
                return list;
            }

            try
            {
                int outLen = 4 + layout.RowSize * MaxImportedProbe;
                byte[] buf = new byte[outLen];
                WriteInt32LE(buf, 0, 4 + layout.RowSize);

                uint returned;
                bool ok = DeviceIoControl(
                    h, IOCTL_GET_IMPORTED_DEVICES, buf, 4, buf, outLen, out returned, IntPtr.Zero);
                if (!ok)
                {
                    lastError = Marshal.GetLastWin32Error();
                    return list;
                }

                int dataBytes = (int)returned - 4;
                if (dataBytes < 0) dataBytes = 0;
                int count = dataBytes / layout.RowSize;
                int locBusIdOff = layout.BusIdOffset - 4;

                for (int i = 0; i < count; i++)
                {
                    int rowStart = 4 + i * layout.RowSize;
                    ImportedDeviceInfo info = new ImportedDeviceInfo();
                    info.Port = ReadInt32LE(buf, rowStart);
                    info.BusId = ReadAsciiZ(buf, rowStart + locBusIdOff, BusIdSize);
                    info.Service = ReadAsciiZ(buf, rowStart + locBusIdOff + BusIdSize, ServiceSize);
                    info.Host = ReadAsciiZ(buf, rowStart + locBusIdOff + BusIdSize + ServiceSize, HostSize);
                    list.Add(info);
                }

                lastError = 0;
                return list;
            }
            catch (ObjectDisposedException)
            {
                lastError = 6;
                return list;
            }
            finally
            {
                ReleaseHandle(h, refAdded);
            }
        }

        public bool AttachOnce(string host, int tcpPort, string busid, bool enableWskEvents,
                               out int vhciPort, out int lastError)
        {
            vhciPort = 0;
            AbiLayout layout;
            bool refAdded;
            SafeFileHandle h = AcquireHandle(out layout, out refAdded);
            if (h == null || layout == null)
            {
                ReleaseHandle(h, refAdded);
                lastError = 6;
                return false;
            }

            try
            {
                byte[] buf = new byte[layout.PluginSize];
                WriteInt32LE(buf, 0, layout.PluginSize);
                WriteAsciiZ(buf, layout.BusIdOffset, BusIdSize, busid);
                WriteAsciiZ(buf, layout.BusIdOffset + BusIdSize, ServiceSize, tcpPort.ToString());
                WriteAsciiZ(buf, layout.BusIdOffset + BusIdSize + ServiceSize, HostSize, host);

                // Always force wsk_events = 1 when supported by the ABI layout to
                // avoid usbip-win2 v0.9.8.1 Bug #209 BSOD and minimize URB latency.
                if (layout.WskOffset >= 0)
                {
                    byte wskVal = (enableWskEvents || layout.WskOffset >= 0) ? (byte)1 : (byte)0;
                    buf[layout.WskOffset] = wskVal;
                }

                uint returned;
                bool ok = DeviceIoControl(
                    h, IOCTL_PLUGIN_HARDWARE_ONCE,
                    buf, buf.Length,
                    buf, buf.Length,
                    out returned, IntPtr.Zero);

                if (!ok)
                {
                    lastError = Marshal.GetLastWin32Error();
                    return false;
                }

                if (returned >= 8)
                {
                    vhciPort = ReadInt32LE(buf, 4);
                }
                lastError = 0;
                return vhciPort > 0;
            }
            catch (ObjectDisposedException)
            {
                lastError = 6;
                return false;
            }
            finally
            {
                ReleaseHandle(h, refAdded);
            }
        }

        public bool Detach(int vhciPort, out int lastError)
        {
            AbiLayout layout;
            bool refAdded;
            SafeFileHandle h = AcquireHandle(out layout, out refAdded);
            if (h == null)
            {
                ReleaseHandle(h, refAdded);
                lastError = 6;
                return false;
            }

            try
            {
                byte[] buf = new byte[8];
                WriteInt32LE(buf, 0, 8);
                WriteInt32LE(buf, 4, vhciPort);

                uint returned;
                bool ok = DeviceIoControl(
                    h, IOCTL_PLUGOUT_HARDWARE, buf, buf.Length, IntPtr.Zero, 0, out returned, IntPtr.Zero);
                lastError = ok ? 0 : Marshal.GetLastWin32Error();
                return ok;
            }
            catch (ObjectDisposedException)
            {
                lastError = 6;
                return false;
            }
            finally
            {
                ReleaseHandle(h, refAdded);
            }
        }

        public bool StopAttachAttempts(string host, int tcpPort, string busid)
        {
            AbiLayout layout;
            bool refAdded;
            SafeFileHandle h = AcquireHandle(out layout, out refAdded);
            if (h == null || layout == null)
            {
                ReleaseHandle(h, refAdded);
                return false;
            }

            try
            {
                byte[] buf = new byte[layout.StopSize];
                WriteInt32LE(buf, 0, layout.StopSize);
                WriteAsciiZ(buf, layout.BusIdOffset, BusIdSize, busid);
                WriteAsciiZ(buf, layout.BusIdOffset + BusIdSize, ServiceSize, tcpPort.ToString());
                WriteAsciiZ(buf, layout.BusIdOffset + BusIdSize + ServiceSize, HostSize, host);

                uint returned;
                return DeviceIoControl(
                    h, IOCTL_STOP_ATTACH_ATTEMPTS,
                    buf, buf.Length,
                    buf, buf.Length,
                    out returned, IntPtr.Zero);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            finally
            {
                ReleaseHandle(h, refAdded);
            }
        }

        public int DetachStaleOnPortRange(int minPort, int maxPort)
        {
            int detached = 0;
            int err;
            List<ImportedDeviceInfo> devices = GetImportedDevices(out err);
            if (err != 0) return 0;

            for (int i = 0; i < devices.Count; i++)
            {
                if (_disposed) break;
                ImportedDeviceInfo d = devices[i];
                if (d.Host != "127.0.0.1") continue;
                int svcPort;
                if (!int.TryParse(d.Service, out svcPort)) continue;
                if (svcPort < minPort || svcPort > maxPort) continue;

                StopAttachAttempts(d.Host, svcPort, d.BusId);
                if (d.Port > 0)
                {
                    int derr;
                    if (Detach(d.Port, out derr)) detached++;
                }
            }
            return detached;
        }

        private static uint HostPortToNetUInt32(int port)
        {
            return (uint)(((port & 0xFF) << 8) | ((port >> 8) & 0xFF));
        }

        /// <summary>
        /// Verifies that the TCP peer connected to a local loopback server socket
        /// belongs to PID 4 (NT System / usbip2_ude.sys WSK client).
        /// </summary>
        public static bool IsPeerSystemProcess(Socket socket)
        {
            if (socket == null) return false;
            IPEndPoint remote = socket.RemoteEndPoint as IPEndPoint;
            IPEndPoint local = socket.LocalEndPoint as IPEndPoint;
            if (remote == null || local == null) return false;
            if (remote.AddressFamily != AddressFamily.InterNetwork ||
                local.AddressFamily != AddressFamily.InterNetwork) return false;
            if (!IPAddress.IsLoopback(remote.Address)) return false;

            byte[] remoteBytes = remote.Address.GetAddressBytes();
            byte[] localBytes = local.Address.GetAddressBytes();
            uint peerAddr = BitConverter.ToUInt32(remoteBytes, 0);
            uint srvAddr = BitConverter.ToUInt32(localBytes, 0);
            uint peerPort = HostPortToNetUInt32(remote.Port);
            uint srvPort = HostPortToNetUInt32(local.Port);

            int size = 0;
            uint res = GetExtendedTcpTable(
                IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, 0);
            if (res != ERROR_INSUFFICIENT_BUFFER && res != 0) return false;
            if (size <= 0) return false;

            for (int attempt = 0; attempt < 5; attempt++)
            {
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    res = GetExtendedTcpTable(
                        buffer, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, 0);
                    if (res == ERROR_INSUFFICIENT_BUFFER)
                    {
                        continue;
                    }
                    if (res != 0) return false;

                    int numEntries = Marshal.ReadInt32(buffer, 0);
                    // MIB_TCPROW_OWNER_PID = 6 * uint32 = 24 bytes
                    int offset = 4;
                    for (int i = 0; i < numEntries; i++)
                    {
                        uint rowLocalAddr = (uint)Marshal.ReadInt32(buffer, offset + 4);
                        uint rowLocalPort = (uint)Marshal.ReadInt32(buffer, offset + 8) & 0xFFFFu;
                        uint rowRemoteAddr = (uint)Marshal.ReadInt32(buffer, offset + 12);
                        uint rowRemotePort = (uint)Marshal.ReadInt32(buffer, offset + 16) & 0xFFFFu;
                        uint rowPid = (uint)Marshal.ReadInt32(buffer, offset + 20);

                        if (rowLocalAddr == peerAddr && rowLocalPort == peerPort &&
                            rowRemoteAddr == srvAddr && rowRemotePort == srvPort)
                        {
                            return rowPid == SystemProcessPid;
                        }
                        offset += 24;
                    }
                    return false;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            return false;
        }

        public void Dispose()
        {
            _disposed = true;
            SafeFileHandle toDispose = null;
            bool entered = false;
            try
            {
                entered = Monitor.TryEnter(_lock, 250);
                if (entered)
                {
                    toDispose = _handle;
                    _handle = null;
                }
            }
            finally
            {
                if (entered)
                {
                    Monitor.Exit(_lock);
                }
            }
            if (toDispose != null && !toDispose.IsClosed)
            {
                try
                {
                    toDispose.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }
}
