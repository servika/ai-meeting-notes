using System.Text;
using System.Text.Json;

namespace MeetingNotes.Core;

public enum OllamaState { Running, InstalledNotRunning, NotInstalled }

/// <summary>Whether Ollama can be used right now, and which models it has.</summary>
public sealed record OllamaStatus(OllamaState State, IReadOnlyList<string> Models);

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
