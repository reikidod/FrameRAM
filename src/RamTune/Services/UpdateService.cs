using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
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
    string? Sha256,
    string Message,
    bool RepairRequired = false);

public sealed class UpdateService
{
    public const string Owner = "reikidod";
    public const string Repo = "FrameRAM";
    private const string AssetName = "FrameRAM.exe";
    private const long MaxDownloadBytes = 200L * 1024 * 1024;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(5),
    };

    static UpdateService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("FrameRAM-Updater");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        Http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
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
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));

            var url = $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);

            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new UpdateCheckResult(false, current, null, null, null, "Опубликованных релизов пока нет.");

            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            var root = doc.RootElement;

            if ((root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) ||
                (root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True))
                return new UpdateCheckResult(false, current, null, null, null, "Стабильный релиз не найден.");

            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
            var latest = NormalizeVersion(tag);
            if (string.IsNullOrWhiteSpace(latest))
                return new UpdateCheckResult(false, current, null, null, null, "Не удалось определить версию релиза.");

            string? download = null;
            string? sha256 = null;
            string? checksumUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? string.Empty : string.Empty;
                    var assetUrl = asset.TryGetProperty("browser_download_url", out var urlEl) ? urlEl.GetString() : null;

                    if (string.Equals(name, AssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        download = assetUrl;
                        var digest = asset.TryGetProperty("digest", out var digestEl) ? digestEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(digest) && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            sha256 = digest["sha256:".Length..];
                    }
                    else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        checksumUrl = assetUrl;
                    }
                }
            }

            // Совместимость с релизами и API-ответами, где digest у EXE отсутствует.
            if ((string.IsNullOrWhiteSpace(sha256) || !Regex.IsMatch(sha256, "^[0-9a-fA-F]{64}$")) &&
                !string.IsNullOrWhiteSpace(checksumUrl))
                sha256 = await TryGetSha256FromChecksumsAsync(checksumUrl, timeout.Token).ConfigureAwait(false);

            int versionComparison = CompareVersions(current, latest);
            if (versionComparison > 0)
                return new UpdateCheckResult(false, current, latest, download, sha256,
                    $"Установлена версия {current}, она новее последнего опубликованного релиза {latest}. Откат не выполняется.");

            if (string.IsNullOrWhiteSpace(download))
                return new UpdateCheckResult(versionComparison < 0, current, latest, null, null,
                    $"Версия {latest} опубликована, но FrameRAM.exe отсутствует в релизе.");

            if (!Uri.TryCreate(download, UriKind.Absolute, out var assetUri) ||
                assetUri.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(assetUri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                !assetUri.AbsolutePath.Contains("/releases/download/", StringComparison.OrdinalIgnoreCase))
                return new UpdateCheckResult(versionComparison < 0, current, latest, null, null,
                    "Ссылка на файл обновления не прошла проверку безопасности.");

            if (string.IsNullOrWhiteSpace(sha256) || !Regex.IsMatch(sha256, "^[0-9a-fA-F]{64}$"))
                return new UpdateCheckResult(versionComparison < 0, current, latest, null, null,
                    "GitHub не предоставил SHA-256 файла. Автоматическая установка отменена.");

            if (versionComparison < 0)
                return new UpdateCheckResult(true, current, latest, download, sha256,
                    $"Доступно обновление {latest}. SHA-256 файла релиза получен.");

            // При совпадении версий проверяем, что запущенный EXE побайтно соответствует релизу.
            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
                return new UpdateCheckResult(false, current, latest, null, null,
                    "Версия актуальна, но путь к запущенному EXE недоступен — целостность не проверена.");

            await using var executableStream = new FileStream(executablePath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var localHash = Convert.ToHexString(await SHA256.HashDataAsync(executableStream, timeout.Token).ConfigureAwait(false));
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(localHash), Convert.FromHexString(sha256)))
                return new UpdateCheckResult(true, current, latest, download, sha256,
                    $"Контрольная сумма FrameRAM {current} не совпадает с опубликованной. Предлагается восстановить оригинальный файл.",
                    RepairRequired: true);

            return new UpdateCheckResult(false, current, latest, download, sha256,
                $"FrameRAM {current} актуален. SHA-256 совпадает, целостность подтверждена.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new UpdateCheckResult(false, current, null, null, null, "Проверка обновлений превысила лимит времени.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, current, null, null, null, "Не удалось проверить обновления: " + ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> DownloadAndApplyAsync(UpdateCheckResult update, CancellationToken ct = default)
    {
        string? downloadPath = null;
        string? helperPath = null;
        bool hostStarted = false;
        try
        {
            if (!update.UpdateAvailable ||
                string.IsNullOrWhiteSpace(update.DownloadUrl) ||
                string.IsNullOrWhiteSpace(update.Sha256) ||
                !Regex.IsMatch(update.Sha256, "^[0-9a-fA-F]{64}$"))
                return (false, "Данные обновления неполные или не прошли проверку.");

            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
                return (false, "Не удалось определить путь к FrameRAM.exe.");

            if (!Uri.TryCreate(update.DownloadUrl, UriKind.Absolute, out var downloadUri) ||
                downloadUri.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(downloadUri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                !downloadUri.AbsolutePath.Contains("/releases/download/", StringComparison.OrdinalIgnoreCase))
                return (false, "Ссылка на обновление недействительна.");

            var appDirectory = Path.GetDirectoryName(Path.GetFullPath(currentExe))
                ?? throw new InvalidOperationException("Не удалось определить папку приложения.");

            // Загружаем рядом с приложением, чтобы затем выполнить атомарную замену на том же томе.
            downloadPath = Path.Combine(appDirectory, $".FrameRAM-{Guid.NewGuid():N}.update");
            helperPath = Path.Combine(Path.GetTempPath(), $"FrameRAM-UpdateHost-{Guid.NewGuid():N}.exe");

            using (var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                       .ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var finalUri = response.RequestMessage?.RequestUri;
                if (finalUri is null || finalUri.Scheme != Uri.UriSchemeHttps ||
                    !(string.Equals(finalUri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(finalUri.Host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(finalUri.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
                    return (false, "Сервер перенаправил загрузку на неизвестный адрес.");

                if (response.Content.Headers.ContentLength is long contentLength &&
                    (contentLength <= 0 || contentLength > MaxDownloadBytes))
                    return (false, "Размер файла обновления не прошёл проверку.");

                await using var output = new FileStream(downloadPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
            }

            var downloadedInfo = new FileInfo(downloadPath);
            if (!downloadedInfo.Exists || downloadedInfo.Length <= 0 || downloadedInfo.Length > MaxDownloadBytes)
                return (false, "Загруженный файл имеет недопустимый размер.");

            await using (var verifyStream = File.OpenRead(downloadPath))
            {
                var actualHash = await SHA256.HashDataAsync(verifyStream, ct).ConfigureAwait(false);
                var expectedHash = Convert.FromHexString(update.Sha256);
                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                    return (false, "SHA-256 обновления не совпадает. Установка отменена.");
            }

            // Отдельная копия приложения служит скрытым установщиком после завершения основного процесса.
            File.Copy(currentExe, helperPath, overwrite: false);
            var startInfo = new ProcessStartInfo
            {
                FileName = helperPath,
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            startInfo.ArgumentList.Add("--apply-update");
            startInfo.ArgumentList.Add(downloadPath);
            startInfo.ArgumentList.Add(Path.GetFullPath(currentExe));
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add(update.Sha256);

            if (Process.Start(startInfo) is null)
                throw new InvalidOperationException("Не удалось запустить скрытый установщик обновления.");

            hostStarted = true;
            return (true, $"FrameRAM {update.LatestVersion} загружен. Приложение перезапустится автоматически.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (false, "Загрузка обновления отменена.");
        }
        catch (Exception ex)
        {
            return (false, "Не удалось подготовить обновление: " + ex.Message);
        }
        finally
        {
            if (!hostStarted)
            {
                try { if (downloadPath is not null && File.Exists(downloadPath)) File.Delete(downloadPath); } catch { }
                try { if (helperPath is not null && File.Exists(helperPath)) File.Delete(helperPath); } catch { }
            }
        }
    }

    private static async Task<string?> TryGetSha256FromChecksumsAsync(string checksumUrl, CancellationToken ct)
    {
        if (!Uri.TryCreate(checksumUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.Contains("/releases/download/", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            using var response = await Http.GetAsync(checksumUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is null || finalUri.Scheme != Uri.UriSchemeHttps ||
                !(string.Equals(finalUri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(finalUri.Host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(finalUri.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
                return null;

            if (response.Content.Headers.ContentLength is long length && (length <= 0 || length > 32 * 1024))
                return null;

            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (text.Length > 32 * 1024)
                return null;

            foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var match = Regex.Match(line, @"^\s*(?<hash>[0-9a-fA-F]{64})\s+\*?FrameRAM\.exe\s*$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (match.Success)
                    return match.Groups["hash"].Value;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Отсутствующий или некорректный checksum-файл не должен приводить к установке без проверки.
        }

        return null;
    }

    internal static string NormalizeVersion(string tag)
    {
        tag = (tag ?? string.Empty).Trim();
        var match = Regex.Match(tag, @"^v?(?<version>\d+\.\d+\.\d+(?:\.\d+)?)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups["version"].Value : string.Empty;
    }

    internal static int CompareVersions(string a, string b)
    {
        if (!Version.TryParse(NormalizeVersion(a), out var left))
            left = new Version(0, 0, 0);
        if (!Version.TryParse(NormalizeVersion(b), out var right))
            right = new Version(0, 0, 0);
        return left.CompareTo(right);
    }
}
