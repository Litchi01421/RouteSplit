// ============================================================================
// EtwDnsWatcher.cs - RouteSplit V2.0
//
// Raw REAL-TIME ETW consumer for the Microsoft-Windows-DNS-Client provider.
//
// WHY RAW ETW (and not the operational log):
//   Microsoft-Windows-DNS-Client/Operational is written asynchronously by the
//   event log service; measured end-to-end latency is ~500 ms. A real-time ETW
//   session delivers the same manifest events to an in-process consumer with
//   no service hop.
//
//   NOTE: ETW itself still batches a real-time session: buffers are handed to
//   the consumer when they fill or when the session FlushTimer expires, and the
//   FlushTimer granularity is one second. A single isolated DNS event could
//   therefore arrive up to ~1 s late. To get ms-scale latency this class runs a
//   small control thread that calls ControlTrace(EVENT_TRACE_CONTROL_FLUSH)
//   every FlushIntervalMs (default 20 ms), which forces the partially filled
//   buffer out without touching the event path. Set FlushIntervalMs = 0 to
//   disable it and fall back to ETW timer-driven delivery.
//
// BUILD: C# 5 / .NET Framework 4.8 / x64, consumed by PowerShell 5.1 via
//        Add-Type -Path. No NuGet, no unsafe blocks, no /platform requirement
//        beyond x64 (see SelfTest()).
//
// THREADING: Start() creates one background thread that blocks in ProcessTrace
//   and parses events in the EventRecordCallback on that thread. The callback
//   only parses and enqueues; it never locks, sleeps or polls. The caller side
//   polls Events (a ConcurrentQueue) at its own pace, e.g. every 10-20 ms.
// ============================================================================

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace RtTool.Etw
{
    // ------------------------------------------------------------------------
    // Public data contract
    // ------------------------------------------------------------------------

    /// <summary>
    /// One DNS-Client ETW event. Only ids 3008 (query completed), 3010 (query
    /// sent) and 3020 (response) are produced by <see cref="DnsEtwWatcher"/>.
    /// </summary>
    public sealed class DnsEtwEvent
    {
        /// <summary>ETW event id: 3008, 3010 or 3020.</summary>
        public int Id;

        /// <summary>Event timestamp (UTC), taken from EVENT_RECORD.EventHeader.TimeStamp.</summary>
        public DateTime Utc;

        /// <summary>
        /// ClientPID property (the process that asked for the name). 0 when the
        /// event does not carry the property - 3008 has no ClientPID in the
        /// shipping manifest, so it is always 0 unless a future build adds it.
        /// </summary>
        public int ClientPid;

        /// <summary>QueryName property, e.g. "www.baidu.com". May be null.</summary>
        public string QueryName;

        /// <summary>
        /// QueryResults property, e.g.
        /// "type: 5 www.a.shifen.com;157.148.69.186;157.148.69.151;".
        /// Null for 3010 (that event carries no results).
        /// </summary>
        public string QueryResults;

        /// <summary>Status (3020) / QueryStatus (3008). 0 = success, 0 when absent.</summary>
        public int Status;

        /// <summary>Deduplicated IPv4 addresses found in QueryResults (never null).</summary>
        public string[] Ipv4;

        /// <summary>Deduplicated IPv6 addresses found in QueryResults (never null).</summary>
        public string[] Ipv6;

        public override string ToString()
        {
            string ip = "[]";
            if (Ipv4 != null && Ipv4.Length > 0)
            {
                ip = "[" + string.Join(",", Ipv4) + "]";
            }
            return Id.ToString() + " pid=" + ClientPid.ToString() + " status=" + Status.ToString()
                + " q=" + (QueryName == null ? "(null)" : QueryName) + " ip=" + ip
                + " utc=" + Utc.ToString("o");
        }
    }

    // ------------------------------------------------------------------------
    // Native interop structures (x64 sizes are asserted by SelfTest())
    // ------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    internal struct WNODE_HEADER
    {
        public uint BufferSize;          // 0
        public uint ProviderId;          // 4
        public ulong HistoricalContext;  // 8   union: HistoricalContext | Version+Linkage
        public ulong TimeStamp;          // 16  union: CountLost | KernelHandle | TimeStamp
        public Guid Guid;                // 24
        public uint ClientContext;       // 40  clock type: 1=QPC, 2=system time, 3=cycle
        public uint Flags;               // 44
    }                                    // x64 = 48

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_PROPERTIES
    {
        public WNODE_HEADER Wnode;        // 0
        public uint BufferSize;           // 48  per-buffer size, KILOBYTES
        public uint MinimumBuffers;       // 52
        public uint MaximumBuffers;       // 56
        public uint MaximumFileSize;      // 60
        public uint LogFileMode;          // 64
        public uint FlushTimer;           // 68  seconds, minimum 1
        public uint EnableFlags;          // 72
        public int AgeLimit;              // 76  union: AgeLimit | FlushThreshold
        public uint NumberOfBuffers;      // 80  (out)
        public uint FreeBuffers;          // 84  (out)
        public uint EventsLost;           // 88  (out)
        public uint BuffersWritten;       // 92  (out)
        public uint LogBuffersLost;       // 96  (out)
        public uint RealTimeBuffersLost;  // 100 (out)
        public IntPtr LoggerThreadId;     // 104 (out)
        public uint LogFileNameOffset;    // 112 0 for a real-time-only session
        public uint LoggerNameOffset;     // 116
    }                                     // x64 = 120

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_DESCRIPTOR
    {
        public ushort Id;        // 0
        public byte Version;     // 2
        public byte Channel;     // 3
        public byte Level;       // 4
        public byte Opcode;      // 5
        public ushort Task;      // 6
        public ulong Keyword;    // 8
    }                            // x64 = 16

    [StructLayout(LayoutKind.Sequential)]
    internal struct ETW_BUFFER_CONTEXT
    {
        public byte ProcessorNumber;  // 0
        public byte Alignment;        // 1
        public ushort LoggerId;       // 2
    }                                 // x64 = 4

    /// <summary>Legacy 48-byte header used by EVENT_TRACE (evntrace.h).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_HEADER
    {
        public ushort Size;             // 0
        public ushort FieldTypeFlags;   // 2
        public uint Version;            // 4   union: Version | Type+Level+Version
        public uint ThreadId;           // 8
        public uint ProcessId;          // 12
        public long TimeStamp;          // 16
        public Guid Guid;               // 24
        public uint KernelTime;         // 40  union: KernelTime/UserTime | Flags | ClientContext
        public uint UserTime;           // 44
    }                                   // x64 = 48

    /// <summary>
    /// Event-record header (evntcons.h / EVENT_HEADER). It matches the legacy
    /// EVENT_TRACE_HEADER only up to offset 40; the ClientContext union of the
    /// legacy header is replaced by EventDescriptor + ProcessorTime + ActivityId.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_HEADER
    {
        public ushort Size;                        // 0
        public ushort HeaderType;                  // 2
        public ushort Flags;                       // 4
        public ushort EventProperty;               // 6
        public uint ThreadId;                      // 8
        public uint ProcessId;                     // 12
        public long TimeStamp;                     // 16
        public Guid ProviderId;                    // 24
        public EVENT_DESCRIPTOR EventDescriptor;   // 40
        public ulong ProcessorTime;                // 56  union: KernelTime+UserTime | ProcessorTime
        public Guid ActivityId;                    // 64
    }                                              // x64 = 80

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_RECORD
    {
        public EVENT_HEADER EventHeader;   // 0
        public ETW_BUFFER_CONTEXT BufferContext; // 80
        public ushort ExtendedDataCount;   // 84
        public ushort UserDataLength;      // 86
        public IntPtr ExtendedData;        // 88
        public IntPtr UserData;            // 96
        public IntPtr UserContext;         // 104
    }                                       // x64 = 112

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE
    {
        public EVENT_TRACE_HEADER Header;  // 0
        public uint InstanceId;            // 48
        public uint ParentInstanceId;      // 52
        public Guid ParentGuid;            // 56
        public IntPtr MofData;             // 72
        public uint MofLength;             // 80
        public uint ClientContext;         // 84  union: ClientContext | BufferContext
    }                                      // x64 = 88

    [StructLayout(LayoutKind.Sequential)]
    internal struct SYSTEMTIME
    {
        public ushort Year;
        public ushort Month;
        public ushort DayOfWeek;
        public ushort Day;
        public ushort Hour;
        public ushort Minute;
        public ushort Second;
        public ushort Milliseconds;
    }                                      // x64 = 16

    /// <summary>64 bytes standing in for WCHAR[32]; Pack=4 keeps align 4 and size 64.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct WCHAR32
    {
        public ulong Q0; public ulong Q1; public ulong Q2; public ulong Q3;
        public ulong Q4; public ulong Q5; public ulong Q6; public ulong Q7;
    }                                      // x64 = 64

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct TIME_ZONE_INFORMATION
    {
        public int Bias;                  // 0
        public WCHAR32 StandardName;      // 4
        public SYSTEMTIME StandardDate;   // 68
        public int StandardBias;          // 84
        public WCHAR32 DaylightName;      // 88
        public SYSTEMTIME DaylightDate;   // 152
        public int DaylightBias;          // 168
    }                                     // x64 = 172

    [StructLayout(LayoutKind.Sequential)]
    internal struct TRACE_LOGFILE_HEADER
    {
        public uint BufferSize;                  // 0
        public uint Version;                     // 4   union: Version | VersionDetail
        public uint ProviderVersion;             // 8
        public uint NumberOfProcessors;          // 12
        public long EndTime;                     // 16
        public uint TimerResolution;             // 24
        public uint MaximumFileSize;             // 28
        public uint LogFileMode;                 // 32
        public uint BuffersWritten;              // 36
        public Guid LogInstanceGuid;             // 40  union: GUID | 4 x ULONG
        public IntPtr LoggerName;                // 56
        public IntPtr LogFileName;               // 64
        public TIME_ZONE_INFORMATION TimeZone;   // 72
        public long BootTime;                    // 248
        public long PerfFreq;                    // 256
        public long StartTime;                   // 264
        public uint ReservedFlags;               // 272
        public uint BuffersLost;                 // 276
    }                                             // x64 = 280

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_LOGFILE
    {
        public IntPtr LogFileName;                 // 0
        public IntPtr LoggerName;                  // 8
        public long CurrentTime;                   // 16
        public uint BuffersRead;                   // 24
        public uint ProcessTraceMode;              // 28  union: ProcessTraceMode | LogFileMode
        public EVENT_TRACE CurrentEvent;           // 32
        public TRACE_LOGFILE_HEADER LogfileHeader; // 120
        public IntPtr BufferCallback;              // 400
        public uint BufferSize;                    // 408
        public uint Filled;                        // 412
        public uint EventsLost;                    // 416
        public IntPtr EventRecordCallback;         // 424 union: EventCallback | EventRecordCallback
        public uint IsKernelTrace;                 // 432
        public IntPtr Context;                     // 440
    }                                              // x64 = 448

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTY_DATA_DESCRIPTOR
    {
        public ulong PropertyName;  // 0  pointer to the UTF-16 name inside TRACE_EVENT_INFO
        public uint ArrayIndex;     // 8
        public uint Reserved;       // 12
    }                                // x64 = 16

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_PROPERTY_INFO
    {
        public uint Flags;          // 0
        public uint NameOffset;     // 4
        public ushort InType;       // 8
        public ushort OutType;      // 10
        public uint MapNameOffset;  // 12 union: MapNameOffset | StructPropertyArrayOffset | PointerSize
        public ulong ReservedTail;  // 16..23 (union tail / custom schema); native entry is 24 bytes
    }                                // x64 = 24

    [StructLayout(LayoutKind.Sequential)]
    internal struct TRACE_EVENT_INFO
    {
        public Guid ProviderGuid;          // 0
        public Guid EventGuid;             // 16
        public EVENT_DESCRIPTOR EventDescriptor; // 32
        public uint DecodingSource;        // 48
        public uint ProviderNameOffset;    // 52
        public uint LevelNameOffset;       // 56
        public uint ChannelNameOffset;     // 60
        public uint KeywordsNameOffset;    // 64
        public uint TaskNameOffset;        // 68
        public uint OpcodeNameOffset;      // 72
        public uint EventMessageOffset;    // 76
        public uint ProviderMessageOffset; // 80
        public uint BinaryXmlOffset;       // 84
        public uint BinaryXmlSize;         // 88
        public uint EventNameOffset;       // 92
        public uint EventAttributesOffset; // 96
        public uint PropertyCount;         // 100
        public uint TopLevelPropertyCount; // 104
        // EVENT_PROPERTY_INFO EventPropertyInfoArray[] follows at offset 108
    }                                       // header = 108 bytes

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate void EventRecordCallbackProc(IntPtr eventRecord);

    internal static class EtwNative
    {
        [DllImport("advapi32.dll", EntryPoint = "StartTraceW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern uint StartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

        [DllImport("advapi32.dll", EntryPoint = "ControlTraceW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern uint ControlTraceW(ulong traceHandle, string instanceName, IntPtr properties, uint controlCode);

        [DllImport("advapi32.dll", EntryPoint = "EnableTraceEx2", ExactSpelling = true, SetLastError = true)]
        internal static extern uint EnableTraceEx2(
            ulong traceHandle, ref Guid providerId, uint controlCode, byte level,
            ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr enableParameters);

        [DllImport("advapi32.dll", EntryPoint = "OpenTraceW", ExactSpelling = true, SetLastError = true)]
        internal static extern ulong OpenTraceW(IntPtr logfile);

        [DllImport("advapi32.dll", EntryPoint = "ProcessTrace", ExactSpelling = true, SetLastError = true)]
        internal static extern uint ProcessTrace(IntPtr handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

        [DllImport("advapi32.dll", EntryPoint = "CloseTrace", ExactSpelling = true, SetLastError = true)]
        internal static extern uint CloseTrace(ulong traceHandle);

        [DllImport("tdh.dll", EntryPoint = "TdhGetEventInformation", ExactSpelling = true, SetLastError = true)]
        internal static extern uint TdhGetEventInformation(
            IntPtr eventRecord, uint tdhContextCount, IntPtr tdhContext, IntPtr buffer, ref uint bufferSize);

        [DllImport("tdh.dll", EntryPoint = "TdhGetPropertySize", ExactSpelling = true, SetLastError = true)]
        internal static extern uint TdhGetPropertySize(
            IntPtr eventRecord, uint tdhContextCount, IntPtr tdhContext, uint propertyDataCount,
            ref PROPERTY_DATA_DESCRIPTOR propertyData, out uint propertyDataSize);

        [DllImport("tdh.dll", EntryPoint = "TdhGetProperty", ExactSpelling = true, SetLastError = true)]
        internal static extern uint TdhGetProperty(
            IntPtr eventRecord, uint tdhContextCount, IntPtr tdhContext, uint propertyDataCount,
            ref PROPERTY_DATA_DESCRIPTOR propertyData, uint bufferSize, IntPtr buffer);
    }

    // ------------------------------------------------------------------------
    // Consumer
    // ------------------------------------------------------------------------

    /// <summary>
    /// Real-time ETW listener for Microsoft-Windows-DNS-Client. Start once, poll
    /// <see cref="Events"/>, call Stop()/Dispose() when done. Requires an
    /// elevated process (Administrators or Performance Log Users).
    /// </summary>
    public sealed class DnsEtwWatcher : IDisposable
    {
        // --- provider / session constants -------------------------------
        internal const string DnsClientProviderGuid = "1c95126e-7eea-49a9-a3fe-a378b03ddb4d";
        private const ulong DnsClientKeyword = 0x8000000000000000UL;
        private const byte DnsClientLevel = 5;                       // Verbose
        private const int DefaultFlushIntervalMs = 20;

        private const int EventIdQueryCompleted = 3008;
        private const int EventIdQuerySent = 3010;
        private const int EventIdResponse = 3020;

        // --- control / mode constants -----------------------------------
        private const uint ERROR_SUCCESS = 0;
        private const uint ERROR_INSUFFICIENT_BUFFER = 122;
        private const uint ERROR_ALREADY_EXISTS = 183;
        private const uint ERROR_WMI_INSTANCE_NOT_FOUND = 4201;
        private const uint ERROR_CTX_CLOSE_PENDING = 7007;

        private const uint EVENT_TRACE_CONTROL_STOP = 1;
        private const uint EVENT_TRACE_CONTROL_FLUSH = 3;
        private const uint EVENT_CONTROL_CODE_ENABLE_PROVIDER = 1;

        private const uint PROCESS_TRACE_MODE_REAL_TIME = 0x00000100;
        private const uint PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;
        private const uint EVENT_TRACE_REAL_TIME_MODE = 0x00000100;
        private const uint WNODE_FLAG_TRACED_GUID = 0x00020000;

        private const uint SessionBufferSizeKb = 16;  // small buffers fill (and flush) sooner
        private const uint SessionMinimumBuffers = 4;
        private const uint SessionMaximumBuffers = 32;

        // --- TRACE_EVENT_INFO layout (tdh.h, architecture independent) ---
        private const int TraceEventInfoPropertyCountOffset = 100;
        private const int TraceEventInfoTopLevelCountOffset = 104;
        private const int TraceEventInfoPropertyArrayOffset = 112;
        private const int EventPropertyInfoSize = 24;
        private const int EventPropertyInfoNameOffset = 4;
        private const int EventPropertyInfoInType = 8;
        private const int EventPropertyInfoOutType = 10;
        private const ushort TdhOutTypeString = 1;

        // --- EVENT_HEADER field offsets (identical in both header layouts) ---
        private const int EventHeaderTimeStampOffset = 16;
        private const int EventHeaderEventIdOffset = 40;   // EVENT_HEADER.EventDescriptor.Id

        // --- property name candidates (shipping manifest first) ---------
        private static readonly string[] QueryNamePropertyNames = new string[] { "QueryName" };
        // V2.0: TDH PropertyName accepts a pointer into TRACE_EVENT_INFO on most builds; some
        // documentation says offset. Probe both once and remember which works.
        private bool _useOffsetPropertyName = false;
        private int _propSizeFailures = 0;
        private static readonly string[] QueryResultsPropertyNames = new string[] { "QueryResults", "QueryResult" };
        private static readonly string[] ClientPidPropertyNames = new string[] { "ClientPID", "ClientPid" };
        private static readonly string[] StatusPropertyNames = new string[] { "Status", "QueryStatus" };

        private static readonly string[] EmptyStrings = new string[0];
        private static readonly Regex Ipv4Regex = new Regex(
            @"(?<![\d.])(\d{1,3}(?:\.\d{1,3}){3})(?![\d.])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly long FileTimeYear2000 =
            new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
        private static readonly long FileTimeYear2100 =
            new DateTime(2100, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();

        // --- public state ------------------------------------------------
        /// <summary>Parsed events, in arrival order. Poll this from the caller.</summary>
        public readonly ConcurrentQueue<DnsEtwEvent> Events = new ConcurrentQueue<DnsEtwEvent>();

        /// <summary>
        /// Forced-flush period in milliseconds (0 = disabled, minimum 5). Read
        /// once by Start(). Required for ms-scale latency: without it ETW only
        /// delivers on buffer-full or on the 1 s session FlushTimer.
        /// </summary>
        public int FlushIntervalMs = DefaultFlushIntervalMs;

        private string _lastError;
        /// <summary>Last failure description. Null when the last operation succeeded.</summary>
        public string LastError
        {
            get { return _lastError; }
            private set { _lastError = value; }
        }

        private int _running;
        /// <summary>True while the trace thread is alive and consuming.</summary>
        public bool Running
        {
            get { return Volatile.Read(ref _running) != 0; }
        }

        private long _enqueued;
        /// <summary>Total events enqueued since the last Start().</summary>
        public long EnqueuedCount
        {
            get { return Interlocked.Read(ref _enqueued); }
        }

        private int _timestampFallback;
        /// <summary>
        /// True if at least one event header timestamp was not a plausible
        /// FILETIME, so Utc fell back to DateTime.UtcNow. If this is true the
        /// latency numbers produced from Utc are meaningless.
        /// </summary>
        public bool TimestampFallback
        {
            get { return Volatile.Read(ref _timestampFallback) != 0; }
        }

        /// <summary>"1.0"</summary>
        public static string Version()
        {
            return "1.0";
        }

        /// <summary>
        /// Verifies that the managed mirrors of the native structures have the
        /// layout this code assumes (x64). Returns "OK" or a failure description.
        /// Start() refuses to run when this is not "OK", because a wrong
        /// EVENT_TRACE_LOGFILE size would make OpenTraceW read garbage pointers.
        /// </summary>
        public static string SelfTest()
        {
            if (IntPtr.Size != 8)
            {
                return "requires a 64-bit process (x64); pointer size is " + IntPtr.Size.ToString();
            }

            List<string> bad = new List<string>();
            SizeOfExpected(bad, typeof(WNODE_HEADER), 48);
            SizeOfExpected(bad, typeof(EVENT_TRACE_PROPERTIES), 120);
            SizeOfExpected(bad, typeof(EVENT_DESCRIPTOR), 16);
            SizeOfExpected(bad, typeof(ETW_BUFFER_CONTEXT), 4);
            SizeOfExpected(bad, typeof(EVENT_TRACE_HEADER), 48);
            SizeOfExpected(bad, typeof(EVENT_HEADER), 80);
            SizeOfExpected(bad, typeof(EVENT_RECORD), 112);
            SizeOfExpected(bad, typeof(EVENT_TRACE), 88);
            SizeOfExpected(bad, typeof(TIME_ZONE_INFORMATION), 172);
            SizeOfExpected(bad, typeof(TRACE_LOGFILE_HEADER), 280);
            SizeOfExpected(bad, typeof(EVENT_TRACE_LOGFILE), 448);
            SizeOfExpected(bad, typeof(PROPERTY_DATA_DESCRIPTOR), 16);
            SizeOfExpected(bad, typeof(EVENT_PROPERTY_INFO), 24);

            OffsetOfExpected(bad, typeof(TRACE_EVENT_INFO), "PropertyCount", TraceEventInfoPropertyCountOffset);
            OffsetOfExpected(bad, typeof(TRACE_EVENT_INFO), "TopLevelPropertyCount", TraceEventInfoTopLevelCountOffset);
            OffsetOfExpected(bad, typeof(EVENT_RECORD), "EventHeader", 0);
            OffsetOfExpected(bad, typeof(EVENT_RECORD), "UserData", 96);
            OffsetOfExpected(bad, typeof(EVENT_HEADER), "TimeStamp", EventHeaderTimeStampOffset);
            OffsetOfExpected(bad, typeof(EVENT_HEADER), "EventDescriptor", EventHeaderEventIdOffset);
            OffsetOfExpected(bad, typeof(EVENT_TRACE_LOGFILE), "ProcessTraceMode", 28);
            OffsetOfExpected(bad, typeof(EVENT_TRACE_LOGFILE), "LogfileHeader", 120);
            OffsetOfExpected(bad, typeof(EVENT_TRACE_LOGFILE), "EventRecordCallback", 424);

            if (bad.Count == 0)
            {
                return "OK";
            }
            return string.Join("; ", bad.ToArray());
        }

        private static void SizeOfExpected(List<string> bad, Type type, int expected)
        {
            try
            {
                int actual = Marshal.SizeOf(type);
                if (actual != expected)
                {
                    bad.Add(type.Name + " sizeof=" + actual.ToString() + " expected=" + expected.ToString());
                }
            }
            catch (Exception ex)
            {
                bad.Add(type.Name + " sizeof failed: " + ex.Message);
            }
        }

        private static void OffsetOfExpected(List<string> bad, Type type, string field, int expected)
        {
            try
            {
                int actual = Marshal.OffsetOf(type, field).ToInt32();
                if (actual != expected)
                {
                    bad.Add(type.Name + "." + field + " offset=" + actual.ToString() + " expected=" + expected.ToString());
                }
            }
            catch (Exception ex)
            {
                bad.Add(type.Name + "." + field + " offset failed: " + ex.Message);
            }
        }

        // --- internal state ---------------------------------------------
        private readonly object _sync = new object();
        private readonly EventSchema[] _schemas = new EventSchema[4096];
        private readonly bool[] _schemaFailed = new bool[4096];

        private ulong _sessionHandle;
        private ulong _traceHandle;
        private IntPtr _propsPtr;          // EVENT_TRACE_PROPERTIES + session name area
        private IntPtr _logfilePtr;        // EVENT_TRACE_LOGFILE
        private IntPtr _loggerNamePtr;     // UTF-16 session name for LoggerName
        private IntPtr _handleArrayPtr;    // TRACEHANDLE[1] for ProcessTrace
        private IntPtr _propBuf;           // reused property value buffer (callback thread only)
        private int _propBufSize;
        private int _propsTotalSize;
        private int _flushIntervalMs = DefaultFlushIntervalMs;
        private int _stopping;
        private int _ptStatus;
        private int _callbackErrors;
        private int _schemaFailures;
        private int _schemaMisses;
        // V2.0 diagnostics: last parsed schema property names + property-read failures
        private string _lastSchemaNames = "";
        private int _propReadFailures = 0;
        private int _flushFailures;
        private int _flushDisabled;
        private Thread _traceThread;
        private Thread _flushThread;
        private EventRecordCallbackProc _recordCallback;
        private IntPtr _callbackPtr;       // unmanaged thunk for the delegate
        private string _sessionName;
        private sealed class EventSchema
        {
            public IntPtr Buffer;
            public int Size;
            public int PropertyCount;
            public int TopLevelPropertyCount;
            public Dictionary<string, PropSlot> Slots;
        }

        private struct PropSlot
        {
            public uint NameOffset;
            public ushort InType;
            public ushort OutType;
        }

        // ------------------------------------------------------------------
        // Lifecycle
        // ------------------------------------------------------------------

        /// <summary>
        /// Starts the trace session, enables the DNS-Client provider and begins
        /// consuming. Returns false and sets LastError on any failure; partial
        /// state is always cleaned up.
        /// </summary>
        public bool Start(string sessionName = "RouteSplitV2-Dns")
        {
            if (string.IsNullOrEmpty(sessionName) || sessionName.Length > 1024)
            {
                LastError = "invalid session name";
                return false;
            }

            lock (_sync)
            {
                if (Volatile.Read(ref _running) != 0)
                {
                    LastError = "already running (session '" + _sessionName + "')";
                    return false;
                }

                LastError = null;
                Interlocked.Exchange(ref _stopping, 0);
                Interlocked.Exchange(ref _timestampFallback, 0);
                Interlocked.Exchange(ref _enqueued, 0L);
                Interlocked.Exchange(ref _ptStatus, 0);
                _flushFailures = 0;
                Interlocked.Exchange(ref _flushDisabled, 0);
                _callbackErrors = 0;
                _schemaFailures = 0;
                _schemaMisses = 0;

                try
                {
                    string selfTest = SelfTest();
                    if (selfTest != "OK")
                    {
                        return AbortStart("native layout self-test failed: " + selfTest);
                    }

                    _sessionName = sessionName;
                    _flushIntervalMs = FlushIntervalMs;
                    if (_flushIntervalMs != 0 && _flushIntervalMs < 5)
                    {
                        _flushIntervalMs = 5;
                    }

                    // ---- 1. session -------------------------------------
                    int nameBytes = (sessionName.Length + 1) * 2;
                    int total = Marshal.SizeOf(typeof(EVENT_TRACE_PROPERTIES)) + nameBytes + 16;
                    _propsPtr = Marshal.AllocHGlobal(total);
                    _propsTotalSize = total;
                    ZeroMemory(_propsPtr, total);

                    EVENT_TRACE_PROPERTIES props = new EVENT_TRACE_PROPERTIES();
                    props.Wnode.BufferSize = (uint)total;
                    props.Wnode.Flags = WNODE_FLAG_TRACED_GUID;
                    props.Wnode.ClientContext = 2;                  // system time (FILETIME) stamps
                    props.BufferSize = SessionBufferSizeKb;         // KB per buffer
                    props.MinimumBuffers = SessionMinimumBuffers;
                    props.MaximumBuffers = SessionMaximumBuffers;
                    props.LogFileMode = EVENT_TRACE_REAL_TIME_MODE;
                    props.FlushTimer = 1;                           // seconds; minimum allowed
                    props.LogFileNameOffset = 0;                    // real-time only, no .etl
                    props.LoggerNameOffset = (uint)Marshal.SizeOf(typeof(EVENT_TRACE_PROPERTIES));
                    Marshal.StructureToPtr(props, _propsPtr, false);

                    ulong sessionHandle;
                    uint rc = EtwNative.StartTraceW(out sessionHandle, sessionName, _propsPtr);
                    if (rc == ERROR_ALREADY_EXISTS)
                    {
                        // Orphaned session from an earlier crashed run: stop it
                        // (Microsoft docs say to clean up rather than start a
                        // second session) and retry once.
                        EtwNative.ControlTraceW(0, sessionName, _propsPtr, EVENT_TRACE_CONTROL_STOP);
                        ZeroMemory(_propsPtr, total);
                        Marshal.StructureToPtr(props, _propsPtr, false);
                        rc = EtwNative.StartTraceW(out sessionHandle, sessionName, _propsPtr);
                    }
                    if (rc != ERROR_SUCCESS)
                    {
                        return AbortStart("StartTraceW('" + sessionName + "') failed: " + Describe(rc)
                            + " - start the process elevated (Administrators or Performance Log Users).");
                    }
                    _sessionHandle = sessionHandle;

                    // ---- 2. enable provider ------------------------------
                    Guid provider = new Guid(DnsClientProviderGuid);
                    uint rcEnable = EtwNative.EnableTraceEx2(
                        _sessionHandle, ref provider, EVENT_CONTROL_CODE_ENABLE_PROVIDER,
                        DnsClientLevel, DnsClientKeyword, 0, 0, IntPtr.Zero);
                    if (rcEnable != ERROR_SUCCESS)
                    {
                        return AbortStart("EnableTraceEx2(" + DnsClientProviderGuid + ") failed: " + Describe(rcEnable));
                    }

                    // ---- 3. real-time consumer ---------------------------
                    _loggerNamePtr = Marshal.StringToHGlobalUni(sessionName);
                    _recordCallback = new EventRecordCallbackProc(OnEventRecord);
                    _callbackPtr = Marshal.GetFunctionPointerForDelegate(_recordCallback);

                    EVENT_TRACE_LOGFILE logfile = new EVENT_TRACE_LOGFILE();
                    logfile.LogFileName = IntPtr.Zero;
                    logfile.LoggerName = _loggerNamePtr;
                    logfile.ProcessTraceMode = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD;
                    logfile.EventRecordCallback = _callbackPtr;
                    logfile.Context = IntPtr.Zero;

                    int logfileSize = Marshal.SizeOf(typeof(EVENT_TRACE_LOGFILE));
                    _logfilePtr = Marshal.AllocHGlobal(logfileSize);
                    ZeroMemory(_logfilePtr, logfileSize);
                    Marshal.StructureToPtr(logfile, _logfilePtr, false);

                    ulong traceHandle = EtwNative.OpenTraceW(_logfilePtr);
                    if (traceHandle == 0 || traceHandle == ulong.MaxValue)
                    {
                        int win32 = Marshal.GetLastWin32Error();
                        return AbortStart("OpenTraceW failed: " + Describe((uint)win32));
                    }
                    _traceHandle = traceHandle;

                    _handleArrayPtr = Marshal.AllocHGlobal(IntPtr.Size);
                    Marshal.WriteIntPtr(_handleArrayPtr, 0, new IntPtr(unchecked((long)_traceHandle)));

                    // ---- 4. trace thread ---------------------------------
                    _traceThread = new Thread(TraceThreadProc);
                    _traceThread.IsBackground = true;
                    _traceThread.Name = "RouteSplitV2-EtwDns";
                    Interlocked.Exchange(ref _running, 1);
                    _traceThread.Start();

                    // Detect an immediate ProcessTrace failure (bad handle,
                    // access denied, session vanished) instead of reporting a
                    // running watcher that will never deliver anything.
                    if (_traceThread.Join(250))
                    {
                        uint rcPt = unchecked((uint)Interlocked.CompareExchange(ref _ptStatus, 0, 0));
                        return AbortStart("ProcessTrace returned immediately: " + Describe(rcPt));
                    }

                    // ---- 5. forced flush thread --------------------------
                    if (_flushIntervalMs > 0)
                    {
                        _flushThread = new Thread(FlushThreadProc);
                        _flushThread.IsBackground = true;
                        _flushThread.Name = "RouteSplitV2-EtwFlush";
                        _flushThread.Start();
                    }

                    return true;
                }
                catch (DllNotFoundException ex)
                {
                    return AbortStart("ETW/TDH not available: " + ex.Message);
                }
                catch (EntryPointNotFoundException ex)
                {
                    return AbortStart("ETW API missing: " + ex.Message);
                }
                catch (Exception ex)
                {
                    return AbortStart("Start failed: " + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Stops the session, closes the trace, joins both threads and frees all
        /// native memory. Safe to call repeatedly and safe when never started.
        /// Errors are collected into LastError, never thrown.
        /// </summary>
        public void Stop()
        {
            Interlocked.Exchange(ref _stopping, 1);

            Thread flusher = _flushThread;
            if (flusher != null)
            {
                try { flusher.Join(1500); }
                catch (Exception) { }
                _flushThread = null;
            }

            lock (_sync)
            {
                // Stop the session first: that is what makes ProcessTrace return.
                if (_sessionHandle != 0)
                {
                    try
                    {
                        uint rc = EtwNative.ControlTraceW(_sessionHandle, null, _propsPtr, EVENT_TRACE_CONTROL_STOP);
                        if (rc != ERROR_SUCCESS && rc != ERROR_WMI_INSTANCE_NOT_FOUND && rc != ERROR_CTX_CLOSE_PENDING)
                        {
                            Note("ControlTrace(STOP) returned " + Describe(rc));
                        }
                    }
                    catch (Exception ex)
                    {
                        Note("ControlTrace(STOP) threw " + ex.GetType().Name + ": " + ex.Message);
                    }
                    _sessionHandle = 0;
                }

                Thread trace = _traceThread;
                bool threadExited = true;
                if (trace != null)
                {
                    try
                    {
                        threadExited = trace.Join(2500);
                    }
                    catch (Exception)
                    {
                        threadExited = !trace.IsAlive;
                    }
                    if (!threadExited)
                    {
                        // CloseTrace makes a blocked ProcessTrace return with
                        // ERROR_CTX_CLOSE_PENDING.
                        CloseTraceHandle();
                        try
                        {
                            threadExited = trace.Join(3000);
                        }
                        catch (Exception)
                        {
                            threadExited = !trace.IsAlive;
                        }
                    }
                    _traceThread = null;
                }

                CloseTraceHandle();
                Interlocked.Exchange(ref _running, 0);

                if (threadExited)
                {
                    FreeNativeResources();
                    Interlocked.Exchange(ref _stopping, 0);
                }
                else
                {
                    // Do not touch memory the trace thread may still use.
                    Note("trace thread did not exit; native buffers left allocated to avoid a use-after-free");
                }
            }
        }

        /// <summary>Stop() + release. Safe to call more than once.</summary>
        public void Dispose()
        {
            try
            {
                Stop();
            }
            catch (Exception ex)
            {
                LastError = "Dispose: " + ex.GetType().Name + ": " + ex.Message;
            }
        }

        // ------------------------------------------------------------------
        // Diagnostics
        // ------------------------------------------------------------------

        /// <summary>One-line human readable state, useful in logs and tests.</summary>
        public string Diagnostics()
        {
            StringBuilder sb = new StringBuilder(256);
            sb.Append("session=").Append(_sessionName == null ? "(none)" : _sessionName);
            sb.Append(" running=").Append(Running ? "true" : "false");
            sb.Append(" enqueued=").Append(EnqueuedCount.ToString());
            sb.Append(" flushIntervalMs=").Append(_flushIntervalMs.ToString());
            sb.Append(" flushDisabled=").Append(Volatile.Read(ref _flushDisabled) != 0 ? "true" : "false");
            sb.Append(" flushFailures=").Append(_flushFailures.ToString());
            sb.Append(" schemaFailures=").Append(_schemaFailures.ToString());
            sb.Append(" schemaBuilds=").Append(_schemaMisses.ToString());
            sb.Append(" propReadFailures=").Append(_propReadFailures.ToString());
            sb.Append(" props=[").Append(_lastSchemaNames).Append("]");
            sb.Append(" callbackErrors=").Append(_callbackErrors.ToString());
            sb.Append(" timestampFallback=").Append(TimestampFallback ? "true" : "false");
            sb.Append(" processTraceStatus=").Append(unchecked((uint)Volatile.Read(ref _ptStatus)).ToString());
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        // Trace thread + forced flush
        // ------------------------------------------------------------------

        private void TraceThreadProc()
        {
            uint rc = 0;
            try
            {
                rc = EtwNative.ProcessTrace(_handleArrayPtr, 1, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Note("ProcessTrace threw " + ex.GetType().Name + ": " + ex.Message);
                rc = 0xFFFFFFFF;
            }

            Interlocked.Exchange(ref _ptStatus, unchecked((int)rc));
            Interlocked.Exchange(ref _running, 0);

            if (rc != ERROR_SUCCESS && rc != ERROR_CTX_CLOSE_PENDING && Volatile.Read(ref _stopping) == 0)
            {
                Note("ProcessTrace failed: " + Describe(rc));
            }
        }

        private void FlushThreadProc()
        {
            int interval = _flushIntervalMs;
            while (Volatile.Read(ref _stopping) == 0)
            {
                try
                {
                    Thread.Sleep(interval);
                }
                catch (ThreadInterruptedException)
                {
                    break;
                }

                if (Volatile.Read(ref _stopping) != 0 || Volatile.Read(ref _flushDisabled) != 0)
                {
                    break;
                }

                lock (_sync)
                {
                    if (_stopping != 0 || _sessionHandle == 0)
                    {
                        continue;
                    }

                    uint rc;
                    try
                    {
                        rc = EtwNative.ControlTraceW(_sessionHandle, null, _propsPtr, EVENT_TRACE_CONTROL_FLUSH);
                    }
                    catch (Exception)
                    {
                        rc = 0xFFFFFFFF;
                    }

                    if (rc == ERROR_SUCCESS || rc == ERROR_WMI_INSTANCE_NOT_FOUND)
                    {
                        _flushFailures = 0;
                    }
                    else
                    {
                        _flushFailures++;
                        if (_flushFailures >= 5)
                        {
                            // Forced flushing is an optimisation, not a
                            // requirement: fall back to ETW timer delivery.
                            Interlocked.Exchange(ref _flushDisabled, 1);
                            Note("forced FLUSH unsupported (" + Describe(rc) + "); falling back to ETW timer delivery");
                        }
                    }
                }
            }
        }

        private void CloseTraceHandle()
        {
            if (_traceHandle != 0)
            {
                try
                {
                    EtwNative.CloseTrace(_traceHandle);
                }
                catch (Exception)
                {
                }
                _traceHandle = 0;
            }
        }

        private void FreeNativeResources()
        {
            FreePtr(ref _handleArrayPtr);
            FreePtr(ref _logfilePtr);
            FreePtr(ref _loggerNamePtr);
            FreePtr(ref _propsPtr);
            FreePtr(ref _propBuf);
            _propBufSize = 0;
            _propsTotalSize = 0;

            for (int i = 0; i < _schemas.Length; i++)
            {
                if (_schemas[i] != null)
                {
                    if (_schemas[i].Buffer != IntPtr.Zero)
                    {
                        try { Marshal.FreeHGlobal(_schemas[i].Buffer); }
                        catch (Exception) { }
                        _schemas[i].Buffer = IntPtr.Zero;
                    }
                    _schemas[i] = null;
                }
                _schemaFailed[i] = false;
            }
        }

        private static void FreePtr(ref IntPtr ptr)
        {
            if (ptr != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(ptr); }
                catch (Exception) { }
                ptr = IntPtr.Zero;
            }
        }

        private bool AbortStart(string message)
        {
            LastError = message;
            try
            {
                if (_sessionHandle != 0)
                {
                    try { EtwNative.ControlTraceW(_sessionHandle, null, _propsPtr, EVENT_TRACE_CONTROL_STOP); }
                    catch (Exception) { }
                    _sessionHandle = 0;
                }
                CloseTraceHandle();
            }
            catch (Exception)
            {
            }
            Interlocked.Exchange(ref _running, 0);
            FreeNativeResources();
            Interlocked.Exchange(ref _stopping, 0);
            return false;
        }

        private void Note(string text)
        {
            // Stop()/Start() collect problems here instead of throwing. Start()
            // clears it; Stop() appends so nothing is silently lost.
            if (string.IsNullOrEmpty(_lastError))
            {
                _lastError = text;
            }
            else
            {
                _lastError = _lastError + " | " + text;
            }
        }

        private static string Describe(uint code)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("0x").Append(code.ToString("X8")).Append(" (").Append(code.ToString()).Append(")");
            if (code != 0)
            {
                try
                {
                    string msg = new Win32Exception(unchecked((int)code)).Message;
                    if (!string.IsNullOrEmpty(msg))
                    {
                        sb.Append(": ").Append(msg);
                    }
                }
                catch (Exception)
                {
                }
            }
            return sb.ToString();
        }

        private static void ZeroMemory(IntPtr destination, int length)
        {
            byte[] zeros = new byte[length > 4096 ? 4096 : length];
            int offset = 0;
            while (offset < length)
            {
                int chunk = length - offset;
                if (chunk > zeros.Length)
                {
                    chunk = zeros.Length;
                }
                Marshal.Copy(zeros, 0, IntPtr.Add(destination, offset), chunk);
                offset += chunk;
            }
        }

        // ------------------------------------------------------------------
        // Event callback - runs on the ProcessTrace thread. Parse + enqueue only.
        // ------------------------------------------------------------------

        private void OnEventRecord(IntPtr eventRecord)
        {
            try
            {
                if (eventRecord == IntPtr.Zero)
                {
                    return;
                }

                // Read the id at a fixed offset so filtering happens before any
                // allocation or TDH call: EVENT_HEADER.EventDescriptor.Id @ 40.
                int id = (ushort)Marshal.ReadInt16(eventRecord, EventHeaderEventIdOffset);
                if (id != EventIdQueryCompleted && id != EventIdQuerySent && id != EventIdResponse)
                {
                    return;
                }

                EventSchema schema = GetSchema((ushort)id, eventRecord);
                if (schema == null)
                {
                    return;
                }

                DnsEtwEvent ev = new DnsEtwEvent();
                ev.Id = id;
                ev.Utc = ReadEventTime(eventRecord);

                string queryName;
                if (TryReadString(eventRecord, schema, QueryNamePropertyNames, out queryName))
                {
                    ev.QueryName = queryName;
                }

                if (id != EventIdQuerySent)
                {
                    // 3010 (query sent) has no results; taking its
                    // DnsServerIpAddress as results would poison the IP set.
                    string results;
                    if (TryReadString(eventRecord, schema, QueryResultsPropertyNames, out results))
                    {
                        ev.QueryResults = results;
                    }
                }

                // 3008 has no ClientPID in the shipping manifest (stays 0); the
                // lookup still runs so a future build that adds it is picked up.
                uint pid;
                if (TryReadUInt(eventRecord, schema, ClientPidPropertyNames, out pid))
                {
                    ev.ClientPid = unchecked((int)pid);
                }

                uint status;
                if (TryReadUInt(eventRecord, schema, StatusPropertyNames, out status))
                {
                    ev.Status = unchecked((int)status);
                }

                ev.Ipv4 = ExtractIpv4(ev.QueryResults);
                ev.Ipv6 = ExtractIpv6(ev.QueryResults);

                Events.Enqueue(ev);
                Interlocked.Increment(ref _enqueued);
            }
            catch (Exception)
            {
                // Must never take the trace thread down.
                Interlocked.Increment(ref _callbackErrors);
            }
        }

        private DateTime ReadEventTime(IntPtr eventRecord)
        {
            try
            {
                long ft = Marshal.ReadInt64(eventRecord, EventHeaderTimeStampOffset);
                if (ft >= FileTimeYear2000 && ft <= FileTimeYear2100)
                {
                    return DateTime.FromFileTimeUtc(ft);
                }
            }
            catch (Exception)
            {
            }

            Interlocked.Exchange(ref _timestampFallback, 1);
            return DateTime.UtcNow;
        }

        // ------------------------------------------------------------------
        // TDH schema (cached per event id: same provider version => same schema)
        // ------------------------------------------------------------------

        private EventSchema GetSchema(ushort id, IntPtr eventRecord)
        {
            int index = id;
            if (index < _schemas.Length)
            {
                if (_schemaFailed[index] || _schemas[index] != null)
                {
                    return _schemas[index];
                }
            }
            else
            {
                return BuildSchema(eventRecord);
            }

            EventSchema schema = BuildSchema(eventRecord);
            if (schema == null)
            {
                _schemaFailed[index] = true;
                Interlocked.Increment(ref _schemaFailures);
                return null;
            }

            _schemas[index] = schema;
            try { _lastSchemaNames = string.Join(",", new List<string>(schema.Slots.Keys).ToArray()); } catch (Exception) { }
            Interlocked.Increment(ref _schemaMisses);
            return schema;
        }

        private EventSchema BuildSchema(IntPtr eventRecord)
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                uint size = 0;
                uint rc = EtwNative.TdhGetEventInformation(eventRecord, 0, IntPtr.Zero, IntPtr.Zero, ref size);
                if (rc != ERROR_INSUFFICIENT_BUFFER || size < 108 || size > 0x01000000)
                {
                    return null;
                }

                buffer = Marshal.AllocHGlobal((int)size);
                uint realSize = size;
                rc = EtwNative.TdhGetEventInformation(eventRecord, 0, IntPtr.Zero, buffer, ref realSize);
                if (rc != ERROR_SUCCESS || realSize < 108)
                {
                    Marshal.FreeHGlobal(buffer);
                    return null;
                }

                EventSchema schema = new EventSchema();
                schema.Buffer = buffer;
                schema.Size = (int)realSize;
                schema.PropertyCount = Marshal.ReadInt32(buffer, TraceEventInfoPropertyCountOffset);
                schema.TopLevelPropertyCount = Marshal.ReadInt32(buffer, TraceEventInfoTopLevelCountOffset);

                int count = schema.TopLevelPropertyCount;
                if (count < 0 || count > 4096)
                {
                    count = 0;
                }
                schema.Slots = new Dictionary<string, PropSlot>(count * 2 + 4, StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < count; i++)
                {
                    int entryOffset = TraceEventInfoPropertyArrayOffset + (i * EventPropertyInfoSize);
                    if (entryOffset + EventPropertyInfoSize > schema.Size)
                    {
                        break;
                    }

                    uint nameOffset = (uint)Marshal.ReadInt32(buffer, entryOffset + EventPropertyInfoNameOffset);
                    if (nameOffset == 0 || nameOffset >= (uint)schema.Size)
                    {
                        continue;
                    }

                    string name = Marshal.PtrToStringUni(IntPtr.Add(buffer, (int)nameOffset));
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    PropSlot slot;
                    slot.NameOffset = nameOffset;
                    slot.InType = (ushort)Marshal.ReadInt16(buffer, entryOffset + EventPropertyInfoInType);
                    slot.OutType = (ushort)Marshal.ReadInt16(buffer, entryOffset + EventPropertyInfoOutType);
                    if (!schema.Slots.ContainsKey(name))
                    {
                        schema.Slots.Add(name, slot);
                    }
                }

                return schema;
            }
            catch (Exception)
            {
                if (buffer != IntPtr.Zero)
                {
                    try { Marshal.FreeHGlobal(buffer); }
                    catch (Exception) { }
                }
                return null;
            }
        }

        private bool TryGetPropertySize(IntPtr eventRecord, EventSchema schema, PropSlot slot, out uint size)
        {
            size = 0;
            try
            {
                PROPERTY_DATA_DESCRIPTOR descriptor = new PROPERTY_DATA_DESCRIPTOR();
                descriptor.PropertyName = (ulong)(schema.Buffer.ToInt64() + (long)slot.NameOffset);
                descriptor.ArrayIndex = 0;
                descriptor.Reserved = 0;

                uint required;
                uint rc = EtwNative.TdhGetPropertySize(eventRecord, 0, IntPtr.Zero, 1, ref descriptor, out required);
                if (rc != ERROR_SUCCESS)
                {
                    // fallback: offset form of PROPERTY_DATA_DESCRIPTOR.PropertyName
                    descriptor.PropertyName = (ulong)slot.NameOffset;
                    rc = EtwNative.TdhGetPropertySize(eventRecord, 0, IntPtr.Zero, 1, ref descriptor, out required);
                    if (rc == ERROR_SUCCESS) { _useOffsetPropertyName = true; }
                }
                if (rc != ERROR_SUCCESS) { _propSizeFailures++; }
                if (rc != ERROR_SUCCESS || required == 0 || required > 0x00100000)
                {
                    return false;
                }
                size = required;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private bool TryGetPropertyData(IntPtr eventRecord, EventSchema schema, PropSlot slot, uint size)
        {
            try
            {
                PROPERTY_DATA_DESCRIPTOR descriptor = new PROPERTY_DATA_DESCRIPTOR();
                descriptor.PropertyName = _useOffsetPropertyName ? (ulong)slot.NameOffset : (ulong)(schema.Buffer.ToInt64() + (long)slot.NameOffset);
                descriptor.ArrayIndex = 0;
                descriptor.Reserved = 0;

                int needed = (int)size + 8;
                if (_propBuf == IntPtr.Zero || needed > _propBufSize)
                {
                    int newSize = needed + 64;
                    if (newSize < 16384)
                    {
                        newSize = 16384;
                    }
                    IntPtr fresh = Marshal.AllocHGlobal(newSize);
                    if (_propBuf != IntPtr.Zero)
                    {
                        try { Marshal.FreeHGlobal(_propBuf); }
                        catch (Exception) { }
                    }
                    _propBuf = fresh;
                    _propBufSize = newSize;
                }

                uint rc = EtwNative.TdhGetProperty(
                    eventRecord, 0, IntPtr.Zero, 1, ref descriptor, (uint)needed, _propBuf);
                return rc == ERROR_SUCCESS;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private bool TryReadString(IntPtr eventRecord, EventSchema schema, string[] candidates, out string value)
        {
            value = null;
            for (int i = 0; i < candidates.Length; i++)
            {
                PropSlot slot;
                if (!schema.Slots.TryGetValue(candidates[i], out slot))
                {
                    continue;
                }
                // V2.0: manifest events usually omit outType (0) for win:UnicodeString;
                // accept both or QueryName/QueryResults get silently skipped.
                if (slot.OutType != TdhOutTypeString && slot.OutType != 0)
                {
                    continue;
                }

                uint size;
                if (!TryGetPropertySize(eventRecord, schema, slot, out size))
                {
                    _propReadFailures++;
                    continue;
                }
                if (!TryGetPropertyData(eventRecord, schema, slot, size))
                {
                    continue;
                }

                string text;
                try
                {
                    text = Marshal.PtrToStringUni(_propBuf);
                }
                catch (Exception)
                {
                    continue;
                }

                if (text == null)
                {
                    continue;
                }

                // A property declared as an array of strings is returned as
                // NUL-separated strings. Join the parts with ';' so no result
                // entry is lost; single strings come out unchanged.
                int byteCount = (int)size;
                if (byteCount > 2 && byteCount <= _propBufSize)
                {
                    try
                    {
                        byte[] raw = new byte[byteCount];
                        Marshal.Copy(_propBuf, raw, 0, byteCount);
                        string expanded = Encoding.Unicode.GetString(raw);
                        int nul = expanded.IndexOf('\0');
                        if (nul >= 0 && expanded.IndexOf('\0', nul + 1) >= 0)
                        {
                            string[] parts = expanded.Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length > 1)
                            {
                                text = string.Join(";", parts);
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }
                }

                value = text;
                return true;
            }
            return false;
        }

        private bool TryReadUInt(IntPtr eventRecord, EventSchema schema, string[] candidates, out uint value)
        {
            value = 0;
            for (int i = 0; i < candidates.Length; i++)
            {
                PropSlot slot;
                if (!schema.Slots.TryGetValue(candidates[i], out slot))
                {
                    continue;
                }

                uint size;
                if (!TryGetPropertySize(eventRecord, schema, slot, out size))
                {
                    _propReadFailures++;
                    continue;
                }
                if (!TryGetPropertyData(eventRecord, schema, slot, size))
                {
                    continue;
                }

                try
                {
                    if (slot.OutType == TdhOutTypeString)
                    {
                        // Some manifests expose enum/status properties as text,
                        // either decimal or as "0x0000232B".
                        string text = Marshal.PtrToStringUni(_propBuf);
                        if (text != null)
                        {
                            string trimmed = text.Trim();
                            uint parsed;
                            bool ok;
                            if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                            {
                                ok = uint.TryParse(trimmed.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out parsed);
                            }
                            else
                            {
                                ok = uint.TryParse(trimmed, out parsed);
                            }
                            if (ok)
                            {
                                value = parsed;
                                return true;
                            }
                        }
                        continue;
                    }

                    switch ((int)size)
                    {
                        case 1:
                            value = (uint)Marshal.ReadByte(_propBuf, 0);
                            return true;
                        case 2:
                            value = (uint)(ushort)Marshal.ReadInt16(_propBuf, 0);
                            return true;
                        case 4:
                            value = unchecked((uint)Marshal.ReadInt32(_propBuf, 0));
                            return true;
                        case 8:
                            value = unchecked((uint)Marshal.ReadInt64(_propBuf, 0));
                            return true;
                        default:
                            continue;
                    }
                }
                catch (Exception)
                {
                    continue;
                }
            }
            return false;
        }

        // ------------------------------------------------------------------
        // Address extraction
        // ------------------------------------------------------------------

        private static string[] ExtractIpv4(string queryResults)
        {
            if (string.IsNullOrEmpty(queryResults))
            {
                return EmptyStrings;
            }

            List<string> found = null;
            try
            {
                for (Match m = Ipv4Regex.Match(queryResults); m.Success; m = m.NextMatch())
                {
                    string candidate = m.Value;
                    if (!IsValidIpv4(candidate))
                    {
                        continue;
                    }
                    if (found == null)
                    {
                        found = new List<string>(4);
                    }
                    if (!found.Contains(candidate))
                    {
                        found.Add(candidate);
                    }
                }
            }
            catch (Exception)
            {
            }

            return found == null ? EmptyStrings : found.ToArray();
        }

        private static bool IsValidIpv4(string text)
        {
            string[] parts = text.Split('.');
            if (parts.Length != 4)
            {
                return false;
            }
            for (int i = 0; i < parts.Length; i++)
            {
                int octet;
                if (!int.TryParse(parts[i], out octet) || octet < 0 || octet > 255)
                {
                    return false;
                }
            }
            return true;
        }

        private static string[] ExtractIpv6(string queryResults)
        {
            if (string.IsNullOrEmpty(queryResults))
            {
                return EmptyStrings;
            }

            List<string> found = null;
            try
            {
                string[] tokens = queryResults.Split(';');
                for (int t = 0; t < tokens.Length; t++)
                {
                    string token = tokens[t].Trim();
                    if (token.Length < 3 || token.IndexOf(':') < 0)
                    {
                        continue;
                    }
                    int colons = 0;
                    bool ok = true;
                    for (int c = 0; c < token.Length; c++)
                    {
                        char ch = token[c];
                        if (ch == ':')
                        {
                            colons++;
                            continue;
                        }
                        if (ch == '.')
                        {
                            continue;
                        }
                        bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
                        if (!hex)
                        {
                            ok = false;
                            break;
                        }
                    }
                    if (!ok || colons < 2)
                    {
                        continue;
                    }
                    if (found == null)
                    {
                        found = new List<string>(2);
                    }
                    if (!found.Contains(token))
                    {
                        found.Add(token);
                    }
                }
            }
            catch (Exception)
            {
            }

            return found == null ? EmptyStrings : found.ToArray();
        }
    }
}
