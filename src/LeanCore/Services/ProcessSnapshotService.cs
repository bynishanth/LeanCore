using System.Runtime.InteropServices;
using System.Text;

namespace LeanCore.Services;

public interface IProcessProvider
{
    IReadOnlyList<ProcessSnapshot> CaptureSnapshots(IReadOnlySet<uint> activeAudioPids);
    double CaptureSystemCpuPercent();
}

public interface IMemoryStatusProvider
{
    (uint MemoryLoadPercent, ulong TotalRamMb, ulong AvailableRamMb) GetMemoryStatus();
}

public sealed class Win32MemoryStatusProvider : IMemoryStatusProvider
{
    public (uint MemoryLoadPercent, ulong TotalRamMb, ulong AvailableRamMb) GetMemoryStatus()
    {
        var mem = new NativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>()
        };
        if (!NativeMethods.GlobalMemoryStatusEx(ref mem))
        {
            return (0, 0, 0);
        }

        ulong totalMb = mem.ullTotalPhys / (1024UL * 1024UL);
        ulong availMb = mem.ullAvailPhys / (1024UL * 1024UL);
        return (mem.dwMemoryLoad, totalMb, availMb);
    }
}

public sealed unsafe class Win32ProcessProvider : IProcessProvider
{
    private sealed class CachedStaticMeta
    {
        public long CreationTime;
        public uint SessionId;
        public string ExecutablePath = string.Empty;
        public string AccountSid = string.Empty;
        public string AccountName = string.Empty;
        public bool IsSystemOrServiceAccount;
    }

    private sealed class CpuSample
    {
        public long CreationTime;
        public long TotalKernelPlusUser;
        public long TimestampTicks;
    }

    private readonly Dictionary<uint, CachedStaticMeta> _metaCache = new();
    private readonly Dictionary<uint, CpuSample> _cpuSamples = new();
    private readonly HashSet<uint> _visibleNonMinimizedPids = new();
    private readonly HashSet<uint> _minimizedPids = new();
    private readonly HashSet<uint> _seenPids = new();
    private readonly StringBuilder _nameBuilder = new(128);
    private readonly StringBuilder _domainBuilder = new(128);
    private readonly int _processorCount = Math.Max(1, Environment.ProcessorCount);

    private long _prevSysIdle;
    private long _prevSysKernel;
    private long _prevSysUser;
    private bool _hasPrevSysTimes;

    public double CaptureSystemCpuPercent()
    {
        if (!NativeMethods.GetSystemTimes(out long idle, out long kernel, out long user))
        {
            return 0.0;
        }

        if (!_hasPrevSysTimes)
        {
            _prevSysIdle = idle;
            _prevSysKernel = kernel;
            _prevSysUser = user;
            _hasPrevSysTimes = true;
            return 0.0;
        }

        long deltaIdle = idle - _prevSysIdle;
        long deltaKernel = kernel - _prevSysKernel;
        long deltaUser = user - _prevSysUser;

        _prevSysIdle = idle;
        _prevSysKernel = kernel;
        _prevSysUser = user;

        long total = deltaKernel + deltaUser;
        if (total <= 0) return 0.0;

        long busy = total - deltaIdle;
        double pct = (double)busy / total * 100.0;
        return Math.Clamp(pct, 0.0, 100.0);
    }

    public IReadOnlyList<ProcessSnapshot> CaptureSnapshots(IReadOnlySet<uint> activeAudioPids)
    {
        CaptureWindowVisibility();

        var results = new List<ProcessSnapshot>(192);
        _seenPids.Clear();

        IntPtr snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return results;
        }

        long nowUtcTicks = DateTime.UtcNow.Ticks;

        try
        {
            var entry = new NativeMethods.PROCESSENTRY32W
            {
                dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32W>()
            };

            if (!NativeMethods.Process32FirstW(snapshot, ref entry))
            {
                return results;
            }

            do
            {
                uint pid = entry.th32ProcessID;
                _seenPids.Add(pid);
                string exeName = new string(entry.szExeFile);

                if (pid <= 4)
                {
                    results.Add(new ProcessSnapshot
                    {
                        Pid = pid,
                        ParentPid = entry.th32ParentProcessID,
                        SessionId = 0,
                        ProcessName = exeName,
                        ExecutablePath = string.Empty,
                        AccountSid = "S-1-5-18",
                        AccountName = "SYSTEM",
                        IsSystemOrServiceAccount = true,
                        HasVisibleWindow = false,
                        IsMinimized = false,
                        IsPlayingAudio = false,
                        WorkingSetBytes = 0,
                        CpuPercent = 0,
                        CreationTimeUtcFileTime = 0
                    });
                    continue;
                }

                results.Add(BuildSnapshot(pid, entry.th32ParentProcessID, exeName, nowUtcTicks, activeAudioPids));
            }
            while (NativeMethods.Process32NextW(snapshot, ref entry));
        }
        finally
        {
            NativeMethods.CloseHandle(snapshot);
        }

        PruneExited(_metaCache, _seenPids);
        PruneExited(_cpuSamples, _seenPids);

        return results;
    }

    private ProcessSnapshot BuildSnapshot(
        uint pid,
        uint parentPid,
        string exeName,
        long nowUtcTicks,
        IReadOnlySet<uint> activeAudioPids)
    {
        NativeMethods.ProcessIdToSessionId(pid, out uint sessionId);

        long creationTime = 0;
        long workingSetBytes = 0;
        double cpuPercent = 0;
        string exePath = string.Empty;
        string accountSid = string.Empty;
        string accountName = string.Empty;
        bool isSystemOrService = false;

        IntPtr hProcess = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess != IntPtr.Zero)
        {
            try
            {
                if (NativeMethods.GetProcessTimes(hProcess, out long cTime, out _, out long kTime, out long uTime))
                {
                    creationTime = cTime;
                    long totalProcTime = kTime + uTime;

                    if (_cpuSamples.TryGetValue(pid, out CpuSample? prev) && prev.CreationTime == creationTime)
                    {
                        long elapsedTicks = nowUtcTicks - prev.TimestampTicks;
                        if (elapsedTicks > 0)
                        {
                            long deltaProc = totalProcTime - prev.TotalKernelPlusUser;
                            if (deltaProc >= 0)
                            {
                                cpuPercent = Math.Clamp((double)deltaProc / (elapsedTicks * _processorCount) * 100.0, 0.0, 100.0);
                            }
                        }
                        prev.TotalKernelPlusUser = totalProcTime;
                        prev.TimestampTicks = nowUtcTicks;
                    }
                    else
                    {
                        _cpuSamples[pid] = new CpuSample
                        {
                            CreationTime = creationTime,
                            TotalKernelPlusUser = totalProcTime,
                            TimestampTicks = nowUtcTicks
                        };
                    }
                }

                var memCounters = new NativeMethods.PROCESS_MEMORY_COUNTERS_EX
                {
                    cb = (uint)Marshal.SizeOf<NativeMethods.PROCESS_MEMORY_COUNTERS_EX>()
                };
                if (NativeMethods.GetProcessMemoryInfo(hProcess, out memCounters, memCounters.cb))
                {
                    workingSetBytes = (long)memCounters.WorkingSetSize;
                }

                if (_metaCache.TryGetValue(pid, out CachedStaticMeta? cached) && cached.CreationTime == creationTime)
                {
                    exePath = cached.ExecutablePath;
                    accountSid = cached.AccountSid;
                    accountName = cached.AccountName;
                    isSystemOrService = cached.IsSystemOrServiceAccount;
                }
                else
                {
                    exePath = QueryExecutablePath(hProcess);
                    (accountSid, accountName, isSystemOrService) = QueryTokenAccount(hProcess);

                    _metaCache[pid] = new CachedStaticMeta
                    {
                        CreationTime = creationTime,
                        SessionId = sessionId,
                        ExecutablePath = exePath,
                        AccountSid = accountSid,
                        AccountName = accountName,
                        IsSystemOrServiceAccount = isSystemOrService
                    };
                }
            }
            finally
            {
                NativeMethods.CloseHandle(hProcess);
            }
        }
        else
        {
            isSystemOrService = sessionId == 0;
        }

        bool hasNonMinimized = _visibleNonMinimizedPids.Contains(pid);
        bool hasMinimized = _minimizedPids.Contains(pid);

        return new ProcessSnapshot
        {
            Pid = pid,
            ParentPid = parentPid,
            SessionId = sessionId,
            ProcessName = exeName,
            ExecutablePath = exePath,
            AccountSid = accountSid,
            AccountName = accountName,
            IsSystemOrServiceAccount = isSystemOrService,
            HasVisibleWindow = hasNonMinimized || hasMinimized,
            IsMinimized = hasMinimized && !hasNonMinimized,
            IsPlayingAudio = activeAudioPids.Contains(pid),
            WorkingSetBytes = workingSetBytes,
            CpuPercent = cpuPercent,
            CreationTimeUtcFileTime = creationTime
        };
    }

    private void CaptureWindowVisibility()
    {
        _visibleNonMinimizedPids.Clear();
        _minimizedPids.Clear();

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;

            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0)
            {
                if (cloaked == 1) return true;
            }

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return true;

            if (NativeMethods.IsIconic(hwnd))
            {
                _minimizedPids.Add(pid);
            }
            else
            {
                _visibleNonMinimizedPids.Add(pid);
            }

            return true;
        }, IntPtr.Zero);
    }

    private static string QueryExecutablePath(IntPtr hProcess)
    {
        char* buffer = stackalloc char[1024];
        uint size = 1024;
        if (NativeMethods.QueryFullProcessImageNameW(hProcess, 0, buffer, ref size) && size > 0)
        {
            return new string(buffer, 0, (int)size);
        }

        return string.Empty;
    }

    private (string Sid, string AccountName, bool IsSystemOrService) QueryTokenAccount(IntPtr hProcess)
    {
        if (!NativeMethods.OpenProcessToken(hProcess, NativeMethods.TOKEN_QUERY, out IntPtr token))
        {
            return (string.Empty, string.Empty, false);
        }

        IntPtr tokenInfo = IntPtr.Zero;
        IntPtr stringSidPtr = IntPtr.Zero;
        try
        {
            NativeMethods.GetTokenInformation(token, NativeMethods.TokenUser, IntPtr.Zero, 0, out uint needed);
            if (needed == 0) return (string.Empty, string.Empty, false);

            tokenInfo = Marshal.AllocHGlobal((int)needed);
            if (!NativeMethods.GetTokenInformation(token, NativeMethods.TokenUser, tokenInfo, needed, out _))
            {
                return (string.Empty, string.Empty, false);
            }

            IntPtr sidPtr = Marshal.ReadIntPtr(tokenInfo);
            string sidStr = string.Empty;
            if (NativeMethods.ConvertSidToStringSidW(sidPtr, out stringSidPtr) && stringSidPtr != IntPtr.Zero)
            {
                sidStr = Marshal.PtrToStringUni(stringSidPtr) ?? string.Empty;
            }

            _nameBuilder.Clear();
            _domainBuilder.Clear();
            uint nameCap = (uint)_nameBuilder.Capacity;
            uint domainCap = (uint)_domainBuilder.Capacity;
            string accountFull = string.Empty;

            if (NativeMethods.LookupAccountSidW(null, sidPtr, _nameBuilder, ref nameCap, _domainBuilder, ref domainCap, out _))
            {
                accountFull = _domainBuilder.Length > 0
                    ? $"{_domainBuilder}\\{_nameBuilder}"
                    : _nameBuilder.ToString();
            }

            bool isSys = sidStr is "S-1-5-18" or "S-1-5-19" or "S-1-5-20"
                         || sidStr.StartsWith("S-1-5-80-", StringComparison.OrdinalIgnoreCase)
                         || sidStr.StartsWith("S-1-5-90-", StringComparison.OrdinalIgnoreCase)
                         || sidStr.StartsWith("S-1-5-96-", StringComparison.OrdinalIgnoreCase)
                         || accountFull.StartsWith("NT AUTHORITY\\", StringComparison.OrdinalIgnoreCase)
                         || accountFull.StartsWith("NT SERVICE\\", StringComparison.OrdinalIgnoreCase);

            return (sidStr, accountFull, isSys);
        }
        finally
        {
            if (stringSidPtr != IntPtr.Zero) NativeMethods.LocalFree(stringSidPtr);
            if (tokenInfo != IntPtr.Zero) Marshal.FreeHGlobal(tokenInfo);
            NativeMethods.CloseHandle(token);
        }
    }

    private static void PruneExited<T>(Dictionary<uint, T> dict, HashSet<uint> activePids)
    {
        if (dict.Count == 0) return;

        List<uint>? toRemove = null;
        foreach (uint key in dict.Keys)
        {
            if (!activePids.Contains(key))
            {
                toRemove ??= new List<uint>();
                toRemove.Add(key);
            }
        }

        if (toRemove != null)
        {
            foreach (uint key in toRemove)
            {
                dict.Remove(key);
            }
        }
    }
}
