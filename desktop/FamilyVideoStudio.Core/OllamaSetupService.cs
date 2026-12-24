using System.Diagnostics;

namespace FamilyVideoStudio.Core;

public sealed record RecommendedAiModel(
    string ModelId,
    string DisplayName,
    string SizeHint,
    string VramHint,
    string Description,
    bool IsRecommended = false);

public static class OllamaSetupService
{
    public const string DownloadWebsiteUrl = "https://ollama.com/download/windows";

    public static IReadOnlyList<RecommendedAiModel> RecommendedModels { get; } =
    [
        new(
            ModelId: "qwen2.5vl:7b",
            DisplayName: "Qwen 2.5 VL · 7B",
            SizeHint: "~6,0 GB",
            VramHint: "ab 8 GB VRAM",
            Description: "Empfohlener Allrounder: erkennt Perspektiven (vorne/Seite/Rücken), Gedichte, Klavier und Urlaubsszenen sehr zuverlässig auf Deutsch.",
            IsRecommended: true),
        new(
            ModelId: "qwen3-vl:8b",
            DisplayName: "Qwen 3 VL · 8B",
            SizeHint: "~6,1 GB",
            VramHint: "ab 8 GB VRAM",
            Description: "Neuere Qwen3-Vision-Generation mit sehr starkem Bildverständnis und präziser Prompt-Regie."),
        new(
            ModelId: "gemma3:12b",
            DisplayName: "Gemma 3 · 12B (Vision)",
            SizeHint: "~8,1 GB",
            VramHint: "ab 12 GB VRAM",
            Description: "Sehr starkes deutsches Sprach- und Bildverständnis für nuancierte Regie-Prompts (ideal ab 16–24 GB VRAM)."),
        new(
            ModelId: "gemma3:27b",
            DisplayName: "Gemma 3 · 27B (High-End)",
            SizeHint: "~17 GB",
            VramHint: "24 GB VRAM (z. B. RTX 3090 Ti)",
            Description: "Maximale Regie-Qualität und feinste Bildbeschreibung – nutzt 24 GB VRAM voll aus."),
        new(
            ModelId: "qwen2.5vl:3b",
            DisplayName: "Qwen 2.5 VL · 3B (Kompakt)",
            SizeHint: "~3,2 GB",
            VramHint: "ab 6 GB VRAM",
            Description: "Besonders schneller Download und sehr kurze Analysezeit für schwächere GPUs."),
    ];

    public static string? FindOllamaExecutable()
    {
        var candidates = new List<string>();
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localApp))
            candidates.Add(Path.Combine(localApp, "Programs", "Ollama", "ollama.exe"));

        var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(progFiles))
            candidates.Add(Path.Combine(progFiles, "Ollama", "ollama.exe"));

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { candidates.Add(Path.Combine(dir.Trim(), "ollama.exe")); } catch { }
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool IsWingetAvailable()
    {
        try
        {
            var psi = new ProcessStartInfo("winget", "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            if (!p.WaitForExit(3000))
            {
                try { p.Kill(); } catch { }
                return false;
            }
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static async Task InstallViaWingetAsync(IProgress<string>? log = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("winget")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[]
        {
            "install", "--id", "Ollama.Ollama", "-e",
            "--accept-source-agreements", "--accept-package-agreements", "--silent"
        })
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("winget konnte nicht gestartet werden.");
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });

        log?.Report("Installiere Ollama über Windows winget …");
        var outTask = Task.Run(async () =>
        {
            while (await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line)) log?.Report(line.Trim());
            }
        }, ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);

        await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);

        if (proc.ExitCode != 0 && FindOllamaExecutable() is null)
        {
            var err = (await errTask.ConfigureAwait(false)).Trim();
            throw new InvalidOperationException($"Ollama-Installation über winget fehlgeschlagen (Code {proc.ExitCode}): {err}");
        }
    }

    public static async Task<bool> StartServerAsync(string ollamaExePath, IOllamaClient client, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(ollamaExePath, "serve")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        Process.Start(psi);

        for (var attempt = 0; attempt < 25; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(400, ct).ConfigureAwait(false);
            try
            {
                await client.ListModelsAsync(ct).ConfigureAwait(false);
                return true;
            }
            catch
            {
                // Still starting up.
            }
        }
        return false;
    }
}
