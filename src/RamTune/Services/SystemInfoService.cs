using System.Diagnostics;
using System.Runtime.InteropServices;
using RamTune.Interop;
using RamTune.Models;

namespace RamTune.Services;

public readonly record struct TrimOutcome(bool Success, long BeforeBytes, long AfterBytes, string? Error)
{
    public long FreedBytes => Math.Max(0, BeforeBytes - AfterBytes);
}

public static class SystemInfoService
{
    private static readonly object ProcessPathCacheLock = new();
    private static readonly Dictionary<int, (long StartTimeTicks, string? Path)> ProcessPathCache = new();
    private static DateTime _lastProcessPathCachePruneUtc = DateTime.MinValue;

    public readonly record struct PrivilegeResult(bool Enabled, int Win32Error);

    public readonly record struct RequiredPrivilegeStatus(
        PrivilegeResult DebugPrivilege,
        PrivilegeResult ProfileSingleProcessPrivilege)
    {
        public bool AllEnabled => DebugPrivilege.Enabled && ProfileSingleProcessPrivilege.Enabled;
    }

    public static RequiredPrivilegeStatus EnableRequiredPrivileges()
    {
        var status = new RequiredPrivilegeStatus(
            TryEnablePrivilege("SeDebugPrivilege"),
            TryEnablePrivilege("SeProfileSingleProcessPrivilege"));

        if (!status.AllEnabled)
        {
            try
            {
                string logDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RamTune");
                Directory.CreateDirectory(logDirectory);
                File.AppendAllText(Path.Combine(logDirectory, "privileges.log"),
                    $"[{DateTimeOffset.Now:O}] SeDebugPrivilege enabled={status.DebugPrivilege.Enabled} error={status.DebugPrivilege.Win32Error}; " +
                    $"SeProfileSingleProcessPrivilege enabled={status.ProfileSingleProcessPrivilege.Enabled} error={status.ProfileSingleProcessPrivilege.Win32Error}{Environment.NewLine}");
            }
            catch
            {
                // Отсутствие диагностического лога не должно мешать запуску приложения.
            }
        }

        return status;
    }

    private static PrivilegeResult TryEnablePrivilege(string name)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!NativeMethods.OpenProcessToken(Process.GetCurrentProcess().Handle,
                    NativeMethods.TOKEN_ADJUST_PRIVILEGES | NativeMethods.TOKEN_QUERY, out token))
                return new PrivilegeResult(false, Marshal.GetLastWin32Error());

            if (!NativeMethods.LookupPrivilegeValue(null, name, out var luid))
                return new PrivilegeResult(false, Marshal.GetLastWin32Error());

            var tp = new NativeMethods.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = NativeMethods.SE_PRIVILEGE_ENABLED
            };

            if (!NativeMethods.AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
                return new PrivilegeResult(false, Marshal.GetLastWin32Error());

            // AdjustTokenPrivileges может вернуть TRUE, даже если токен не содержит привилегию.
            int error = Marshal.GetLastWin32Error();
            const int ErrorNotAllAssigned = 1300;
            return new PrivilegeResult(error != ErrorNotAllAssigned, error);
        }
        catch
        {
            return new PrivilegeResult(false, Marshal.GetLastWin32Error());
        }
        finally
        {
            if (token != IntPtr.Zero) NativeMethods.CloseHandle(token);
        }
    }

    public static MemorySnapshot GetMemorySnapshot()
    {
        var mem = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        if (!NativeMethods.GlobalMemoryStatusEx(ref mem))
            return new MemorySnapshot();

        long cache = 0, commitUsed = 0, commitLimit = 0;
        int processCount = 0, threadCount = 0;
        var pi = new NativeMethods.PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<NativeMethods.PERFORMANCE_INFORMATION>() };
        if (NativeMethods.GetPerformanceInfo(ref pi, pi.cb))
        {
            long pageSize = (long)pi.PageSize.ToUInt64();
            cache = (long)pi.SystemCache.ToUInt64() * pageSize;
            commitUsed = (long)pi.CommitTotal.ToUInt64() * pageSize;
            commitLimit = (long)pi.CommitLimit.ToUInt64() * pageSize;
            processCount = (int)pi.ProcessCount;
            threadCount = (int)pi.ThreadCount;
        }

        return new MemorySnapshot
        {
            TotalBytes = (long)mem.ullTotalPhys,
            AvailableBytes = (long)mem.ullAvailPhys,
            SystemCacheBytes = Math.Max(0, cache),
            CommitUsedBytes = Math.Max(0, commitUsed),
            CommitLimitBytes = Math.Max(0, commitLimit),
            ProcessCount = processCount,
            ThreadCount = threadCount,
            Timestamp = DateTime.Now
        };
    }

    public static int GetForegroundProcessId()
    {
        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return 0;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            return (int)pid;
        }
        catch
        {
            return 0;
        }
    }

    public static string? TryGetProcessPath(int pid)
    {
        IntPtr h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            return QueryPathFromHandle(h);
        }
        finally
        {
            NativeMethods.CloseHandle(h);
        }
    }

    private static string? QueryPathFromHandle(IntPtr h)
    {
        var sb = new StringBuilder(1024);
        int len = sb.Capacity;
        if (!NativeMethods.QueryFullProcessImageName(h, 0, sb, ref len)) return null;
        return sb.ToString(0, len);
    }

    private static HashSet<int> GetVisibleWindowProcessIds()
    {
        var processIds = new HashSet<int>();
        try
        {
            NativeMethods.EnumWindows((hWnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hWnd)) return true;
                NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid > 0) processIds.Add((int)pid);
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // При сбое перечисления окон классификация продолжится без оконных признаков.
        }
        return processIds;
    }

    public static List<RawProcess> EnumerateProcesses()
    {
        var list = new List<RawProcess>(256);
        var visibleWindowPids = GetVisibleWindowProcessIds();
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return list;
        }

        foreach (var p in processes)
        {
            try
            {
                int pid = p.Id;
                string name = p.ProcessName;
                long startTimeTicks = 0;
                try { startTimeTicks = p.StartTime.ToUniversalTime().Ticks; } catch { }

                string? path = null;
                bool pathCached = false;
                if (startTimeTicks > 0)
                {
                    lock (ProcessPathCacheLock)
                    {
                        if (ProcessPathCache.TryGetValue(pid, out var cached) && cached.StartTimeTicks == startTimeTicks)
                        {
                            path = cached.Path;
                            pathCached = true;
                        }
                    }
                }
                if (!pathCached)
                {
                    path = TryGetProcessPath(pid);
                    if (startTimeTicks > 0)
                    {
                        lock (ProcessPathCacheLock)
                            ProcessPathCache[pid] = (startTimeTicks, path);
                    }
                }

                long ws = 0, priv = 0;
                try { ws = p.WorkingSet64; } catch { }
                try { priv = p.PrivateMemorySize64; } catch { }
                bool hasWindow = visibleWindowPids.Contains(pid);
                list.Add(new RawProcess(pid, name, name + ".exe", path, Math.Max(0, ws), Math.Max(0, priv), startTimeTicks, hasWindow));
            }
            catch
            {
                // Процесс завершился во время перечисления.
            }
            finally
            {
                p.Dispose();
            }
        }

        // Не создаём дополнительный HashSet на каждом опросе: очистка кэша редкая и ограниченная.
        if (ProcessPathCache.Count > 2048 &&
            (DateTime.UtcNow - _lastProcessPathCachePruneUtc) > TimeSpan.FromMinutes(5))
        {
            lock (ProcessPathCacheLock)
            {
                var activePids = new HashSet<int>(list.Select(p => p.Pid));
                foreach (var stalePid in ProcessPathCache.Keys.Where(pid => !activePids.Contains(pid)).ToArray())
                    ProcessPathCache.Remove(stalePid);
                _lastProcessPathCachePruneUtc = DateTime.UtcNow;
            }
        }

        return list;
    }

    public static Dictionary<int, int> GetParentProcessMap()
    {
        var map = new Dictionary<int, int>();
        IntPtr snap = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == NativeMethods.INVALID_HANDLE_VALUE) return map;
        try
        {
            var entry = new NativeMethods.PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32W>() };
            if (!NativeMethods.Process32First(snap, ref entry)) return map;
            do
            {
                map[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
            } while (NativeMethods.Process32Next(snap, ref entry));
        }
        finally
        {
            NativeMethods.CloseHandle(snap);
        }
        return map;
    }

    public static HashSet<int> GetAncestorPids(int pid)
    {
        var result = new HashSet<int>();
        var map = GetParentProcessMap();
        int current = pid;
        for (int i = 0; i < 64; i++)
        {
            if (!map.TryGetValue(current, out int parent) || parent <= 0 || parent == current) break;
            if (!result.Add(parent)) break;
            current = parent;
        }
        return result;
    }

    public static bool CanOpenForTrim(int pid)
    {
        IntPtr h = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_QUERY_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_QUOTA,
            false, pid);
        if (h == IntPtr.Zero) return false;
        NativeMethods.CloseHandle(h);
        return true;
    }

    public static TrimOutcome TrimProcess(
        int pid,
        string? expectedExeName,
        string? expectedPath,
        long expectedStartTimeUtcTicks)
    {
        if (!ProcessSafetyPolicy.HasVerifiedIdentity(pid, expectedExeName, expectedPath, expectedStartTimeUtcTicks))
            return new TrimOutcome(false, 0, 0, "не удалось безопасно проверить идентичность процесса");

        IntPtr h = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_QUERY_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_QUOTA,
            false, pid);
        if (h == IntPtr.Zero)
            return new TrimOutcome(false, 0, 0, "нет доступа к процессу");

        try
        {
            // Сверяем время создания и путь по тому же native handle, через который будет выполнен EmptyWorkingSet.
            if (!NativeMethods.GetProcessTimes(h, out var creationTime, out _, out _, out _))
                return new TrimOutcome(false, 0, 0, "не удалось проверить время запуска процесса");

            long creationFileTime = ((long)(uint)creationTime.dwHighDateTime << 32) | (uint)creationTime.dwLowDateTime;
            long actualStartTimeTicks;
            try
            {
                actualStartTimeTicks = DateTime.FromFileTimeUtc(creationFileTime).Ticks;
            }
            catch (ArgumentOutOfRangeException)
            {
                return new TrimOutcome(false, 0, 0, "Windows вернула некорректное время запуска процесса");
            }

            if (actualStartTimeTicks != expectedStartTimeUtcTicks)
                return new TrimOutcome(false, 0, 0, "PID уже принадлежит другому экземпляру процесса");

            string? image = QueryPathFromHandle(h);
            if (string.IsNullOrWhiteSpace(image) ||
                !string.Equals(Path.GetFullPath(image), Path.GetFullPath(expectedPath!), StringComparison.OrdinalIgnoreCase))
                return new TrimOutcome(false, 0, 0, "путь процесса изменился или не может быть проверен");

            if (!TryGetMemoryCounters(h, out var before))
                return new TrimOutcome(false, 0, 0, "не удалось прочитать память процесса");

            if (!NativeMethods.EmptyWorkingSet(h))
                return new TrimOutcome(false, (long)before.WorkingSetSize, (long)before.WorkingSetSize, "Windows отклонила операцию");

            Thread.Sleep(20);
            TryGetMemoryCounters(h, out var after);
            return new TrimOutcome(true, (long)before.WorkingSetSize, (long)after.WorkingSetSize, null);
        }
        finally
        {
            NativeMethods.CloseHandle(h);
        }
    }

    private static bool TryGetMemoryCounters(IntPtr h, out NativeMethods.PROCESS_MEMORY_COUNTERS_EX counters)
    {
        counters = new NativeMethods.PROCESS_MEMORY_COUNTERS_EX
        {
            cb = (uint)Marshal.SizeOf<NativeMethods.PROCESS_MEMORY_COUNTERS_EX>()
        };
        return NativeMethods.GetProcessMemoryInfo(h, out counters, counters.cb);
    }

    /// <summary>Очищает весь список ожидания (standby list). Требует прав администратора.</summary>
    public static int PurgeStandbyList() => PurgeStandbyCommand(NativeMethods.MemoryPurgeStandbyList);

    /// <summary>Очищает только страницы низкого приоритета в списке ожидания — более щадящий режим.</summary>
    public static int PurgeLowPriorityStandbyList() => PurgeStandbyCommand(NativeMethods.MemoryPurgeLowPriorityStandbyList);

    private static int PurgeStandbyCommand(int command)
    {
        try
        {
            int cmd = command;
            return NativeMethods.NtSetSystemInformation(NativeMethods.SystemMemoryListInformation, ref cmd, sizeof(int));
        }
        catch
        {
            return unchecked((int)0xC0000001);
        }
    }
}
