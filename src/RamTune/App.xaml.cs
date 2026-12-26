using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using RamTune.Models;
using RamTune.Services;
using RamTune.ViewModels;
using RamTune.Views;

namespace RamTune;

public partial class App : Application
{
    private const string MutexName = @"Local\RamTune.SingleInstance.v1";
    private const string ShowEventName = @"Local\RamTune.ShowWindow.v1";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private volatile bool _shuttingDown;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var ru = CultureInfo.GetCultureInfo("ru-RU");
        CultureInfo.DefaultThreadCurrentCulture = ru;
        CultureInfo.DefaultThreadCurrentUICulture = ru;
        CultureInfo.CurrentCulture = ru;
        CultureInfo.CurrentUICulture = ru;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("ru-RU")));

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // Скрытый режим установщика: отдельная копия EXE ждёт завершения основного процесса.
        if (e.Args.Length > 0 && e.Args[0].Equals("--apply-update", StringComparison.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunUpdateHostAsync(e.Args);
            return;
        }

        ScheduleUpdateHostCleanup(e.Args);

        // Диагностический режим: --render <папка> рисует все страницы в PNG, не показывая окно на экране
        // и не запуская автопилот/разгрузку процессов.
        string? renderDir = null;
        for (int i = 0; i < e.Args.Length - 1; i++)
        {
            if (e.Args[i].Equals("--render", StringComparison.OrdinalIgnoreCase))
            {
                renderDir = e.Args[i + 1];
                break;
            }
        }
        if (!string.IsNullOrWhiteSpace(renderDir))
        {
            _ = RunRenderModeAsync(renderDir);
            return;
        }

        // Диагностический режим: --selftest <лог> [путь к тестовому процессу] проверяет движок
        // (защиту процессов, автозапуск, очистку кэша, точечную разгрузку) и завершается.
        string? selfTestLog = null;
        string? selfTestHog = null;
        for (int i = 0; i < e.Args.Length - 1; i++)
        {
            if (e.Args[i].Equals("--selftest", StringComparison.OrdinalIgnoreCase))
            {
                selfTestLog = e.Args[i + 1];
                if (i + 2 < e.Args.Length && !e.Args[i + 2].StartsWith("--", StringComparison.Ordinal))
                    selfTestHog = e.Args[i + 2];
                break;
            }
        }
        if (!string.IsNullOrWhiteSpace(selfTestLog))
        {
            bool forcePurge = e.Args.Any(a => a.Equals("--purge", StringComparison.OrdinalIgnoreCase));
            _ = RunSelfTestAsync(selfTestLog, selfTestHog, forcePurge);
            return;
        }

        // Диагностический режим: --scangames <лог> только запускает автоскан игр и записывает результат.
        string? scanLog = null;
        for (int i = 0; i < e.Args.Length - 1; i++)
        {
            if (e.Args[i].Equals("--scangames", StringComparison.OrdinalIgnoreCase))
            {
                scanLog = e.Args[i + 1];
                break;
            }
        }
        if (!string.IsNullOrWhiteSpace(scanLog))
        {
            _ = RunScanGamesAsync(scanLog);
            return;
        }

        bool startMinimized = e.Args.Any(a =>
            a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        bool createdNew;
        try
        {
            _mutex = new Mutex(true, MutexName, out createdNew);
        }
        catch
        {
            createdNew = true;
        }

        if (!createdNew)
        {
            if (!startMinimized)
            {
                try
                {
                    using var existing = EventWaitHandle.OpenExisting(ShowEventName);
                    existing.Set();
                }
                catch
                {
                    // Первый экземпляр ещё завершает запуск.
                }
            }
            Shutdown();
            return;
        }

        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        }
        catch
        {
            _showEvent = null;
        }

        SystemInfoService.EnableRequiredPrivileges();

        var viewModel = new MainViewModel();
        _mainWindow = new MainWindow(viewModel);
        MainWindow = _mainWindow;
        SessionEnding += (_, _) => _mainWindow?.PrepareForExit();
        if (startMinimized)
            _mainWindow.StartHiddenInTray();
        else
            _mainWindow.Show();

        if (_showEvent != null)
        {
            Task.Run(() =>
            {
                while (!_shuttingDown)
                {
                    try
                    {
                        if (!_showEvent.WaitOne(500)) continue;
                        if (_shuttingDown) break;
                        Dispatcher.BeginInvoke(new Action(() => _mainWindow?.ShowAndActivate()));
                    }
                    catch
                    {
                        break;
                    }
                }
            });
        }

        _ = viewModel.InitializeAsync();
    }

    private async Task RunRenderModeAsync(string outputDir)
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            SystemInfoService.EnableRequiredPrivileges();

            var viewModel = new MainViewModel(previewMode: true);
            var window = new MainWindow(viewModel, enableTray: false)
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };
            _mainWindow = window;
            window.Show();
            await Task.Delay(350);
            await viewModel.LoadPreviewAsync();
            await Task.Delay(700);

            foreach (var page in new[] { AppPage.Overview, AppPage.Games, AppPage.Processes, AppPage.Settings })
            {
                viewModel.Navigate(page);
                await Task.Delay(450);
                window.RenderToPng(Path.Combine(outputDir, page.ToString().ToLowerInvariant() + ".png"));
            }

            window.ExitApplication();
        }
        catch (Exception ex)
        {
            try
            {
                Directory.CreateDirectory(outputDir);
                await File.AppendAllTextAsync(Path.Combine(outputDir, "render-error.log"), ex.ToString());
            }
            catch
            {
                // ignore
            }
            Shutdown();
        }
    }

    private async Task RunScanGamesAsync(string logPath)
    {
        var sb = new StringBuilder();
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await new InstalledGamesScanner().ScanAsync();
            sw.Stop();
            sb.AppendLine($"scan elapsed={sw.ElapsedMilliseconds}ms games={result.Games.Count} at={result.ScannedAt:yyyy-MM-dd HH:mm:ss}");
            foreach (var g in result.Games)
                sb.AppendLine($"{g.Source}\t{g.Name}\t{g.Executable}\t{g.InstallPath}\texeExists={(string.IsNullOrEmpty(g.ExecutablePath) ? "?" : File.Exists(g.ExecutablePath).ToString())}");
        }
        catch (Exception ex)
        {
            sb.AppendLine("EXCEPTION: " + ex);
        }

        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(logPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(logPath, sb.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // ignore
        }
        Shutdown();
    }

    private async Task RunSelfTestAsync(string logPath, string? memHogPath, bool forcePurge)
    {
        var sb = new StringBuilder();
        void Log(string line) => sb.AppendLine(line);
        try
        {
            SystemInfoService.EnableRequiredPrivileges();

            var snap = SystemInfoService.GetMemorySnapshot();
            Log($"memory total={snap.TotalGb:0.00} avail={snap.AvailableGb:0.00} used={snap.UsedGb:0.00} cache={snap.CacheGb:0.00} commit={snap.CommitUsedGb:0.00}/{snap.CommitLimitGb:0.00} processes={snap.ProcessCount}");

            // Автоскан установленных игр: проверяем, что движок получает найденные exe и их источники.
            var scanSw = System.Diagnostics.Stopwatch.StartNew();
            var scanResult = await new InstalledGamesScanner().ScanAsync();
            scanSw.Stop();
            Log($"scangames elapsed={scanSw.ElapsedMilliseconds}ms count={scanResult.Games.Count} sources=" +
                string.Join(", ", scanResult.Games.GroupBy(g => g.Source).OrderBy(g => g.Key).Select(g => $"{g.Key}={g.Count()}")));

            var options = new EngineOptions
            {
                AutopilotEnabled = false,
                ThresholdGb = 1.5,
                AutoGameBoost = false,
                PurgeStandby = false,
                CheckIntervalSeconds = 15,
                BackgroundMinMb = 150,
                GameBackgroundMinMb = 64,
                ExcludedProcesses = new[] { "notepad" },
                InstalledGames = scanResult.Games.Select(g => new GameDefinition
                {
                    Name = g.Name, Executable = g.Executable, InstallPath = g.InstallPath, Source = g.Source, IsBuiltIn = false
                }).ToArray()
            };
            var exeMap = ProcessClassifier.BuildExecutableMap(options);
            Log($"scangames mapped={scanResult.Games.Count(g => exeMap.ContainsKey(g.Executable))}/{scanResult.Games.Count}");
            var engine = new MemoryEngine();
            var report = await engine.PreviewAsync(options);
            string active = report.ActiveGame == null
                ? "(none)"
                : $"{report.ActiveGame.Name} / {report.ActiveGame.Executable} / src={report.ActiveGame.Source} / pid={report.ActiveGame.Pid}";
            Log($"preview processes={report.Processes.Count} activeGame={active} candidates={report.BackgroundCandidateCount}");
            Log("categories " + string.Join(", ", Enum.GetValues<ProcessCategory>().Select(c => $"{c}={report.Processes.Count(p => p.Category == c)}")));
            Log($"trimmable={report.Processes.Count(p => p.CanTrim)}");

            var self = report.Processes.FirstOrDefault(p => p.Pid == Environment.ProcessId);
            Log($"self pid={Environment.ProcessId} protected={self is { CanTrim: false, Category: ProcessCategory.System }} reason={self?.ProtectionReason}");
            var ancestors = SystemInfoService.GetAncestorPids(Environment.ProcessId);
            Log("ancestors=" + string.Join(", ", ancestors.Select(pid =>
            {
                var p = report.Processes.FirstOrDefault(x => x.Pid == pid);
                return p == null ? $"{pid}:?" : $"{pid}:{p.Name}:{p.Category}:{(p.CanTrim ? "TRIMMABLE!" : "protected")}";
            })));
            foreach (var g in report.Processes.Where(p => p.Category == ProcessCategory.Game))
                Log($"game pid={g.Pid} name={g.Name} exe={g.ExeName} ws={ByteFormatter.Format(g.WorkingSetBytes)} canTrim={g.CanTrim} path={g.Path}");
            var excluded = report.Processes.Where(p => p.IsExcluded).ToList();
            Log($"excluded(notepad) matches={excluded.Count}" + (excluded.Count > 0 ? " :: " + string.Join("; ", excluded.Select(e => $"{e.Name} canTrim={e.CanTrim} cat={e.Category}")) : string.Empty));

            // Автозапуск: включить, проверить регистрацию задачи, выключить.
            bool onOk = AutoStartService.SetEnabled(true, out var onErr);
            bool registered = AutoStartService.IsTaskRegistered(out var taskEnabled);
            Log($"autostart enable ok={onOk} err='{onErr}' registered={registered} enabled={taskEnabled}");
            bool offOk = AutoStartService.SetEnabled(false, out var offErr);
            bool registeredAfter = AutoStartService.IsTaskRegistered(out _);
            Log($"autostart disable ok={offOk} err='{offErr}' registeredAfter={registeredAfter}");

            // Очистка списка ожидания: по умолчанию не выполняем, пока запущена игра.
            if (report.ActiveGame == null || forcePurge)
            {
                var before = SystemInfoService.GetMemorySnapshot();
                int status = SystemInfoService.PurgeStandbyList();
                await Task.Delay(300);
                var after = SystemInfoService.GetMemorySnapshot();
                Log($"standby purge status=0x{status:X8} availBefore={before.AvailableGb:0.00} availAfter={after.AvailableGb:0.00} cacheBefore={before.CacheGb:0.00} cacheAfter={after.CacheGb:0.00}");
            }
            else
            {
                Log("standby purge skipped: active game detected");
            }

            // Точечная разгрузка изолированного тестового процесса.
            if (!string.IsNullOrWhiteSpace(memHogPath) && File.Exists(memHogPath))
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = memHogPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true
                };
                using var hog = System.Diagnostics.Process.Start(psi)!;
                await Task.Delay(3500);
                string hogExe = Path.GetFileNameWithoutExtension(memHogPath);
                var fresh = await engine.PreviewAsync(options);
                var hogInfo = fresh.Processes.FirstOrDefault(p => p.Pid == hog.Id);
                Log($"memhog preview pid={hog.Id} found={hogInfo != null} name={hogInfo?.Name} cat={hogInfo?.Category} canTrim={hogInfo?.CanTrim} ws={ByteFormatter.Format(hogInfo?.WorkingSetBytes ?? 0)}");

                var excludedOptions = new EngineOptions
                {
                    AutopilotEnabled = false, ThresholdGb = 1.5, AutoGameBoost = false, PurgeStandby = false,
                    CheckIntervalSeconds = 15, BackgroundMinMb = 150, GameBackgroundMinMb = 64,
                    ExcludedProcesses = new[] { hogExe }
                };
                var excludedPreview = await engine.PreviewAsync(excludedOptions);
                var hogExcluded = excludedPreview.Processes.FirstOrDefault(p => p.Pid == hog.Id);
                Log($"memhog excluded check: isExcluded={hogExcluded?.IsExcluded} canTrim={hogExcluded?.CanTrim} reason='{hogExcluded?.ProtectionReason}'");

                var trimReport = await engine.TrimProcessAsync(hog.Id, hogExe, options);
                var res = trimReport.Optimization;
                Log($"memhog trim pid={hog.Id} trimmed={res?.ProcessesTrimmed} freed={ByteFormatter.Format(res?.WorkingSetFreedBytes ?? 0)} deltaAvail={ByteFormatter.Format(res?.AvailableDeltaBytes ?? 0)} logs=[{string.Join(" | ", trimReport.NewLogs.Select(l => l.Message))}]");
                try { if (!hog.HasExited) hog.Kill(true); } catch { }
            }
        }
        catch (Exception ex)
        {
            Log("EXCEPTION: " + ex);
        }

        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(logPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(logPath, sb.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // ignore
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shuttingDown = true;
        try { _showEvent?.Set(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            if (_mainWindow?.ViewModel != null)
            {
                // Сообщаем пользователю, не роняя приложение из-за единичного сбоя.
                var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RamTune", "error.log");
                Directory.CreateDirectory(Path.GetDirectoryName(log)!);
                File.AppendAllText(log, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n");
            }
        }
        catch
        {
            // ignore
        }
        e.Handled = true;
    }


    private async Task RunUpdateHostAsync(string[] args)
    {
        string? safeSource = null;
        string? safeTarget = null;
        string? backup = null;
        System.Diagnostics.Process? updatedProcess = null;

        try
        {
            string? sourceArgument = args.Length > 1 ? args[1] : null;
            string? targetArgument = args.Length > 2 ? args[2] : null;
            string? expectedHash = args.Length > 4 ? args[4] : null;
            int parentPid = args.Length > 3 && int.TryParse(args[3], out var parsedPid) ? parsedPid : -1;
            string? helperArgument = Environment.ProcessPath;

            // Проверяем все пути до любых операций чтения, замены, запуска или удаления файлов.
            if (string.IsNullOrWhiteSpace(sourceArgument) ||
                string.IsNullOrWhiteSpace(targetArgument) ||
                string.IsNullOrWhiteSpace(helperArgument) ||
                string.IsNullOrWhiteSpace(expectedHash) ||
                !System.Text.RegularExpressions.Regex.IsMatch(expectedHash, "^[0-9a-fA-F]{64}$") ||
                !Path.IsPathFullyQualified(sourceArgument) ||
                !Path.IsPathFullyQualified(targetArgument) ||
                !Path.IsPathFullyQualified(helperArgument) ||
                parentPid <= 0 ||
                parentPid == Environment.ProcessId)
                return;

            string sourcePath = Path.GetFullPath(sourceArgument);
            string targetPath = Path.GetFullPath(targetArgument);
            string helperPath = Path.GetFullPath(helperArgument);
            string appDirectory = Path.GetDirectoryName(targetPath) ?? string.Empty;
            string sourceDirectory = Path.GetDirectoryName(sourcePath) ?? string.Empty;
            string helperDirectory = Path.GetDirectoryName(helperPath) ?? string.Empty;
            string tempDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));

            bool validTarget = string.Equals(Path.GetFileName(targetPath), "FrameRAM.exe", StringComparison.OrdinalIgnoreCase);
            bool validSource = System.Text.RegularExpressions.Regex.IsMatch(
                Path.GetFileName(sourcePath), @"^\.FrameRAM-[0-9a-fA-F]{32}\.update$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            bool validHelper = System.Text.RegularExpressions.Regex.IsMatch(
                Path.GetFileName(helperPath), @"^FrameRAM-UpdateHost-[0-9a-fA-F]{32}\.exe$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

            if (!validTarget || !validSource || !validHelper ||
                !string.Equals(sourceDirectory, appDirectory, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(helperDirectory, tempDirectory, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(sourcePath) || !File.Exists(targetPath) || !File.Exists(helperPath))
                return;

            // Не принимаем reparse points для файлов, которые будут прочитаны или заменены.
            if ((File.GetAttributes(sourcePath) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(targetPath) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(helperPath) & FileAttributes.ReparsePoint) != 0)
                return;

            // PID сам по себе недостаточен: убеждаемся, что это исходный FrameRAM из целевой папки.
            try
            {
                using var parent = System.Diagnostics.Process.GetProcessById(parentPid);
                string? parentPath = parent.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(parentPath) ||
                    !string.Equals(Path.GetFullPath(parentPath), targetPath, StringComparison.OrdinalIgnoreCase))
                    return;

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                await parent.WaitForExitAsync(timeout.Token);
            }
            catch (ArgumentException)
            {
                // Основной процесс уже завершился до запуска helper.
            }
            catch (OperationCanceledException)
            {
                // Не заменяем файл, пока исходный процесс ещё работает.
                return;
            }

            safeSource = sourcePath;
            safeTarget = targetPath;

            await using (var stream = File.OpenRead(safeSource))
            {
                var actualHash = await System.Security.Cryptography.SHA256.HashDataAsync(stream);
                var expectedBytes = Convert.FromHexString(expectedHash);
                if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(actualHash, expectedBytes))
                    return;
            }

            backup = safeTarget + ".frameram-backup";
            if (File.Exists(backup)) File.Delete(backup);
            File.Replace(safeSource, safeTarget, backup, ignoreMetadataErrors: true);

            try
            {
                var start = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = safeTarget,
                    WorkingDirectory = Path.GetDirectoryName(safeTarget) ?? Environment.CurrentDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                };
                start.ArgumentList.Add("--cleanup-update-host");
                start.ArgumentList.Add(helperPath);
                start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

                updatedProcess = System.Diagnostics.Process.Start(start);
                if (updatedProcess is null)
                    throw new InvalidOperationException("Windows не запустила обновлённое приложение.");

                var startupDeadline = DateTime.UtcNow.AddSeconds(30);
                bool mainWindowReady = false;
                while (DateTime.UtcNow < startupDeadline)
                {
                    if (updatedProcess.HasExited)
                        break;

                    updatedProcess.Refresh();
                    if (updatedProcess.MainWindowHandle != IntPtr.Zero)
                    {
                        mainWindowReady = true;
                        break;
                    }

                    await Task.Delay(250);
                }

                if (!mainWindowReady)
                    throw new InvalidOperationException("Обновлённое приложение не создало главное окно за 30 секунд.");

                try { if (File.Exists(backup)) File.Delete(backup); } catch { }
            }
            catch
            {
                try
                {
                    if (updatedProcess is { HasExited: false })
                        updatedProcess.Kill(entireProcessTree: true);
                }
                catch { }

                if (File.Exists(backup))
                    File.Move(backup, safeTarget, overwrite: true);
                throw;
            }
        }
        catch (Exception ex)
        {
            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RamTune");
                Directory.CreateDirectory(logDir);
                await File.AppendAllTextAsync(Path.Combine(logDir, "update.log"),
                    $"[{DateTimeOffset.Now:O}] Update failed: {ex}\r\n");
            }
            catch { }

            // Перезапускаем только уже проверенный путь целевого приложения.
            try
            {
                if (!string.IsNullOrWhiteSpace(safeTarget) && File.Exists(safeTarget))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = safeTarget,
                        WorkingDirectory = Path.GetDirectoryName(safeTarget) ?? Environment.CurrentDirectory,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                    });
            }
            catch { }
        }
        finally
        {
            updatedProcess?.Dispose();
            // Удаляем только staging-файл, прошедший проверку расположения и имени.
            try { if (!string.IsNullOrWhiteSpace(safeSource) && File.Exists(safeSource)) File.Delete(safeSource); } catch { }
            Shutdown();
        }
    }

    private static void ScheduleUpdateHostCleanup(string[] args)
    {
        for (int i = 0; i < args.Length - 2; i++)
        {
            if (!args[i].Equals("--cleanup-update-host", StringComparison.OrdinalIgnoreCase))
                continue;

            string hostArgument = args[i + 1];
            if (!Path.IsPathFullyQualified(hostArgument) ||
                !int.TryParse(args[i + 2], out int hostPid) ||
                hostPid <= 0 ||
                hostPid == Environment.ProcessId)
                return;

            string hostPath;
            try
            {
                hostPath = Path.GetFullPath(hostArgument);
                string tempDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                string hostDirectory = Path.GetDirectoryName(hostPath) ?? string.Empty;
                if (!string.Equals(hostDirectory, tempDirectory, StringComparison.OrdinalIgnoreCase) ||
                    !System.Text.RegularExpressions.Regex.IsMatch(
                        Path.GetFileName(hostPath), @"^FrameRAM-UpdateHost-[0-9a-fA-F]{32}\.exe$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                    return;
            }
            catch
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    using var host = System.Diagnostics.Process.GetProcessById(hostPid);
                    string? actualHostPath = host.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(actualHostPath) ||
                        !string.Equals(Path.GetFullPath(actualHostPath), hostPath, StringComparison.OrdinalIgnoreCase))
                        return;

                    await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
                }
                catch (ArgumentException)
                {
                    // Helper уже завершился.
                }
                catch
                {
                    // При невозможности подтвердить завершение файл не удаляем.
                    return;
                }

                await Task.Delay(500);
                try
                {
                    if (File.Exists(hostPath) &&
                        (File.GetAttributes(hostPath) & FileAttributes.ReparsePoint) == 0)
                        File.Delete(hostPath);
                }
                catch { }
            });
            return;
        }
    }
}
