using System.Net.Http.Headers;
using System.Text.Json;

namespace MeetingNotes.Core;

/// <summary>
/// Checks GitHub Releases for a newer Windows build. Privacy-safe: one
/// outbound request to the public GitHub API, throttled to once a day.
/// Port of macOS UpdateChecker.swift.
/// </summary>
public sealed class UpdateChecker(string? statePath = null)
{
    // What the last check found is kept too: checks run once a day, and the banner
    // should still be there when the app is reopened in between.
    private readonly string _statePath = statePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "MeetingNotes", "update-check.json");

    private sealed record State(
        DateTime CheckedAt = default, string? Latest = null, string? Url = null, string? Dismissed = null);
    private State _state = new();

    public string? LatestVersion => _state.Latest;
    public string? ReleaseUrl => _state.Url;
    public bool UpdateAvailable => LatestVersion is not null && IsNewer(LatestVersion, BuildInfo.Version);

    /// <summary>An update the user hasn't dismissed.</summary>
    public bool ShouldNotify => UpdateAvailable && _state.Dismissed != LatestVersion;

    /// <summary>Don't show the banner for this version again (a newer one will show).</summary>
    public void Dismiss()
    {
        _state = _state with { Dismissed = LatestVersion };
        Save();
    }

    public async Task CheckIfDueAsync(HttpClient http)
    {
        try
        {
            if (File.Exists(_statePath))
                _state = JsonSerializer.Deserialize<State>(File.ReadAllText(_statePath)) ?? new();
        }
        catch { /* unreadable: check again */ }
        if ((DateTime.UtcNow - _state.CheckedAt).TotalHours is >= 0 and < 24) return;
        await CheckAsync(http);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            File.WriteAllText(_statePath, JsonSerializer.Serialize(_state));
        }
        catch { /* best effort */ }
    }

    /// <summary>Check now. False when GitHub couldn't be asked.</summary>
    public async Task<bool> CheckAsync(HttpClient http)
    {
        try
        {
            // Bound the request: the shared HttpClient has an infinite timeout for
            // long summaries/downloads, so a hung GitHub connection must not stall
            // the update check forever.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Get,
                "https://api.github.com/repos/servika/ai-meeting-notes/releases?per_page=20");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("MeetingNotes", BuildInfo.Version));

            using var resp = await http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) return false;
            var json = await resp.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;

            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                if (rel.TryGetProperty("draft", out var d) && d.GetBoolean()) continue;
                if (rel.TryGetProperty("prerelease", out var p) && p.GetBoolean()) continue;
                if (!rel.TryGetProperty("tag_name", out var tag)) continue;
                var tagStr = tag.GetString() ?? "";
                if (!tagStr.StartsWith("win-v", StringComparison.Ordinal)) continue;

                _state = _state with
                {
                    Latest = tagStr[5..], // strip "win-v"
                    Url = rel.TryGetProperty("html_url", out var url)
                        ? url.GetString()
                        : "https://github.com/servika/ai-meeting-notes/releases/latest",
                };
                break;
            }
            return true;
        }
        catch
        {
            return false;   // best effort - don't crash on network errors
        }
        finally
        {
            // Always record the check time, even on failure, so a rate-limited or
            // offline launch doesn't re-hit GitHub on every startup.
            _state = _state with { CheckedAt = DateTime.UtcNow };
            Save();
        }
    }

    public static bool IsNewer(string a, string b)
    {
        static int[] Parts(string s)
        {
            var numeric = new string(s.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
            return numeric.Split('.').Select(p => int.TryParse(p, out var v) ? v : 0).ToArray();
        }

        var pa = Parts(a);
        var pb = Parts(b);
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : 0;
            var y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x > y;
        }
        return false;
    }
}
