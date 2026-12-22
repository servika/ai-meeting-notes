using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using static MeetingNotes.UI.Tests.AppDriver;

namespace MeetingNotes.UI.Tests;

/// <summary>What must work on a real Windows before a release (see ROADMAP.md, "Parity between the apps").</summary>
[Trait("Suite", "App")]
public sealed class AppTests : IDisposable
{
    private static readonly string Exe = Environment.GetEnvironmentVariable("MN_APP") ?? "";
    private readonly string _vault = Directory.CreateTempSubdirectory("mn-ui-vault-").FullName;
    private readonly FakeOllama _ollama = new();

    public AppTests()
    {
        RequireCi();
        if (Directory.Exists(DataDir)) Directory.Delete(DataDir, true);
    }

    public void Dispose() => _ollama.Dispose();

    private string Meetings => Path.Combine(_vault, "Meetings");
    private string[] Notes => Directory.Exists(Meetings) ? Directory.GetFiles(Meetings, "*.md") : [];

    private void Configure()
    {
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new
        {
            Vault = _vault, MeetingsSubfolder = "Meetings", Language = "English",
            Model = Environment.GetEnvironmentVariable("MN_MODEL"),
            Engine = 1, OllamaUrl = _ollama.Url, OllamaModel = "qwen2.5:7b", DiagnosticLog = true,
        }));
    }

    private static void OpenSettings(AppDriver app) { app.Click("SettingsButton"); app.Named("Done", ControlType.Button); }

    [Fact]
    public void Settings_open_and_survive_a_restart()
    {
        using (var app = new AppDriver(Exe))
        {
            Until("first-run help", () => app.Shows("Welcome to AI Meeting Notes"));
            Assert.False(app.Get("RecordButton").IsEnabled);
            Shot("first run");

            OpenSettings(app);
            Shot("settings general");
            app.Type("VaultBox", _vault);
            Assert.Equal("Meetings", app.Value("SubfolderBox"));
            app.SetChecked("AutoStopCheck", false);
            app.Tab("Transcription");
            Shot("settings transcription");
            app.Tab("Summary");
            Thread.Sleep(3000);   // Ollama is being looked for
            Shot("settings summary ollama");
            app.Get("EngineBox").AsComboBox().Select(1);
            app.Type("ClaudeKeyBox", "test-key-123");
            app.Type("PromptBox", "My own prompt");
            Shot("settings summary claude");
            app.Tab("About");
            Shot("settings about");
            app.ClickNamed("Done");
            Until("recording to be possible", () => app.Get("RecordButton").IsEnabled);
        }

        Assert.DoesNotContain("test-key-123", File.ReadAllText(SettingsPath));

        using (var app = new AppDriver(Exe))
        {
            OpenSettings(app);
            Assert.Equal(_vault, app.Value("VaultBox"));
            Assert.False(app.Checked("AutoStopCheck"));
            Assert.True(app.Checked("DetectMeetingsCheck"));
            app.Tab("Summary");
            Assert.Equal("My own prompt", app.Value("PromptBox"));
            Assert.False(app.Shows("Add your Claude API key"));   // it was decrypted
            app.Type("ClaudeKeyBox", "");
            Until("the missing-key note", () => app.Shows("Add your Claude API key"));
        }
    }

    [Fact]
    public void A_call_is_offered_recorded_and_turned_into_one_note()
    {
        Configure();
        using var app = new AppDriver(Exe);

        using (new FakeCall())
        {
            WaitFor("the meeting card", () => app.Card);
            Thread.Sleep(500);
            Shot("meeting card");
            app.ClickNamed("Not now");
            Until("the card to close", () => app.Card is null);
            Assert.False(app.Shows("Meeting detected"));
            Thread.Sleep(9000);
            Assert.Null(app.Card);   // the same call isn't offered twice
        }
        Thread.Sleep(9000);

        using (new FakeCall())
        {
            WaitFor("the next call's card", () => app.Card);
            Until("the banner", () => app.Shows("Meeting detected"));
        }
        Until("the offer to end with the call", () => app.Card is null && !app.Shows("Meeting detected"));

        using (new FakeCall())
        {
            WaitFor("the third call's card", () => app.Card);
            app.ClickNamed("Start meeting notes");
            Until("the recording to start", () => app.Recording);
            Assert.Single(Notes);
            Shot("recording");
            FakeCall.Speak("Good morning everyone. Today we will talk about the budget for March.");

            app.Click("RenameButton");
            var box = WaitFor("the rename dialog", () => app.Main!.ModalWindows.FirstOrDefault()
                ?.FindFirstDescendant(c => c.ByControlType(ControlType.Edit)));
            box.Patterns.Value.Pattern.SetValue("Budget call");
            Shot("rename dialog");
            app.Named("OK", ControlType.Button).AsButton().Invoke();
            Until("the renamed note", () => File.Exists(Path.Combine(Meetings, "Budget call.md")));

            FakeCall.Speak("The budget is approved. Please send the report on Friday.");
            app.Click("RecordButton");
            Until("processing to finish", () => app.Status.StartsWith("Done"), 180);
            Thread.Sleep(9000);
            Assert.Null(app.Card);   // the call goes on after the recording: not offered again
        }

        var note = File.ReadAllText(Assert.Single(Notes));
        Assert.Contains("# Budget call", note);
        Assert.Contains("budget", note[note.IndexOf("## Transcript", StringComparison.Ordinal)..], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Send the report", note);
        Shot("summary");
        app.Tab("Transcript");
        Shot("transcript");
    }

    [Fact]
    public void Closing_keeps_it_running_and_quitting_keeps_the_meeting()
    {
        Configure();
        using (var app = new AppDriver(Exe))
        {
            app.Main!.Close();
            Until("the window to hide", () => app.Main is null);
            Assert.False(app.Exited(3));

            using (var second = app.StartAgain())
                Assert.True(second.WaitForExit(15000), "a second copy kept running");
            Until("the first window to come back", () => app.Main is not null);

            app.Click("RecordButton");
            Until("the recording to start", () => app.Recording);
            FakeCall.Speak("This meeting must not be lost.");
            app.Main!.Close();
            Until("the window to hide", () => app.Main is null);
            Assert.False(app.Exited(2));

            app.Tray("Quit");
            app.Named("Yes", ControlType.Button);
            Shot("quit while recording");
            app.ClickNamed("Yes");
            Assert.True(app.Exited(30), "the app did not quit");
        }

        Assert.Contains("click Re-generate", File.ReadAllText(Assert.Single(Notes)), StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(Meetings, "recordings"), "*.wav"));

        // Next launch: process it after all, first quitting halfway.
        _ollama.DelayMs = 60_000;
        using (var app = new AppDriver(Exe))
        {
            Regenerate(app);
            Until("the summary to be requested", () => _ollama.Summaries > 0, 180);
            Shot("processing");
            app.Tray("Quit");
            app.ClickNamed("Yes");
            Assert.True(app.Exited(20), "the app did not quit while processing");
        }

        _ollama.DelayMs = 0;
        using (var app = new AppDriver(Exe))
        {
            Regenerate(app);
            Until("processing to finish", () => app.Status.StartsWith("Done"), 180);
        }
        var note = File.ReadAllText(Assert.Single(Notes));
        Assert.Contains("Send the report", note);
        Assert.DoesNotContain("click Re-generate", note, StringComparison.OrdinalIgnoreCase);
        // Re-generating leaves the recording alone.
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(Meetings, "recordings"), "*.wav"));
    }

    private static void Regenerate(AppDriver app)
    {
        WaitFor("the meeting in the list", () => app.Get("MeetingList").FindFirstDescendant(c => c.ByControlType(ControlType.ListItem)))
            .AsListBoxItem().Select();
        app.Click("RegenerateButton");
    }
}
