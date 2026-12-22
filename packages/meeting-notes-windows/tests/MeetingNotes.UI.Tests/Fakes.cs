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
    public string Url { get; }
    public volatile int DelayMs;
    public volatile int Summaries;

    public FakeOllama()
    {
        Url = $"http://localhost:{Random.Shared.Next(20000, 40000)}";
        _http.Prefixes.Add(Url + "/");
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

    private async Task Answer(HttpListenerContext ctx)
    {
        try
        {
            string body;
            if (ctx.Request.Url!.AbsolutePath == "/api/tags") body = """{"models":[{"name":"qwen2.5:7b"}]}""";
            else
            {
                Summaries++;
                await Task.Delay(DelayMs);
                body = JsonSerializer.Serialize(new
                {
                    done = true,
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
