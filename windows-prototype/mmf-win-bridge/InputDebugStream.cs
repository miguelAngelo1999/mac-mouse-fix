using System;
using System.Diagnostics;

namespace MmfWinBridge
{
    /// <summary>
    /// Pre-allocated, zero-allocation hot-path ring buffer for Live Input Debug Mode.
    /// When Enabled == false (default), every call site exits in ~0.5 ns with zero
    /// allocations, zero locks, and zero impact on WH_MOUSE_LL or 120 Hz PTP threads.
    /// Strict C# 5.0 (.NET Framework 4.8).
    /// </summary>
    public struct InputDebugEntry
    {
        public long QpcTicks;
        public int Seq;
        public byte Source;
        public byte Kind;
        public short ButtonId;
        public ushort Cid;
        public int RawA;
        public int RawB;
        public double OutA;
        public double OutB;
        public byte ActionId;
        public byte ModeId;
        public byte Flags;
        public int AuxTag;
    }

    public static class InputDebugStream
    {
        // Fast-path enable gate. Volatile read costs ~0.5 ns on x64.
        public static volatile bool Enabled;

        // Sources
        public const byte SourceWin32Hook = 1;
        public const byte SourceRawInput = 2;
        public const byte SourceHidppCid = 3;
        public const byte SourceHidppTransport = 4;
        public const byte SourceOutputPtp = 5;
        public const byte SourceOutputWheel = 6;
        public const byte SourceOutputAction = 7;

        // Kinds
        public const byte KindWheelV = 1;
        public const byte KindWheelH = 2;
        public const byte KindBtnDown = 3;
        public const byte KindBtnUp = 4;
        public const byte KindDragLock = 5;
        public const byte KindDragEnd = 6;
        public const byte KindClick = 7;
        public const byte KindScrollChord = 8;
        public const byte KindPassThrough = 9;
        public const byte KindSwallowed = 10;
        public const byte KindCidWake = 11;
        public const byte KindCidSleep = 12;
        public const byte KindUndivertedWarn = 13;
        public const byte KindPtpSessionEnd = 14;

        // Flags
        public const byte FlagInjected = 0x01;
        public const byte FlagInverted = 0x02;
        public const byte FlagHorizontal = 0x04;
        public const byte FlagPrecise = 0x08;
        public const byte FlagSwift = 0x10;
        public const byte FlagSwallowed = 0x20;
        public const byte FlagPassThrough = 0x40;
        public const byte FlagDiverted = 0x80;

        public const int Capacity = 256;
        private const int Mask = Capacity - 1;

        private static readonly InputDebugEntry[] _ring = new InputDebugEntry[Capacity];
        private static readonly object _ringLock = new object();
        private static int _writeSeq;
        private static int _readSeq;
        private static int _droppedSinceDrain;
        private static long _totalEvents;
        private static long _modifiedEvents;
        private static long _passThroughEvents;
        private static long _totalDropped;

        // Fixed interned string table for app names / reason tags (zero per-event alloc).
        private const int MaxAuxTags = 128;
        private static readonly string[] _auxTable = new string[MaxAuxTags];
        private static readonly object _auxLock = new object();
        private static int _auxCount = 1; // 0 reserved for ""

        public static readonly int TagPtpEcho;
        public static readonly int TagUipiElevated;

        // Wall-clock anchor for fast QPC -> HH:mm:ss.fff formatting on UI thread.
        private static readonly long _baseWallTicks;
        private static readonly long _baseQpcTicks;
        private static readonly double _ticksPerQpc;

        static InputDebugStream()
        {
            _auxTable[0] = "";
            _baseQpcTicks = Stopwatch.GetTimestamp();
            _baseWallTicks = DateTime.Now.Ticks;
            long freq = Stopwatch.Frequency;
            _ticksPerQpc = (freq > 0) ? ((double)TimeSpan.TicksPerSecond / (double)freq) : 1.0;

            // Pre-intern common static tags so hot paths hit existing slots immediately.
            InternTag("PTP");
            InternTag("SmoothWheel");
            InternTag("Native");
            InternTag("Disabled");
            InternTag("PerAppDisabled");
            InternTag("CtrlZoom");
            InternTag("Captured");
            InternTag("ReEmitNative");
            InternTag("CID no-op");
            InternTag("TiltRemap");
            InternTag("0x41 connect");
            InternTag("0x41 disconnect");
            InternTag("activity-wake");
            InternTag("config-save");
            InternTag("manual-reprobe");
            InternTag("keepalive-sleep");
            InternTag("undiverted-shortcut");
            InternTag("Ctrl+Alt+Tab");
            InternTag("UP/MissionControl");
            InternTag("DOWN/AppExpose");
            InternTag("HORIZONTAL/VD");
            InternTag("ballistic");
            InternTag("brakeHard");
            InternTag("settle");
            InternTag("clutch");
            InternTag("glide");
            InternTag("edgeStop");
            InternTag("edgeWrap");
            InternTag("preempt");
            TagPtpEcho = InternTag("PTP Echo");
            TagUipiElevated = InternTag("UIPI-Elevated");
        }

        public static void SetEnabled(bool enabled)
        {
            if (enabled)
            {
                lock (_ringLock)
                {
                    _readSeq = _writeSeq;
                    _droppedSinceDrain = 0;
                }
                Enabled = true;
            }
            else
            {
                Enabled = false;
            }
        }

        public static void Clear()
        {
            lock (_ringLock)
            {
                _readSeq = _writeSeq;
                _droppedSinceDrain = 0;
                _totalEvents = 0;
                _modifiedEvents = 0;
                _passThroughEvents = 0;
                _totalDropped = 0;
            }
        }

        public static int InternTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return 0;
            lock (_auxLock)
            {
                int n = _auxCount;
                for (int i = 1; i < n; i++)
                {
                    if (string.Equals(_auxTable[i], tag, StringComparison.Ordinal))
                    {
                        return i;
                    }
                }
                if (n < MaxAuxTags)
                {
                    _auxTable[n] = tag;
                    _auxCount = n + 1;
                    return n;
                }
                // Table full: overwrite oldest dynamic slot (after pre-interned 32)
                int idx = 32 + (n % (MaxAuxTags - 32));
                _auxTable[idx] = tag;
                return idx;
            }
        }

        public static string ResolveTag(int auxTag)
        {
            if (auxTag <= 0 || auxTag >= MaxAuxTags) return "";
            string s = _auxTable[auxTag];
            return s == null ? "" : s;
        }

        public static DateTime QpcToWallTime(long qpcTicks)
        {
            long deltaQpc = qpcTicks - _baseQpcTicks;
            long wallTicks = _baseWallTicks + (long)(deltaQpc * _ticksPerQpc);
            if (wallTicks < DateTime.MinValue.Ticks) wallTicks = DateTime.MinValue.Ticks;
            else if (wallTicks > DateTime.MaxValue.Ticks) wallTicks = DateTime.MaxValue.Ticks;
            return new DateTime(wallTicks, DateTimeKind.Local);
        }

        public static void Record(
            byte source,
            byte kind,
            short buttonId,
            ushort cid,
            int rawA,
            int rawB,
            double outA,
            double outB,
            byte actionId,
            byte modeId,
            byte flags,
            string auxTag)
        {
            if (!Enabled) return;
            int tagIdx = string.IsNullOrEmpty(auxTag) ? 0 : InternTag(auxTag);
            RecordIndexed(source, kind, buttonId, cid, rawA, rawB, outA, outB, actionId, modeId, flags, tagIdx);
        }

        public static void RecordIndexed(
            byte source,
            byte kind,
            short buttonId,
            ushort cid,
            int rawA,
            int rawB,
            double outA,
            double outB,
            byte actionId,
            byte modeId,
            byte flags,
            int auxTag)
        {
            if (!Enabled) return;
            long qpc = Stopwatch.GetTimestamp();
            lock (_ringLock)
            {
                int seq = _writeSeq++;
                int unread = _writeSeq - _readSeq;
                if (unread > Capacity)
                {
                    int overflow = unread - Capacity;
                    _readSeq += overflow;
                    _droppedSinceDrain += overflow;
                    _totalDropped += overflow;
                }
                int slot = seq & Mask;
                _ring[slot].QpcTicks = qpc;
                _ring[slot].Seq = seq + 1;
                _ring[slot].Source = source;
                _ring[slot].Kind = kind;
                _ring[slot].ButtonId = buttonId;
                _ring[slot].Cid = cid;
                _ring[slot].RawA = rawA;
                _ring[slot].RawB = rawB;
                _ring[slot].OutA = outA;
                _ring[slot].OutB = outB;
                _ring[slot].ActionId = actionId;
                _ring[slot].ModeId = modeId;
                _ring[slot].Flags = flags;
                _ring[slot].AuxTag = auxTag;

                _totalEvents++;
                if ((flags & FlagPassThrough) != 0 || kind == KindPassThrough)
                {
                    _passThroughEvents++;
                }
                else if (kind != KindPtpSessionEnd && kind != KindCidWake && kind != KindCidSleep && kind != KindUndivertedWarn)
                {
                    _modifiedEvents++;
                }
            }
        }

        public static int Drain(
            InputDebugEntry[] dest,
            out int dropped,
            out long totalEvents,
            out long modifiedEvents,
            out long passThroughEvents,
            out long totalDropped)
        {
            if (dest == null || dest.Length == 0)
            {
                lock (_ringLock)
                {
                    dropped = _droppedSinceDrain;
                    _droppedSinceDrain = 0;
                    totalEvents = _totalEvents;
                    modifiedEvents = _modifiedEvents;
                    passThroughEvents = _passThroughEvents;
                    totalDropped = _totalDropped;
                }
                return 0;
            }
            lock (_ringLock)
            {
                int avail = _writeSeq - _readSeq;
                if (avail < 0) avail = 0;
                int count = (avail < dest.Length) ? avail : dest.Length;
                for (int i = 0; i < count; i++)
                {
                    dest[i] = _ring[(_readSeq + i) & Mask];
                }
                _readSeq += count;
                dropped = _droppedSinceDrain;
                _droppedSinceDrain = 0;
                totalEvents = _totalEvents;
                modifiedEvents = _modifiedEvents;
                passThroughEvents = _passThroughEvents;
                totalDropped = _totalDropped;
                return count;
            }
        }
    }
}
