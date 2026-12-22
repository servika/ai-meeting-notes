using MeetingNotes.Core;

namespace MeetingNotes.Integration.Tests;

/// <summary>Flows that depend on a server's answers: renames mid-run, Ollama setup.</summary>
public class ServerFlowTests : VaultFixture
{
    [Fact]
    public async Task Renaming_the_note_while_it_is_processed_does_not_leave_two()
    {
        WriteTracks();
        var store = new MeetingStore(Dir);
        store.WriteNote(Title, MeetingDate, AudioBase, 0, 0, "", NoteFormat.RecordingPlaceholder, "0.12.0");
        MeetingStore.SavePeople(NotePath, ["Alice"]);
        // The user renames it while the summary model is working.
        using var server = StubSummaryServer.Start(_ =>
        {
            store.Rename(store.List().Single(), "Budget call");
            return (200, """{"response":"## Short summary\nDone.","done":true}""");
        });

        var result = await RunAsync(StubWhisper.Emitting(Dir, (0, 2, "Hello.")), Options(server));

        Assert.Equal("Budget call", Assert.Single(store.List()).Title);
        var note = await File.ReadAllTextAsync(result.NotePath);
        Assert.Contains("# Budget call", note);
        Assert.Contains("Done.", note);
        Assert.Equal(["Alice"], NoteFormat.People(note));
    }

    [Fact]
    public async Task Ollama_status_lists_installed_models()
    {
        using var server = StubSummaryServer.Start(_ => (200, """{"models":[{"name":"qwen"},{"name":"llama"}]}"""));
        var status = await new OllamaClient(new HttpClient()).StatusAsync(server.Url + "/");
        Assert.Equal(OllamaState.Running, status.State);
        Assert.Equal(["llama", "qwen"], status.Models);
    }

    [Theory]
    [InlineData("http://127.0.0.1:1")]
    [InlineData("not a url")]
    public async Task Ollama_that_cannot_be_reached_is_not_running(string url) =>
        Assert.NotEqual(OllamaState.Running, (await new OllamaClient(new HttpClient()).StatusAsync(url)).State);

    private sealed class Collect : IProgress<(double, string)>
    {
        public List<(double, string)> Seen { get; } = [];
        public void Report((double, string) v) => Seen.Add(v);
    }

    [Fact]
    public async Task Pulling_a_model_reports_progress()
    {
        using var server = StubSummaryServer.Start(_ => (200,
            "{\"status\":\"pulling manifest\"}\n{\"status\":\"pulling\",\"total\":200,\"completed\":50}\n{\"status\":\"success\"}\n"));
        var seen = new Collect();
        await new OllamaClient(new HttpClient()).PullAsync("qwen", server.Url, seen);
        Assert.Equal([(-1, "pulling manifest"), (0.25, "pulling"), (-1, "success")], seen.Seen);
        Assert.Contains("\"qwen\"", Assert.Single(server.Requests));
    }

    [Theory]
    [InlineData(200, "{\"error\":\"no such model\"}", "no such model")]
    [InlineData(200, "{\"status\":\"pulling\"}\n", "interrupted")]
    [InlineData(500, "", "HTTP 500")]
    public async Task A_failed_pull_is_an_error(int status, string body, string message)
    {
        using var server = StubSummaryServer.Start(_ => (status, body));
        var ex = await Assert.ThrowsAsync<SummaryException>(() =>
            new OllamaClient(new HttpClient()).PullAsync("x", server.Url));
        Assert.Contains(message, ex.Message);
    }

    private sealed class Canned(string body) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task A_found_update_is_remembered_between_launches_until_dismissed()
    {
        var state = Path.Combine(Dir, "update.json");
        var github = new Canned("""[{"tag_name":"v99.0.0"},{"tag_name":"win-v98.0.0","html_url":"https://x"}]""");
        using var http = new HttpClient(github);

        await new UpdateChecker(state).CheckIfDueAsync(http);
        var second = new UpdateChecker(state);
        await second.CheckIfDueAsync(http);

        Assert.Equal(1, github.Calls);
        Assert.True(second.ShouldNotify);
        Assert.Equal("98.0.0", second.LatestVersion);
        second.Dismiss();
        var third = new UpdateChecker(state);
        await third.CheckIfDueAsync(http);
        Assert.False(third.ShouldNotify);
        Assert.True(third.UpdateAvailable);
    }
}
