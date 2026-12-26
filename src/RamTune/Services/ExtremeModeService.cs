using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using RamTune.Interop;

namespace RamTune.Services;

public sealed record ExtremeModeProcessCandidate(string FileName, string WindowTitle);

public sealed record ExtremeModeActivationResult(int ClosedProcesses, int SkippedProcesses, int ClosedExplorerWindows);

public sealed record ExtremeModeRestoreResult(int RestartedProcesses, int OpenedExplorerWindows, int AlreadyRunning, int Failed);

/// <summary>
/// Reversible game-session mode. Only visible user applications receive a normal WM_CLOSE request.
/// No process is force-terminated; apps that do not exit (for example, because of unsaved work) are left alone.
/// </summary>
public sealed class ExtremeModeService
{
    private const int CloseWaitMilliseconds = 2500;
    private const int MaximumWindowsToClose = 48;
    private readonly string _journalPath;
    private readonly int _currentSessionId;
    private readonly string? _currentUserSid;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ExtremeModeSession? _session;

    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "registry", "idle", "memory compression",
        "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso",
        "svchost", "fontdrvhost", "dwm", "sihost", "taskhostw", "runtimebroker",
        "startmenuexperiencehost", "shellexperiencehost", "textinputhost",
        "securityhealthservice", "securityhealthsystray", "msmpeng", "nissrv",
        "explorer", "frameram",
        // Anti-cheat and game-protection components are never candidates for shutdown.
        "vgc", "vgtray", "vgk", "easyanticheat", "easyanticheat_eos",
        "beservice", "bedaisy", "faceit", "faceitclient", "faceitservice",
        "ace-base", "ace-tray", "mhyprot2", "xigncode", "xhunter1",
        "nprotect", "gameguard", "pnkbstrA", "pnkbstrB", "easyanticheat_launcher"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public ExtremeModeService()
    {
        var dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RamTune");
        _journalPath = Path.Combine(dataDirectory, "extreme-session.json");
        _currentSessionId = GetCurrentSessionId();
        _currentUserSid = GetCurrentUserSid();
        _session = LoadSession();
    }

    public bool IsActive => _session?.Active == true;
    public bool HasPendingSession => _session != null;

    public IReadOnlyList<ExtremeModeProcessCandidate> GetProcessCandidates()
    {
        var grouped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId ||
                        _currentSessionId <= 0 || process.SessionId != _currentSessionId ||
                        !IsOwnedByCurrentUser(process.Id) ||
                        process.MainWindowHandle == IntPtr.Zero ||
                        string.IsNullOrWhiteSpace(process.MainWindowTitle))
                        continue;

                    var name = NormalizeProcessName(process.ProcessName);
                    if (name.Length == 0 || IsAlwaysProtected(name))
                        continue;

                    var path = TryGetImagePath(process);
                    if (path is null || IsWindowsSystemPath(path))
                        continue;

                    if (!grouped.ContainsKey(name))
                        grouped[name] = process.MainWindowTitle.Trim();
                }
                catch
                {
                    // The process may exit or deny access while the list is being collected.
                }
            }
        }

        return grouped
            .OrderBy(kv => kv.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(kv => new ExtremeModeProcessCandidate(kv.Key + ".exe", kv.Value))
            .ToArray();
    }

    public async Task<ExtremeModeActivationResult> ActivateAsync(
        IEnumerable<string> keepProcessNames,
        bool closeExplorerWindows,
        int protectedGameProcessId = 0,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session?.Active == true)
                return new ExtremeModeActivationResult(0, 0, _session.ExplorerFolders.Count);

            var keep = new HashSet<string>(
                (keepProcessNames ?? Array.Empty<string>())
                    .Select(NormalizeProcessName)
                    .Where(x => x.Length > 0),
                StringComparer.OrdinalIgnoreCase);

            _session = new ExtremeModeSession
            {
                Active = true,
                StartedAtUtc = DateTime.UtcNow,
                KeepProcessNames = keep.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList()
            };
            if (!SaveSession())
            {
                _session = null;
                throw new IOException("Не удалось сохранить журнал экстремального режима. Приложения не закрывались.");
            }

            int explorerClosed = closeExplorerWindows && !keep.Contains("explorer") ? CloseExplorerWindows() : 0;

            var closeResult = await Task.Run(
                () => CloseUserApplications(_session!, keep, protectedGameProcessId, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            return new ExtremeModeActivationResult(closeResult.Closed, closeResult.Skipped, explorerClosed);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExtremeModeRestoreResult> RestoreAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = _session;
            if (session is null)
                return new ExtremeModeRestoreResult(0, 0, 0, 0);

            return await Task.Run(() => RestoreSession(session, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private (int Closed, int Skipped) CloseUserApplications(
        ExtremeModeSession session,
        HashSet<string> keep,
        int protectedGameProcessId,
        CancellationToken cancellationToken)
    {
        int closed = 0;
        int skipped = 0;
        int inspected = 0;

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (process.Id == Environment.ProcessId ||
                        process.SessionId != _currentSessionId ||
                        !IsOwnedByCurrentUser(process.Id) ||
                        (protectedGameProcessId > 0 && process.Id == protectedGameProcessId) ||
                        process.MainWindowHandle == IntPtr.Zero ||
                        string.IsNullOrWhiteSpace(process.MainWindowTitle))
                        continue;

                    string name = NormalizeProcessName(process.ProcessName);
                    if (name.Length == 0 || keep.Contains(name) || IsAlwaysProtected(name))
                        continue;

                    string? imagePath = TryGetImagePath(process);
                    if (imagePath is null || IsWindowsSystemPath(imagePath))
                        continue;

                    if (inspected++ >= MaximumWindowsToClose) break;
                    int pid = process.Id;
                    DateTime startedUtc;
                    try { startedUtc = process.StartTime.ToUniversalTime(); }
                    catch { startedUtc = DateTime.MinValue; }

                    // Without a verified start time, a PID-reuse-safe recovery record cannot be created.
                    if (startedUtc == DateTime.MinValue)
                    {
                        skipped++;
                        continue;
                    }

                    // Persist the recovery record BEFORE asking the application to close.
                    // If FrameRAM crashes immediately after WM_CLOSE, the next launch can still restore it.
                    var record = new ClosedAppRecord
                    {
                        ProcessName = name,
                        ExecutablePath = imagePath,
                        OriginalProcessId = pid,
                        OriginalStartTimeUtc = startedUtc,
                        OriginalSessionId = process.SessionId
                    };
                    lock (_sync)
                    {
                        session.ClosedApps.Add(record);
                        if (!SaveSession())
                        {
                            session.ClosedApps.Remove(record);
                            skipped++;
                            continue;
                        }
                    }

                    // CloseMainWindow sends a graceful close request. We never call Kill/TerminateProcess.
                    bool closeRequested = process.CloseMainWindow();
                    if (!closeRequested)
                    {
                        RemoveClosedApp(session, record);
                        skipped++;
                        continue;
                    }

                    record.CloseRequested = true;
                    lock (_sync) SaveSession();

                    if (!process.WaitForExit(CloseWaitMilliseconds))
                    {
                        // Keep the journal entry: the user may accept a delayed save/close prompt later.
                        skipped++;
                        continue;
                    }

                    closed++;
                }
                catch (InvalidOperationException)
                {
                    // Process exited between enumeration and inspection.
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // Access denied or the app chose not to close.
                    skipped++;
                }
            }
        }

        return (closed, skipped);
    }

    private int CloseExplorerWindows()
    {
        object? shell = null;
        object? windowsObject = null;
        int closed = 0;

        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return 0;

            shell = Activator.CreateInstance(shellType);
            if (shell is null) return 0;

            dynamic shellDynamic = shell;
            windowsObject = shellDynamic.Windows();
            dynamic windows = windowsObject;
            int count = Convert.ToInt32(windows.Count, CultureInfo.InvariantCulture);

            // Walk backwards because closing one Explorer window can change the collection indexes.
            for (int i = count - 1; i >= 0; i--)
            {
                object? windowObject = null;
                try
                {
                    dynamic windowCollection = windows;
                    windowObject = windowCollection.Item(i);
                    if (windowObject is null) continue;

                    dynamic window = windowObject;
                    string fullName = Convert.ToString(window.FullName, CultureInfo.InvariantCulture) ?? string.Empty;
                    if (!string.Equals(Path.GetFileName(fullName), "explorer.exe", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string locationUrl = Convert.ToString(window.LocationURL, CultureInfo.InvariantCulture) ?? string.Empty;
                    if (!Uri.TryCreate(locationUrl, UriKind.Absolute, out var uri) || !uri.IsFile)
                        continue;

                    string folder = uri.LocalPath;
                    if (!Directory.Exists(folder))
                        continue;

                    lock (_sync)
                    {
                        if (!_session!.ExplorerFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                        {
                            _session.ExplorerFolders.Add(folder);
                            if (!SaveSession())
                            {
                                _session.ExplorerFolders.RemoveAll(x => x.Equals(folder, StringComparison.OrdinalIgnoreCase));
                                continue;
                            }
                        }
                    }

                    try
                    {
                        window.Quit();
                        closed++;
                    }
                    catch
                    {
                        lock (_sync)
                        {
                            _session!.ExplorerFolders.RemoveAll(x => x.Equals(folder, StringComparison.OrdinalIgnoreCase));
                            SaveSession();
                        }
                    }
                }
                catch
                {
                    // One Explorer window can disappear while ShellWindows is being enumerated.
                }
                finally
                {
                    ReleaseComObject(windowObject);
                }
            }
        }
        catch
        {
            // Explorer integration is optional; the rest of Extreme Mode still works.
        }
        finally
        {
            ReleaseComObject(windowsObject);
            ReleaseComObject(shell);
        }

        return closed;
    }

    private ExtremeModeRestoreResult RestoreSession(ExtremeModeSession session, CancellationToken cancellationToken)
    {
        int restarted = 0;
        int openedFolders = 0;
        int alreadyRunning = 0;
        int failed = 0;

        foreach (var app in session.ClosedApps.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(app.ExecutablePath) || !File.Exists(app.ExecutablePath))
            {
                RemoveClosedApp(session, app);
                continue;
            }

            if (app.CloseRequested && IsOriginalProcessRunning(app))
            {
                // A close request may still be waiting on an unsaved-work prompt.
                // Keep the journal entry so a later restore can relaunch it if it exits.
                failed++;
                continue;
            }

            if (IsImageAlreadyRunning(app.ExecutablePath))
            {
                alreadyRunning++;
                RemoveClosedApp(session, app);
                continue;
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = app.ExecutablePath,
                    WorkingDirectory = Path.GetDirectoryName(app.ExecutablePath) ?? Environment.CurrentDirectory,
                    UseShellExecute = true
                };
                using var startedProcess = Process.Start(startInfo);
                if (startedProcess is null)
                    throw new InvalidOperationException("Windows did not return a process handle for the launched application.");

                restarted++;
                RemoveClosedApp(session, app);
            }
            catch
            {
                failed++;
            }
        }

        foreach (var folder in session.ExplorerFolders.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(folder))
            {
                RemoveExplorerFolder(session, folder);
                continue;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + folder + "\"",
                    UseShellExecute = true
                });
                openedFolders++;
                RemoveExplorerFolder(session, folder);
            }
            catch
            {
                failed++;
            }
        }

        lock (_sync)
        {
            if (session.ClosedApps.Count == 0 && session.ExplorerFolders.Count == 0)
            {
                TryDeleteJournal();
                if (ReferenceEquals(_session, session)) _session = null;
            }
            else
            {
                session.Active = true;
                SaveSession();
            }
        }

        return new ExtremeModeRestoreResult(restarted, openedFolders, alreadyRunning, failed);
    }

    private void RemoveClosedApp(ExtremeModeSession session, ClosedAppRecord app)
    {
        lock (_sync)
        {
            session.ClosedApps.Remove(app);
            SaveSession();
        }
    }

    private void RemoveExplorerFolder(ExtremeModeSession session, string folder)
    {
        lock (_sync)
        {
            session.ExplorerFolders.RemoveAll(x => x.Equals(folder, StringComparison.OrdinalIgnoreCase));
            SaveSession();
        }
    }

    private bool IsOriginalProcessRunning(ClosedAppRecord app)
    {
        if (app.OriginalProcessId <= 0 || app.OriginalStartTimeUtc == DateTime.MinValue)
            return false;

        try
        {
            using var process = Process.GetProcessById(app.OriginalProcessId);
            if (process.HasExited)
                return false;

            DateTime startedUtc = process.StartTime.ToUniversalTime();
            string? imagePath = TryGetImagePath(process);
            return process.SessionId == app.OriginalSessionId &&
                   IsOwnedByCurrentUser(process.Id) &&
                   startedUtc == app.OriginalStartTimeUtc &&
                   imagePath is not null &&
                   imagePath.Equals(app.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            // GetProcessById: the original PID no longer exists.
            return false;
        }
        catch (InvalidOperationException)
        {
            // The process exited while its state was being inspected.
            return false;
        }
        catch
        {
            // Unknown identity is not proof that the original process exited. Keep the journal
            // entry and avoid launching a duplicate application when access is denied/racing.
            return true;
        }
    }

    private bool IsImageAlreadyRunning(string imagePath)
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != _currentSessionId || !IsOwnedByCurrentUser(process.Id))
                        continue;

                    var currentPath = TryGetImagePath(process);
                    if (currentPath is not null &&
                        currentPath.Equals(imagePath, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch { }
            }
        }
        return false;
    }

    private ExtremeModeSession? LoadSession()
    {
        try
        {
            if (!File.Exists(_journalPath)) return null;
            var session = JsonSerializer.Deserialize<ExtremeModeSession>(File.ReadAllText(_journalPath), JsonOptions);
            if (session is null)
                return null;

            // Normalize nullable collections before inspecting them; malformed/older journals
            // should not cause a null-reference failure that hides otherwise recoverable entries.
            session.ClosedApps ??= new List<ClosedAppRecord>();
            session.ExplorerFolders ??= new List<string>();
            session.KeepProcessNames ??= new List<string>();
            if (!session.Active && session.ClosedApps.Count == 0 && session.ExplorerFolders.Count == 0)
                return null;

            session.Active = true;
            return session;
        }
        catch
        {
            return null;
        }
    }

    private bool SaveSession()
    {
        string temp = _journalPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_journalPath)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(_session, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, _journalPath, overwrite: true);
            return true;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            return false;
        }
    }

    private void TryDeleteJournal()
    {
        try { if (File.Exists(_journalPath)) File.Delete(_journalPath); } catch { }
    }

    private static string? GetCurrentUserSid()
    {
        try
        {
            return WindowsIdentity.GetCurrent().User?.Value;
        }
        catch
        {
            return null;
        }
    }

    private bool IsOwnedByCurrentUser(int processId)
    {
        // Fail closed if the current identity or target process owner cannot be verified.
        if (string.IsNullOrWhiteSpace(_currentUserSid) || processId <= 0)
            return false;

        IntPtr processHandle = IntPtr.Zero;
        IntPtr tokenHandle = IntPtr.Zero;
        try
        {
            processHandle = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (processHandle == IntPtr.Zero ||
                !NativeMethods.OpenProcessToken(processHandle, NativeMethods.TOKEN_QUERY, out tokenHandle) ||
                tokenHandle == IntPtr.Zero)
                return false;

            using var identity = new WindowsIdentity(tokenHandle);
            string? ownerSid = identity.User?.Value;
            return !string.IsNullOrWhiteSpace(ownerSid) &&
                   ownerSid.Equals(_currentUserSid, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
        finally
        {
            // WindowsIdentity owns and closes the token handle passed to its constructor.
            if (processHandle != IntPtr.Zero)
                NativeMethods.CloseHandle(processHandle);
        }
    }

    private static int GetCurrentSessionId()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            return current.SessionId;
        }
        catch
        {
            // Fail closed: no applications are eligible if the interactive session cannot be identified.
            return -1;
        }
    }

    private static bool IsAlwaysProtected(string processName) => ProtectedNames.Contains(NormalizeProcessName(processName));

    private static string NormalizeProcessName(string? value)
    {
        string name = (value ?? string.Empty).Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? name[..^4]
            : name;
    }

    private static string? TryGetImagePath(Process process)
    {
        try
        {
            string path = process.MainModule?.FileName ?? string.Empty;
            return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsWindowsSystemPath(string path)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(windows)) return false;
        try
        {
            string relative = Path.GetRelativePath(windows, path);
            return relative == "." ||
                   (!Path.IsPathRooted(relative) &&
                    relative != ".." &&
                    !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        }
        catch
        {
            return false;
        }
    }

    private static void ReleaseComObject(object? value)
    {
        try
        {
            if (value is not null && Marshal.IsComObject(value))
                Marshal.FinalReleaseComObject(value);
        }
        catch { }
    }

    private sealed class ExtremeModeSession
    {
        public ExtremeModeSession() { }

        public bool Active { get; set; } = true;
        public DateTime StartedAtUtc { get; set; }
        public List<string> KeepProcessNames { get; set; } = new();
        public List<ClosedAppRecord> ClosedApps { get; set; } = new();
        public List<string> ExplorerFolders { get; set; } = new();
    }

    private sealed class ClosedAppRecord
    {
        public ClosedAppRecord() { }

        public string ProcessName { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
        public int OriginalProcessId { get; set; }
        public DateTime OriginalStartTimeUtc { get; set; }
        public int OriginalSessionId { get; set; }
        public bool CloseRequested { get; set; }
    }
}
