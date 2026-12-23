using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MeetingNotes.Core;

/// <summary>
/// Experimental search by meaning: "budget cuts" finds the meeting where you "reduced
/// marketing spend". A small embedding model, run by Ollama on this computer, turns
/// passages of each note into vectors once; a search then embeds only the few words typed
/// and compares. Nothing is generated, so it's quick and light. Same rules as macOS
/// (SmartSearch.swift).
/// </summary>
public static partial class SmartSearch
{
    public const string Model = "embeddinggemma:300m-qat-q4_0";
    public const string ModelSize = "240 MB";
    /// <summary>The model's vectors can be cut short with little loss; this is a third of the full size.</summary>
    internal const int Dimensions = 256;
    /// <summary>Below this a passage has nothing to do with the query.</summary>
    internal const float MinScore = 0.33f;
    /// <summary>Weaker matches than this next to the best one are noise.</summary>
    internal const float MaxGap = 0.1f;

    internal static string QueryInput(string query) => "task: search result | query: " + query;
    internal static string PassageInput(string title, string passage) => $"title: {title} | text: {passage}";

    /// <summary>Whether a query is worth searching by meaning: not a name lookup or a stray letter.</summary>
    public static bool IsUseful(string query) => query.Trim().Length >= 3 && !query.Contains('@');

    [GeneratedRegex(@"^\s*(- )?\[\d+:\d\d(:\d\d)?\]\s*")]
    private static partial Regex Timestamp();

    /// <summary>
    /// The note as passages of about <paramref name="size"/> characters, never across
    /// sections. Leaves out the properties, the audio section, timestamps and Markdown marks.
    /// </summary>
    public static List<string> Passages(string content, int size = 1000)
    {
        var lines = content.ReplaceLineEndings("\n").Split('\n').ToList();
        if (lines[0] == "---" && lines.IndexOf("---", 1) is > 0 and var end) lines.RemoveRange(0, end + 1);
        var result = new List<string>();
        var current = new StringBuilder();
        void Flush()
        {
            var s = current.ToString();
            if (s.Any(char.IsLetter)) result.Add(s);
            current.Clear();
        }
        foreach (var raw in lines)
        {
            if (raw == "## Audio") break;
            if (raw.StartsWith('#')) { Flush(); continue; }
            var line = Timestamp().Replace(raw, "").Replace("**", "").Trim();
            if (line.StartsWith("_(", StringComparison.Ordinal) && line.EndsWith(")_", StringComparison.Ordinal)) continue;
            while (line.Length > 0)
            {
                if (current.Length > 0 && current.Length + line.Length > size) Flush();
                var cut = line.Length;
                if (cut > size)
                {
                    cut = line.LastIndexOf(' ', size - 1) is > 0 and var space ? space : size;
                    if (char.IsHighSurrogate(line[cut - 1])) cut--;
                }
                if (current.Length > 0) current.Append('\n');
                current.Append(line, 0, cut);
                line = line[cut..].Trim();
            }
        }
        Flush();
        return result;
    }

    /// <summary>
    /// Vectors for <paramref name="inputs"/> from Ollama. <paramref name="keepAlive"/>: how
    /// long the model stays in memory after.
    /// </summary>
    public static async Task<List<float[]>> EmbedAsync(HttpClient http, string url, IReadOnlyList<string> inputs,
        string keepAlive, CancellationToken ct = default)
    {
        HttpResponseMessage resp;
        try
        {
            resp = await http.PostAsync(url.Trim().TrimEnd('/') + "/api/embed", new StringContent(
                JsonSerializer.Serialize(new { model = Model, input = inputs, dimensions = Dimensions, keep_alive = keepAlive }),
                Encoding.UTF8, "application/json"), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or UriFormatException or InvalidOperationException)
        {
            throw new SummaryException("Ollama isn't running");
        }
        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            if ((int)resp.StatusCode == 404) throw new SummaryException("the search model isn't downloaded");
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (resp.IsSuccessStatusCode && doc.RootElement.TryGetProperty("embeddings", out var rows))
                {
                    var vectors = rows.EnumerateArray()
                        .Select(r => Normalized(r.EnumerateArray().Select(x => x.GetSingle()).ToArray())).ToList();
                    if (vectors.Count == inputs.Count && vectors.All(v => v.Length == Dimensions)) return vectors;
                }
                else if (doc.RootElement.TryGetProperty("error", out var error))
                    throw new SummaryException("Ollama: " + error);
            }
            catch (JsonException) { /* not Ollama's answer */ }
            throw new SummaryException($"Ollama: HTTP {(int)resp.StatusCode}");
        }
    }

    internal static float[] Normalized(float[] v)
    {
        var length = MathF.Sqrt(v.Sum(x => x * x));
        return length > 0 ? v.Select(x => x / length).ToArray() : v;
    }
}

/// <summary>A note found by meaning, with its most fitting passage.</summary>
public sealed record SmartHit(string Path, string Passage, float Score);

/// <summary>
/// The vectors of every note: in memory, and on disk so a note is only read by the model
/// once. Files are named by what was embedded, so renaming a folder or moving a note costs
/// nothing. It holds no text, and can be deleted at any time.
/// </summary>
public sealed class SmartSearchIndex(string dir)
{
    public delegate Task<List<float[]>> Embed(IReadOnlyList<string> inputs, string keepAlive, CancellationToken ct);

    private sealed record Entry(string Title, DateTime Modified, string File, float[] Vectors);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Entry> _entries = new();
    private const int Batch = 4;

    /// <summary>
    /// Read new and changed notes. Goes a few passages at a time and rests as long as it
    /// worked, so the computer stays free; waits while <paramref name="isBusy"/>
    /// (recording, processing). Call one at a time.
    /// </summary>
    public async Task UpdateAsync(IReadOnlyList<Meeting> notes, Embed embed, Func<bool>? isBusy = null,
        IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        var paths = notes.Select(n => n.Path).ToHashSet();
        foreach (var gone in _entries.Keys.Where(p => !paths.Contains(p))) _entries.TryRemove(gone, out _);
        var todo = notes.Select(n => (Note: n, Modified: File.GetLastWriteTimeUtc(n.Path)))
            .Where(n => !_entries.TryGetValue(n.Note.Path, out var e) || e.Modified != n.Modified || e.Title != n.Note.Title).ToList();
        Directory.CreateDirectory(dir);
        for (var i = 0; i < todo.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (note, modified) = todo[i];
            string content;
            try { content = await File.ReadAllTextAsync(note.Path, ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var inputs = SmartSearch.Passages(content).Select(p => SmartSearch.PassageInput(note.Title, p)).ToList();
            var file = FileName(inputs);
            var vectors = Load(file);
            if (vectors?.Length != inputs.Count * SmartSearch.Dimensions)
            {
                progress?.Report((i, todo.Count));
                var made = new List<float>();
                foreach (var part in inputs.Chunk(Batch))
                {
                    while (isBusy?.Invoke() == true) await Task.Delay(3000, ct);
                    var began = System.Diagnostics.Stopwatch.StartNew();
                    foreach (var v in await embed(part, "30s", ct)) made.AddRange(v);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(began.Elapsed.TotalSeconds, 5)), ct);
                }
                vectors = [.. made];
                Save(file, vectors);
            }
            _entries[note.Path] = new(note.Title, modified, file, vectors);
        }
        if (notes.Count > 0) Purge();
    }

    /// <summary>Notes about <paramref name="query"/>, best first.</summary>
    public async Task<List<SmartHit>> SearchAsync(string query, Embed embed, int limit = 5, CancellationToken ct = default)
    {
        if (_entries.IsEmpty) return [];
        var q = (await embed([SmartSearch.QueryInput(query)], "1m", ct))[0];
        var found = new List<(string Path, int At, float Score)>();
        foreach (var (path, e) in _entries)
        {
            var (best, at) = (-1f, 0);
            for (var n = 0; n < e.Vectors.Length / q.Length; n++)
            {
                var s = 0f;
                for (var k = 0; k < q.Length; k++) s += e.Vectors[n * q.Length + k] * q[k];
                if (s > best) (best, at) = (s, n);
            }
            if (best >= SmartSearch.MinScore) found.Add((path, at, best));
        }
        if (found.Count == 0) return [];
        var top = found.Max(f => f.Score);
        return found.Where(f => f.Score >= top - SmartSearch.MaxGap).OrderByDescending(f => f.Score).Take(limit)
            .Select(f => new SmartHit(f.Path, PassageAt(f.Path, f.At), f.Score)).ToList();
    }

    private static string PassageAt(string path, int at)
    {
        try { return SmartSearch.Passages(File.ReadAllText(path)).ElementAtOrDefault(at) ?? ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static string FileName(IEnumerable<string> inputs) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(SmartSearch.Model + "\n" + string.Join('\0', inputs)))).ToLowerInvariant() + ".vec";

    private float[]? Load(string file)
    {
        try { return MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(Path.Combine(dir, file))).ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void Save(string file, float[] vectors)
    {
        try
        {
            // Aside, then swap: a crash can't leave half a file.
            var path = Path.Combine(dir, file);
            File.WriteAllBytes(path + ".tmp", MemoryMarshal.AsBytes<float>(vectors).ToArray());
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* only costs time next launch */ }
    }

    /// <summary>Delete vectors of notes that are gone or have changed.</summary>
    private void Purge()
    {
        var used = _entries.Values.Select(e => e.File).ToHashSet();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.vec").Where(f => !used.Contains(Path.GetFileName(f))).ToList())
                File.Delete(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next time */ }
    }
}
