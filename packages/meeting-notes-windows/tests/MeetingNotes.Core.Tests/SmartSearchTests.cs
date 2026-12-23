using System.Net;
using System.Text;
using MeetingNotes.Core;

namespace MeetingNotes.Core.Tests;

/// <summary>Search by meaning. Checks the same cases as the macOS SmartSearchTests.</summary>
public class SmartSearchTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mn-smart-").FullName;
    private string IndexDir => Path.Combine(_dir, "index");
    private int _read;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    // A stand-in model that knows two subjects, and counts what it was asked to read.
    private Task<List<float[]>> Model(IReadOnlyList<string> inputs, string keepAlive, CancellationToken ct)
    {
        _read += inputs.Count;
        return Task.FromResult(inputs.Select(text =>
        {
            var v = new float[SmartSearch.Dimensions];
            bool Has(string s) => text.Contains(s, StringComparison.OrdinalIgnoreCase);
            v[Has("budget") || Has("spend") ? 0 : Has("hiring") || Has("candidate") ? 1 : 2] = 1;
            return v;
        }).ToList());
    }

    private Meeting Note(string title, string text, int day = 1)
    {
        var path = Path.Combine(_dir, title + ".md");
        File.WriteAllText(path, $"---\ntype: meeting\n---\n\n# {title}\n\n## Summary\n{text}\n");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc));
        return new Meeting(path, title, default, 0, "", 0);
    }

    [Fact]
    public void Splits_a_note_into_passages()
    {
        const string content = "---\ntype: meeting\n---\n\n# T\n\n## Summary\nShort **text**.\n\n## Transcript\n\n[0:05] **You:** Hi there\n[1:02:03] **Them:** Hello\n_(no speech detected)_\n---\n\n## Audio\n\n![[a.wav]]\n";
        Assert.Equal(["Short text.", "You: Hi there\nThem: Hello\n---"], SmartSearch.Passages(content));
        Assert.Equal(["aaa bbb", "ccc"], SmartSearch.Passages("aaa bbb ccc", 8));
        Assert.Equal(["aaaa", "aaaa", "aa"], SmartSearch.Passages("aaaaaaaaaa", 4));
        Assert.Equal(["aaaa\nbbbb", "cccc"], SmartSearch.Passages("aaaa\nbbbb\ncccc", 8));
        Assert.Empty(SmartSearch.Passages(""));
    }

    [Theory]
    [InlineData("budget", true)]
    [InlineData("", false)]
    [InlineData(" ab ", false)]
    [InlineData("@bob", false)]
    [InlineData("@bob budget", false)]
    public void Knows_which_queries_are_useful(string query, bool useful) => Assert.Equal(useful, SmartSearch.IsUseful(query));

    [Fact]
    public async Task Finds_by_meaning_and_reads_each_note_once()
    {
        List<Meeting> notes = [Note("Money", "We spend less."), Note("People", "A good candidate."), Note("Lunch", "Pizza.")];
        var index = new SmartSearchIndex(IndexDir);
        await index.UpdateAsync(notes, Model);
        Assert.Equal([new SmartHit(notes[0].Path, "We spend less.", 1)], await index.SearchAsync("budget cuts", Model));
        Assert.Equal(4, _read);

        // Another launch: nothing is read again, except the note that changed.
        notes[2] = Note("Lunch", "Hiring a cook.", 2);
        var later = new SmartSearchIndex(IndexDir);
        await later.UpdateAsync(notes, Model);
        Assert.Equal(5, _read);
        Assert.Equal(3, Directory.GetFiles(IndexDir).Length);
        Assert.Equal([notes[2].Path, notes[1].Path], (await later.SearchAsync("candidate", Model)).Select(h => h.Path).Order());

        // A deleted note is no longer found.
        await later.UpdateAsync([notes[1]], Model);
        Assert.Empty(await later.SearchAsync("budget", Model));
    }

    [Fact]
    public async Task Failure_is_reported_and_retried()
    {
        List<Meeting> notes = [Note("Money", "We spend less.")];
        var index = new SmartSearchIndex(IndexDir);
        await Assert.ThrowsAsync<SummaryException>(() =>
            index.UpdateAsync(notes, (_, _, _) => throw new SummaryException("Ollama isn't running")));
        await index.UpdateAsync(notes, Model);
        Assert.Single(await index.SearchAsync("budget", Model));
    }

    private sealed class Answer(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string Asked = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked = request.RequestUri + " " + await request.Content!.ReadAsStringAsync(ct);
            return new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Talks_to_Ollama()
    {
        var row = "[" + string.Join(',', Enumerable.Range(0, SmartSearch.Dimensions).Select(i => i == 0 ? "2" : "0")) + "]";
        var ok = new Answer(HttpStatusCode.OK, $"{{\"embeddings\":[{row}]}}");
        Assert.Equal(1f, (await SmartSearch.EmbedAsync(new HttpClient(ok), "http://x/", ["hi"], "30s"))[0][0]);
        Assert.StartsWith("http://x/api/embed ", ok.Asked);
        Assert.Contains("\"keep_alive\":\"30s\"", ok.Asked);

        async Task<string> Error(HttpStatusCode status, string body) => (await Assert.ThrowsAsync<SummaryException>(() =>
            SmartSearch.EmbedAsync(new HttpClient(new Answer(status, body)), "http://x", ["hi"], "30s"))).Message;
        Assert.Equal("the search model isn't downloaded", await Error(HttpStatusCode.NotFound, "{\"error\":\"not found\"}"));
        Assert.Equal("Ollama: out of memory", await Error(HttpStatusCode.InternalServerError, "{\"error\":\"out of memory\"}"));
        Assert.Equal("Ollama: HTTP 502", await Error(HttpStatusCode.BadGateway, "<html>"));
        Assert.Equal("Ollama isn't running", (await Assert.ThrowsAsync<SummaryException>(() =>
            SmartSearch.EmbedAsync(new HttpClient(), "http://127.0.0.1:9", ["hi"], "30s"))).Message);
    }
}
