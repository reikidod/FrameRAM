using System.Diagnostics;
using System.Text.Json;

namespace RamTune.Services;

public sealed class RustBackendStatus
{
    public ulong totalBytes { get; set; }
    public ulong availableBytes { get; set; }
    public ulong usedBytes { get; set; }
    public ulong cacheBytes { get; set; }
    public double usedPercent { get; set; }
}

public sealed class RustBackendOptimizeResult
{
    public int trimmed { get; set; }
    public ulong freedBytes { get; set; }
    public bool standbyPurged { get; set; }
    public string message { get; set; } = string.Empty;
}

public static class RustBackendClient
{
    public static string? FindExe()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "HertzTune-0.1.19", "target", "debug", "hertztune.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "hertztune-engine.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "hertztune.exe")),
        };
        foreach (var c in candidates) if (File.Exists(c)) return c;
        return null;
    }

    public static async Task<RustBackendStatus?> GetStatusAsync(CancellationToken ct = default)
    {
        var exe = FindExe();
        if (exe == null) return null;
        var json = await RunAsync(exe, "--engine-status", ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<RustBackendStatus>(json); } catch { return null; }
    }

    public static async Task<RustBackendOptimizeResult?> OptimizeAsync(CancellationToken ct = default)
    {
        var exe = FindExe();
        if (exe == null) return null;
        var json = await RunAsync(exe, "--engine-optimize", ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<RustBackendOptimizeResult>(json); } catch { return null; }
    }

    private static async Task<string?> RunAsync(string exe, string args, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
            var errTask = p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            await errTask.ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(stdout) ? null : stdout.Trim();
        }
        catch
        {
            return null;
        }
    }
}
