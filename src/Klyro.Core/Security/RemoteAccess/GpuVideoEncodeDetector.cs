using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Klyro.Core.Security.RemoteAccess;

public sealed record GpuVideoEncodeSample(
    int ProcessId,
    string ProcessName,
    string EngineName,
    double UtilizationPercent,
    long RunningTimeTicks);

public interface IGpuVideoEncodeProvider
{
    IReadOnlyList<GpuVideoEncodeSample> CollectSamples();
}

/// <summary>
/// Live non-admin Windows GPU hardware video-encoder monitor using native pdh.dll.
/// Tracks NVIDIA (engtype_VideoEncode), AMD Radeon (engtype_Video Codec*), and Intel (engtype_VideoEncode)
/// engine utilization and monotonic running-time counters per PID without administrator privileges.
/// </summary>
public sealed class SystemGpuVideoEncodeProvider : IGpuVideoEncodeProvider, IDisposable
{
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_FMT_LARGE = 0x00000400;
    private const uint PDH_MORE_DATA = 0x800007D2;

    private static readonly Regex PidEngineRegex = new(
        @"^pid_(?<pid>\d+)_.*_engtype_(?<eng>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_DOUBLE
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_LARGE
    {
        public uint CStatus;
        public long LargeValue;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PDH_FMT_COUNTERVALUE_ITEM_DOUBLE
    {
        public IntPtr szName;
        public PDH_FMT_COUNTERVALUE_DOUBLE FmtValue;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PDH_FMT_COUNTERVALUE_ITEM_LARGE
    {
        public IntPtr szName;
        public PDH_FMT_COUNTERVALUE_LARGE FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(
        IntPtr hCounter,
        uint dwFormat,
        ref uint lpdwBufferSize,
        ref uint lpdwItemCount,
        IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);

    private readonly object _pdhLock = new();
    private IntPtr _query = IntPtr.Zero;
    private IntPtr _videoEncodeUtilCounter = IntPtr.Zero;
    private IntPtr _videoCodecUtilCounter = IntPtr.Zero;
    private IntPtr _videoCodecNoSpaceUtilCounter = IntPtr.Zero;
    private IntPtr _videoEncodeTimeCounter = IntPtr.Zero;
    private IntPtr _videoCodecTimeCounter = IntPtr.Zero;
    private IntPtr _videoCodecNoSpaceTimeCounter = IntPtr.Zero;
    private bool _initialized;
    private bool _disposed;

    public IReadOnlyList<GpuVideoEncodeSample> CollectSamples()
    {
        var results = new List<GpuVideoEncodeSample>();
        if (!OperatingSystem.IsWindows()) return results;

        lock (_pdhLock)
        {
            if (_disposed) return results;

            if (!_initialized)
            {
                InitializeQuery();
                _initialized = true;
            }

            if (_query == IntPtr.Zero) return results;

            try
            {
                if (PdhCollectQueryData(_query) != 0)
                {
                    return results;
                }

                var utilByKey = new Dictionary<(int Pid, string Engine), double>();
                var ticksByKey = new Dictionary<(int Pid, string Engine), long>();

                ReadDoubleArray(_videoEncodeUtilCounter, utilByKey);
                ReadDoubleArray(_videoCodecUtilCounter, utilByKey);
                ReadDoubleArray(_videoCodecNoSpaceUtilCounter, utilByKey);
                ReadLargeArray(_videoEncodeTimeCounter, ticksByKey);
                ReadLargeArray(_videoCodecTimeCounter, ticksByKey);
                ReadLargeArray(_videoCodecNoSpaceTimeCounter, ticksByKey);

                var allKeys = new HashSet<(int Pid, string Engine)>(utilByKey.Keys);
                allKeys.UnionWith(ticksByKey.Keys);

                if (allKeys.Count == 0) return results;

                var procNameCache = new Dictionary<int, string>();
                foreach (var (pid, engine) in allKeys)
                {
                    if (pid <= 4) continue;

                    if (!procNameCache.TryGetValue(pid, out string? procName))
                    {
                        try
                        {
                            using var proc = Process.GetProcessById(pid);
                            procName = proc.ProcessName;
                        }
                        catch
                        {
                            procName = string.Empty;
                        }
                        procNameCache[pid] = procName;
                    }

                    if (string.IsNullOrWhiteSpace(procName)) continue;

                    utilByKey.TryGetValue((pid, engine), out double util);
                    ticksByKey.TryGetValue((pid, engine), out long ticks);

                    results.Add(new GpuVideoEncodeSample(pid, procName, engine, util, ticks));
                }
            }
            catch { }
        }

        return results;
    }

    private void InitializeQuery()
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0 || _query == IntPtr.Zero)
            {
                _query = IntPtr.Zero;
                return;
            }

            PdhAddEnglishCounterW(_query, @"\GPU Engine(*engtype_VideoEncode*)\Utilization Percentage", IntPtr.Zero, out _videoEncodeUtilCounter);
            PdhAddEnglishCounterW(_query, @"\GPU Engine(*engtype_Video Codec*)\Utilization Percentage", IntPtr.Zero, out _videoCodecUtilCounter);
            PdhAddEnglishCounterW(_query, @"\GPU Engine(*engtype_VideoCodec*)\Utilization Percentage", IntPtr.Zero, out _videoCodecNoSpaceUtilCounter);
            PdhAddEnglishCounterW(_query, @"\GPU Engine(*engtype_VideoEncode*)\Running Time", IntPtr.Zero, out _videoEncodeTimeCounter);
            PdhAddEnglishCounterW(_query, @"\GPU Engine(*engtype_Video Codec*)\Running Time", IntPtr.Zero, out _videoCodecTimeCounter);
            PdhAddEnglishCounterW(_query, @"\GPU Engine(*engtype_VideoCodec*)\Running Time", IntPtr.Zero, out _videoCodecNoSpaceTimeCounter);

            // Prime baseline sample for rate counters
            PdhCollectQueryData(_query);
        }
        catch
        {
            if (_query != IntPtr.Zero)
            {
                try { PdhCloseQuery(_query); } catch { }
                _query = IntPtr.Zero;
            }
        }
    }

    private static void ReadDoubleArray(IntPtr counter, Dictionary<(int Pid, string Engine), double> map)
    {
        if (counter == IntPtr.Zero) return;

        uint bufSize = 0;
        uint itemCount = 0;
        uint status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, IntPtr.Zero);
        if (status != PDH_MORE_DATA || bufSize == 0) return;

        IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, buf);
            if (status != 0) return;

            int stride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>();
            for (int i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM_DOUBLE>(IntPtr.Add(buf, i * stride));
                if (item.FmtValue.CStatus != 0 || item.szName == IntPtr.Zero) continue;

                string? instName = Marshal.PtrToStringUni(item.szName);
                if (TryParseInstance(instName, out int pid, out string engine))
                {
                    var key = (pid, engine);
                    if (!map.TryGetValue(key, out double existing) || item.FmtValue.DoubleValue > existing)
                    {
                        map[key] = item.FmtValue.DoubleValue;
                    }
                }
            }
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static void ReadLargeArray(IntPtr counter, Dictionary<(int Pid, string Engine), long> map)
    {
        if (counter == IntPtr.Zero) return;

        uint bufSize = 0;
        uint itemCount = 0;
        uint status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_LARGE, ref bufSize, ref itemCount, IntPtr.Zero);
        if (status != PDH_MORE_DATA || bufSize == 0) return;

        IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_LARGE, ref bufSize, ref itemCount, buf);
            if (status != 0) return;

            int stride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM_LARGE>();
            for (int i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM_LARGE>(IntPtr.Add(buf, i * stride));
                if (item.FmtValue.CStatus != 0 || item.szName == IntPtr.Zero) continue;

                string? instName = Marshal.PtrToStringUni(item.szName);
                if (TryParseInstance(instName, out int pid, out string engine))
                {
                    var key = (pid, engine);
                    if (!map.TryGetValue(key, out long existing) || item.FmtValue.LargeValue > existing)
                    {
                        map[key] = item.FmtValue.LargeValue;
                    }
                }
            }
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static bool TryParseInstance(string? instName, out int pid, out string engine)
    {
        pid = 0;
        engine = string.Empty;
        if (string.IsNullOrWhiteSpace(instName)) return false;

        var m = PidEngineRegex.Match(instName);
        if (!m.Success) return false;

        if (!int.TryParse(m.Groups["pid"].Value, out pid) || pid <= 4) return false;
        engine = m.Groups["eng"].Value.Trim();
        return !string.IsNullOrWhiteSpace(engine);
    }

    public void Dispose()
    {
        lock (_pdhLock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_query != IntPtr.Zero)
            {
                try { PdhCloseQuery(_query); } catch { }
                _query = IntPtr.Zero;
            }
        }
    }
}

/// <summary>
/// Layer 3: Universal behavior-based screen-recording &amp; hardware video-streaming detector.
/// Flags any external non-whitelisted process (including NVIDIA ShadowPlay, AMD ReLive, vivo Office Kit,
/// or unknown/renamed recorders) that performs sustained GPU hardware video encoding across 2 consecutive ticks,
/// while guaranteeing zero false positives on idle GPU overlays (0% utilization).
/// </summary>
public sealed class GpuVideoEncodeDetector : IDisposable
{
    // Sustained thresholds (2 consecutive ticks of >= 3% utilization OR >= 40ms of hardware encode work)
    private const double MinActiveUtilizationPercent = 3.0;
    private const long MinActiveRunningTimeDeltaTicks = 400_000; // 40ms in 100ns ticks
    private const int RequiredConsecutiveActiveTicks = 2;

    private static readonly HashSet<string> WhitelistedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "system",
        "idle",
        "dwm",
        "csrss",
        "explorer",
        "klyro.app",
        "msedgewebview2",
        "chrome",
        "msedge",
        "firefox",
        "brave",
        "searchhost",
        "shellexperiencehost",
        "startmenuexperiencehost",
        "textinputhost",
        "runtimebroker",
        "svchost",
        "audiodg",
        "applicationframehost",
        "antigravity",
        "code"
    };

    private readonly IGpuVideoEncodeProvider _provider;
    private readonly Dictionary<(int Pid, string Engine), long> _previousTicks = new();
    private readonly Dictionary<int, int> _consecutiveActiveCounts = new();

    public GpuVideoEncodeDetector(IGpuVideoEncodeProvider? provider = null)
    {
        _provider = provider ?? new SystemGpuVideoEncodeProvider();
    }

    public RemoteAccessDetectionResult Evaluate()
    {
        try
        {
            int selfPid = Environment.ProcessId;
            var samples = _provider.CollectSamples();
            var activePidsThisTick = new HashSet<int>();
            GpuVideoEncodeSample? offendingSample = null;

            foreach (var sample in samples)
            {
                if (sample.ProcessId <= 4 || sample.ProcessId == selfPid) continue;
                if (WhitelistedProcesses.Contains(sample.ProcessName)) continue;

                var key = (sample.ProcessId, sample.EngineName);
                long deltaTicks = 0;
                if (_previousTicks.TryGetValue(key, out long prevTicks) && sample.RunningTimeTicks > prevTicks)
                {
                    deltaTicks = sample.RunningTimeTicks - prevTicks;
                }
                _previousTicks[key] = sample.RunningTimeTicks;

                bool isEncodingNow = sample.UtilizationPercent >= MinActiveUtilizationPercent ||
                                     deltaTicks >= MinActiveRunningTimeDeltaTicks;

                if (isEncodingNow)
                {
                    activePidsThisTick.Add(sample.ProcessId);
                    int streak = _consecutiveActiveCounts.TryGetValue(sample.ProcessId, out int cur) ? cur + 1 : 1;
                    _consecutiveActiveCounts[sample.ProcessId] = streak;

                    if (streak >= RequiredConsecutiveActiveTicks && offendingSample == null)
                    {
                        offendingSample = sample;
                    }
                }
            }

            // Reset streaks for processes that stopped encoding
            var stalePids = _consecutiveActiveCounts.Keys.Where(pid => !activePidsThisTick.Contains(pid)).ToList();
            foreach (var pid in stalePids)
            {
                _consecutiveActiveCounts.Remove(pid);
            }

            if (offendingSample != null)
            {
                return new RemoteAccessDetectionResult
                {
                    Decision = SecurityPolicyDecision.ConfirmedViolation,
                    Category = DetectionCategory.ScreenRecording,
                    Classification = EvidenceClassification.ActiveProcess,
                    ClientName = offendingSample.ProcessName,
                    Details = $"Active GPU hardware screen recording or video streaming detected ({offendingSample.ProcessName} using {offendingSample.EngineName}). Stop recording or remote streaming to continue.",
                    DetectedProcesses = new[] { offendingSample.ProcessName },
                    Timestamp = DateTimeOffset.UtcNow
                };
            }

            return RemoteAccessDetectionResult.ClearResult();
        }
        catch
        {
            // Never falsely block if PDH counters are temporarily unavailable
            return RemoteAccessDetectionResult.ClearResult();
        }
    }

    public void Dispose()
    {
        if (_provider is IDisposable d)
        {
            d.Dispose();
        }
    }
}
