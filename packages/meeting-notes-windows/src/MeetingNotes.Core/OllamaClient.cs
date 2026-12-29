using System.Text;
using System.Text.Json;

namespace MeetingNotes.Core;

public enum OllamaState { Running, InstalledNotRunning, NotInstalled }

/// <summary>Whether Ollama can be used right now, and which models it has.</summary>
public sealed record OllamaStatus(OllamaState State, IReadOnlyList<string> Models);

/// <summary>What a summary model does on this PC.</summary>
public sealed record OllamaSpeed(string Model, double TokensPerSecond, double? OnGpu);

/// <summary>Local Ollama server: status and model download. Port of the macOS Ollama enum.</summary>
public sealed class OllamaClient(HttpClient http)
{
    /// <summary>Where Ollama listens on this PC.</summary>
    public const string LocalUrl = "http://localhost:11434";

    public async Task<OllamaStatus> StatusAsync(string url, CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var json = await http.GetStringAsync(url.Trim().TrimEnd('/') + "/api/tags", timeout.Token);
            using var doc = JsonDocument.Parse(json);
            var models = doc.RootElement.TryGetProperty("models", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray()
                    .Select(m => m.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "")
                    .Where(n => n.Length > 0).Order(StringComparer.Ordinal).ToList()
                : [];
            return new(OllamaState.Running, models);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)   // refused, timed out, bad URL, or something else answering there
        {
            return new(AppPath() is null ? OllamaState.NotInstalled : OllamaState.InstalledNotRunning, []);
        }
    }

    /// <summary>
    /// Download a model, reporting progress 0…1 (negative while it can't be measured)
    /// and Ollama's own status text.
    /// </summary>
    public async Task PullAsync(string model, string url,
        IProgress<(double Fraction, string Status)>? progress = null, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url.Trim().TrimEnd('/') + "/api/pull")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { name = model, stream = true }),
                Encoding.UTF8, "application/json"),
        };
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
            throw new SummaryException($"Ollama couldn't download {model} (HTTP {(int)resp.StatusCode}).");

        // One JSON object per line: {"status":…, "completed":N, "total":M}.
        using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(ct));
        var succeeded = false;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var o = doc.RootElement;
            if (o.TryGetProperty("error", out var err)) throw new SummaryException($"Ollama: {err.GetString()}");
            var status = o.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "";
            succeeded |= status == "success";
            var fraction = o.TryGetProperty("total", out var t) && o.TryGetProperty("completed", out var c)
                && t.GetDouble() > 0 ? c.GetDouble() / t.GetDouble() : -1;
            progress?.Report((fraction, status));
        }
        // The stream can also just end, e.g. when Ollama is quit half-way.
        if (!succeeded) throw new SummaryException("the download was interrupted");
    }

    /// <summary>
    /// How fast a downloaded model writes here, with the context a long meeting needs, and how much
    /// of it runs on the graphics card (0…1). Null when Ollama doesn't say.
    /// </summary>
    public async Task<OllamaSpeed?> MeasureAsync(string model, string url, CancellationToken ct = default)
    {
        url = url.Trim().TrimEnd('/');
        var request = JsonSerializer.Serialize(new
        {
            model, prompt = "Write a short paragraph about why teams keep meeting notes.", stream = false,
            options = new { temperature = 0, num_ctx = 32768, num_predict = 100 }, keep_alive = "1m",
        });
        using var resp = await http.PostAsync(url + "/api/generate",
            new StringContent(request, Encoding.UTF8, "application/json"), ct);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (Number(doc.RootElement, "eval_count") is not { } tokens
            || Number(doc.RootElement, "eval_duration") is not { } nanoseconds || nanoseconds <= 0) return null;
        var speed = tokens / (nanoseconds / 1e9);

        double? onGpu = null;
        using var ps = JsonDocument.Parse(await http.GetStringAsync(url + "/api/ps", ct));
        if (ps.RootElement.TryGetProperty("models", out var loaded) && loaded.ValueKind == JsonValueKind.Array)
            foreach (var m in loaded.EnumerateArray())
                if (m.TryGetProperty("name", out var n) && (n.GetString() == model || n.GetString() == model + ":latest")
                    && Number(m, "size") is { } size && size > 0)
                    onGpu = Math.Clamp((Number(m, "size_vram") ?? 0) / size, 0, 1);
        return new(model, speed, onGpu);

        static double? Number(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    }

    /// <summary>The installed Ollama app (or CLI), or null.</summary>
    public static string? AppPath()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>
        {
            Path.Combine(local, "Programs", "Ollama", "ollama app.exe"),
            Path.Combine(local, "Programs", "Ollama", "ollama.exe"),
        };
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, "ollama.exe")));
        return candidates.FirstOrDefault(File.Exists);
    }
}
