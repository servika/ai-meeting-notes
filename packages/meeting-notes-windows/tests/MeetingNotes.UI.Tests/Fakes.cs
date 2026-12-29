using System.Net;
using System.Text;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace MeetingNotes.UI.Tests;

/// <summary>Another app in a call: holds the microphone open, optionally with somebody talking.</summary>
public sealed class FakeCall : IDisposable
{
    private readonly WasapiCapture _mic = new();
    public FakeCall() => _mic.StartRecording();

    /// <summary>Say it through the speakers. The virtual cable feeds that back as the microphone.</summary>
    public static void Speak(string text)
    {
        dynamic voice = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice")!)!;
        voice.Speak(text, 0);
    }

    public void Dispose() { _mic.StopRecording(); _mic.Dispose(); }
}

/// <summary>An Ollama server with one model and a canned summary.</summary>
public sealed class FakeOllama : IDisposable
{
    private readonly HttpListener _http = new();
    public volatile int DelayMs;
    public volatile int Summaries;

    public FakeOllama()
    {
        _http.Prefixes.Add("http://localhost:11434/");   // where the app expects Ollama
        _http.Start();
        _ = Task.Run(async () =>
        {
            while (_http.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _http.GetContextAsync(); } catch { return; }
                _ = Task.Run(() => Answer(ctx));
            }
        });
    }

    // A stand-in search model that knows one subject: money.
    private static string Embed(JsonDocument request) => JsonSerializer.Serialize(new
    {
        embeddings = request.RootElement.GetProperty("input").EnumerateArray().Select(i =>
        {
            var v = new float[256];
            var text = i.GetString()!.ToLowerInvariant();
            v[text.Contains("budget") || text.Contains("spend") ? 0 : 1] = 1;
            return v;
        }),
    });

    private async Task Answer(HttpListenerContext ctx)
    {
        try
        {
            string body;
            if (ctx.Request.Url!.AbsolutePath == "/api/tags") body = """{"models":[{"name":"embeddinggemma:300m-qat-q4_0"},{"name":"qwen2.5:7b"}]}""";
            else if (ctx.Request.Url.AbsolutePath == "/api/ps") body = """{"models":[{"name":"qwen2.5:7b","size":100,"size_vram":0}]}""";
            else if (ctx.Request.Url.AbsolutePath == "/api/embed") body = Embed(await JsonDocument.ParseAsync(ctx.Request.InputStream));
            else
            {
                Summaries++;
                await Task.Delay(DelayMs);
                body = JsonSerializer.Serialize(new
                {
                    done = true, eval_count = 100, eval_duration = 5_000_000_000,
                    response = "## Short summary\nThe team agreed on the **budget**.\n\n## Topics discussed\n### Budget\n- Approved for March\n\n## Action items\n- [ ] Send the report\n- [x] Book the room",
                });
            }
            var bytes = Encoding.UTF8.GetBytes(body);
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
        catch { }   // the app hung up, e.g. processing was stopped
    }

    public void Dispose() => _http.Close();
}
