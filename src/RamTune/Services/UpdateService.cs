using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RamTune.Services;

public sealed record UpdateCheckResult(
    bool UpdateAvailable,
    string CurrentVersion,
    string? LatestVersion,
    string? DownloadUrl,
    string Message);

public sealed class UpdateService
{
    public const string Owner = "reikidod";
    public const string Repo = "FrameRAM";
    private const string AssetName = "FrameRAM.exe";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(5),
    };

    static UpdateService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("FrameRAM-Updater");
    }

    public string CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            if (v is null) return "0.0.0";
            return $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        var current = CurrentVersion;
        try
        {
            var url = $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new UpdateCheckResult(false, current, null, null, "Релиз не найден.");

            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            var latest = NormalizeVersion(tag);

            string? download = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                    if (dl is null) continue;
                    if (string.Equals(name, AssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        download = dl;
                        break;
                    }
                    if (download is null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        download = dl;
                }
            }

            if (string.IsNullOrEmpty(latest))
                return new UpdateCheckResult(false, current, null, download, "Не удалось определить версию релиза.");

            bool update = CompareVersions(current, latest) < 0;
            if (update && download is not null)
                return new UpdateCheckResult(true, current, latest, download, $"Доступна версия {latest}.");
            if (update)
                return new UpdateCheckResult(true, current, latest, null, $"Доступна версия {latest}, но файл не найден в релизе.");

            return new UpdateCheckResult(false, current, latest, download, $"Установлена актуальная версия {current}.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, current, null, null, "Не удалось проверить обновления: " + ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> DownloadAndApplyAsync(string downloadUrl, CancellationToken ct = default)
    {
        try
        {
            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
                return (false, "Не удалось определить путь к FrameRAM.exe.");

            var updatesDir = Path.Combine(Path.GetTempPath(), "FrameRAM-update");
            Directory.CreateDirectory(updatesDir);
            var newExe = Path.Combine(updatesDir, "FrameRAM.new.exe");
            var script = Path.Combine(updatesDir, "apply-update.cmd");

            using (var resp = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(newExe);
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await stream.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            var pid = Environment.ProcessId;
            var content = $"""
@echo off
setlocal
set "PID={pid}"
set "SRC={newExe}"
set "DST={currentExe}"
:wait
tasklist /fi "PID eq %PID%" 2>nul | find " %PID% " >nul
if not errorlevel 1 (
  timeout /t 1 /nobreak >nul
  goto wait
)
copy /y "%SRC%" "%DST%" >nul
start "" "%DST%"
del "%SRC%" >nul 2>nul
del "%~f0"
""";
            await File.WriteAllTextAsync(script, content, ct).ConfigureAwait(false);

            Process.Start(new ProcessStartInfo
            {
                FileName = script,
                UseShellExecute = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });

            return (true, "Обновление загружено. Перезапуск...");
        }
        catch (Exception ex)
        {
            return (false, "Ошибка обновления: " + ex.Message);
        }
    }

    internal static string NormalizeVersion(string tag)
    {
        tag = (tag ?? "").Trim();
        if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)) tag = tag[1..];
        var m = Regex.Match(tag, @"\d+(\.\d+){0,3}");
        return m.Success ? m.Value : tag;
    }

    internal static int CompareVersions(string a, string b)
    {
        static int[] Parts(string v) => (v ?? "0").Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var pa = Parts(a);
        var pb = Parts(b);
        var len = Math.Max(pa.Length, pb.Length);
        for (var i = 0; i < len; i++)
        {
            var xa = i < pa.Length ? pa[i] : 0;
            var xb = i < pb.Length ? pb[i] : 0;
            if (xa != xb) return xa.CompareTo(xb);
        }
        return 0;
    }
}
