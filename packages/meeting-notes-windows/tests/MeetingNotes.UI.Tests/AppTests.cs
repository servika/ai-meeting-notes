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
            Engine = 1, OllamaModel = "qwen2.5:7b", DiagnosticLog = true,
            UseGpu = true, GpuVerified = true,   // the runner has no card: every transcript here also proves the fallback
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
            app.SetChecked("AutoStopCheck", false);
            Assert.True(app.Get("DownloadButton").IsEnabled);   // the recommended speech model, one click away
            Until("Ollama to be found", () => app.Find("OllamaStatusText")?.Name == "✓ Ollama is running.");
            app.Get("PullAdviceText").Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
            Shot("settings models");
            Assert.Null(app.Find("SubfolderBox"));   // out of the way until asked for
            app.Expand("AdvancedExpander");
            Assert.Equal("Meetings", app.Value("SubfolderBox"));
            app.Get("SubfolderBox").Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
            Shot("settings advanced");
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
            app.Expand("AdvancedExpander");
            Assert.Equal("My own prompt", app.Value("PromptBox"));
            Assert.False(app.Shows("Add your Claude API key"));   // it was decrypted
            app.Type("ClaudeKeyBox", "");
            Until("the missing-key note", () => app.Shows("Add your Claude API key"));
        }
    }

    [Fact]
    public void Testing_the_pc_recommends_models_that_can_be_applied()
    {
        Configure();
        using var app = new AppDriver(Exe);
        OpenSettings(app);
        app.Get("SpeedTestButton").Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
        app.Click("SpeedTestButton");
        Until("the test to start", () => app.Get("SpeedTestButton").Name == "Stop test");
        app.Click("SpeedTestButton");
        Until("the test to stop", () => app.Get("SpeedTestButton").Name == "Test this PC");

        // Asking for the card runs the test too: it's never just greyed out.
        app.Expand("AdvancedExpander");
        Assert.True(app.Get("GpuCheck").IsEnabled);
        app.SetChecked("GpuCheck", true);
        Until("the card's test to start", () => app.Get("GpuNote").Name.StartsWith("Testing your card first"));
        app.Get("GpuCheck").Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
        app.Named("Stop testing the card", ControlType.Button);   // shown with the spinner while it runs
        Shot("testing the card");
        WaitFor("the advice", () => app.Find("SpeedApplyButton"), 420);
        Shot("speed test");
        var advice = app.Get("SpeedText").Name;
        // The runner has no graphics card, and Ollama is ours: 100 tokens in 5 seconds.
        Assert.Contains("on the processor - an hour's meeting takes about", advice);
        Assert.Contains("qwen2.5:7b writes 20 tokens a second here", advice);
        Assert.Contains("The graphics card can't be used for speech", advice);

        app.Click("SpeedApplyButton");
        Until("the advice to be saved", () => File.ReadAllText(SettingsPath).Contains("\"UseGpu\":false"));
        app.Click("SpeedReportButton");
        Until("the report to be copied", () => app.Get("SpeedReportButton").Name == "Copied");
        Assert.False(app.Checked("GpuCheck"));   // the test couldn't confirm a card
        Assert.StartsWith("Your card can't be used for speech", app.Get("GpuNote").Name);
        Assert.Contains("\"GpuVerified\":false", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void Speakers_are_told_apart_named_and_suggested_in_other_meetings()
    {
        Configure();
        foreach (var title in new[] { "First talk", "Second talk" })
        {
            Directory.CreateDirectory(Path.Combine(Meetings, "recordings"));
            File.Copy(Environment.GetEnvironmentVariable("MN_TALK")!, Path.Combine(Meetings, "recordings", title + ".system.wav"));
            File.WriteAllText(Path.Combine(Meetings, title + ".md"),
                $"---\ntype: meeting\ndate: 2026-12-0{(title[0] == 'F' ? 2 : 1)} 10-00-00\naudio: recordings/{title}\nduration: 55\napp_version: 0.21.0\n---\n\n# {title}\n\n## Transcript\n\n_(no speech detected)_\n\n## Audio\n\n");
        }
        File.Copy(Environment.GetEnvironmentVariable("MN_TALK")!, Path.Combine(Meetings, "recordings", "Older talk.system.wav"));
        string Note(string title) => File.ReadAllText(Path.Combine(Meetings, title + ".md"));

        using var app = new AppDriver(Exe);
        OpenSettings(app);
        app.Expand("AdvancedExpander");
        Assert.False(app.Checked("SpeakersCheck"));   // nobody's voice is analyzed unasked
        app.SetChecked("SpeakersCheck", true);
        app.Click("SpeakersDownloadButton");
        Until("the models", () => app.Find("SpeakersStatus")?.Name == "✓ Ready.", 180);
        Assert.False(app.Checked("RememberVoicesCheck"));
        app.SetChecked("RememberVoicesCheck", true);
        app.Get("RememberVoicesCheck").Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
        Shot("settings speakers");
        app.ClickNamed("Done");

        void Process(string title)
        {
            app.Get("MeetingList").FindFirstDescendant(c => c.ByName(title))!.Click();
            Until("the meeting to open", () => app.Find("DetailTitle")?.Name == title);
            app.Click("RegenerateButton");
            Until("processing to finish", () => app.Status.StartsWith("Done"), 300);
            Assert.DoesNotContain("told apart", app.Status);
        }
        Process("First talk");
        Assert.Contains("**Them 1:**", Note("First talk"));
        Assert.Contains("**Them 2:**", Note("First talk"));

        app.Click("SpeakersButton");
        var dialog = WaitFor("the speakers", () => app.Dialog("Speakers"));
        dialog.FindFirstDescendant(c => c.ByAutomationId("SpeakerName0"))
            .FindFirstDescendant(c => c.ByControlType(ControlType.Edit)).Patterns.Value.Pattern.SetValue("Olena");
        dialog.FindFirstDescendant(c => c.ByName("Remember the voice of Them 1")).AsCheckBox().IsChecked = true;
        Shot("speakers dialog");
        app.ClickNamed("Save", dialog);
        Until("the voice to be learned", () => app.Status.StartsWith("Voices remembered: Olena"), 60);
        Assert.Contains("**Olena:**", Note("First talk"));
        Assert.DoesNotContain("**Them 1:**", Note("First talk"));
        Assert.Contains("  - Olena", Note("First talk"));
        Assert.DoesNotContain("Olena", File.ReadAllText(Path.Combine(DataDir, "voices.dat")));   // encrypted

        File.WriteAllText(Path.Combine(Meetings, "Older talk.md"), Note("First talk").Replace("First talk", "Older talk")
            .Replace("**Olena:**", "**Them 1:**").Replace("  - Olena\n", "").Replace("people:\n", "").Replace("2026-12-02", "2026-11-01")
            .Replace("Olena", "Them 1"));

        Process("Second talk");
        Assert.DoesNotContain("Olena", Note("Second talk"));   // only suggested, by voice alone
        app.Named("Them 1 is Olena", ControlType.Button);
        Shot("speaker suggestion");
        app.ClickNamed("Them 1 is Olena");
        Until("the name", () => Note("Second talk").Contains("**Olena:**") && Note("Second talk").Contains("  - Olena"));
        Assert.Contains("**Them 2:**", Note("Second talk"));   // the other one is still unknown
        app.Tab("Transcript");
        Shot("named speaker");

        // A meeting split before anybody was known is compared when it's opened.
        app.Get("MeetingList").FindFirstDescendant(c => c.ByName("Older talk"))!.Click();
        WaitFor("the older meeting's suggestion", () => app.Main?.FindFirstDescendant(c => c.ByName("Them 1 is not Olena")), 60);
        app.ClickNamed("Them 1 is not Olena");
        Until("the suggestion to go", () => app.Main?.FindFirstDescendant(c => c.ByName("Them 1 is not Olena")) is null);
        Assert.DoesNotContain("Olena", Note("Older talk"));

        OpenSettings(app);
        app.Expand("AdvancedExpander");
        app.Named("Rename Olena", ControlType.Button).Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
        Shot("settings voices");
        app.ClickNamed("Rename Olena");
        app.DialogInput("Rename person").Patterns.Value.Pattern.SetValue("Olha");
        app.ClickNamed("OK");
        Until("the new name everywhere", () => new[] { "First talk", "Second talk" }.All(t =>
            Note(t).Contains("**Olha:**") && Note(t).Contains("  - Olha") && !Note(t).Contains("Olena")));
        app.ClickNamed("Forget the voice of Olha");
        Until("the voice to be gone", () => !File.Exists(Path.Combine(DataDir, "voices.dat")));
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
            var box = app.DialogInput("Rename meeting");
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
    public void Meetings_can_be_grouped_into_folders()
    {
        Configure();
        Directory.CreateDirectory(Path.Combine(Meetings, "Clients", "Acme"));
        foreach (var (path, date) in new[] { ("Weekly sync", "12-03"), ("Clients/Intro", "12-02"), ("Clients/Acme/Kickoff", "12-01") })
        {
            var title = Path.GetFileName(path);
            File.WriteAllText(Path.Combine(Meetings, path + ".md"),
                $"---\ntype: meeting\ndate: 2026-{date} 10-00-00\naudio: recordings/{title}\nduration: 1800\napp_version: 0.14.0\n---\n\n# {title}\n\n## Short summary\nText.\n");
        }

        using (var app = new AppDriver(Exe))
        {
            Until("the flat list", () => app.Shows("Kickoff") && app.Shows("Weekly sync"));
            Shot("flat list");
            app.Get("FolderViewToggle").Patterns.SelectionItem.Pattern.Select();
            var meeting = app.TreeItem("Weekly sync");
            app.TreeItem("Kickoff");
            meeting.Patterns.SelectionItem.Pattern.Select();
            Until("the meeting to open", () => app.Find("DetailTitle")?.Name == "Weekly sync");
            Shot("folder tree");

            app.Click("FolderButton");
            Shot("move menu");
            app.Menu("Clients › Acme");
            Until("the note to move", () => File.Exists(Path.Combine(Meetings, "Clients", "Acme", "Weekly sync.md")));
            Assert.False(File.Exists(Path.Combine(Meetings, "Weekly sync.md")));
            Assert.Equal("Weekly sync", app.Get("DetailTitle").Name);

            app.Click("FolderButton");
            app.Menu("New folder…");
            var box = app.DialogInput("New folder");
            box.Patterns.Value.Pattern.SetValue("Team");
            app.ClickNamed("OK");
            Until("the note to move again", () => File.Exists(Path.Combine(Meetings, "Team", "Weekly sync.md")));
            app.TreeItem("Team");
            Shot("after moving");
        }
        using (var app = new AppDriver(Exe)) app.TreeItem("Team");   // the view is remembered
    }

    [Fact]
    public void Meetings_can_be_found_by_participant()
    {
        Configure();
        Directory.CreateDirectory(Meetings);
        foreach (var (title, day, people) in new[] { ("Budget", "03", "[Alice, Bob Smith]"), ("Hiring", "02", "[Alice]"), ("Retro", "01", "[]") })
            File.WriteAllText(Path.Combine(Meetings, title + ".md"),
                $"---\ntype: meeting\ntags: [meeting]\ndate: 2026-12-{day} 10-00-00\naudio: recordings/{title}\nduration: 1800\npeople: {people}\napp_version: 0.15.0\n---\n\n# {title}\n\n## Short summary\nText.\n");

        using var app = new AppDriver(Exe);
        Until("the list", () => app.Shows("Budget") && app.Shows("Retro"));
        app.Click("PeopleFilterButton");
        Shot("participant menu");
        app.Menu("Alice (2)");
        Until("only their meetings", () => app.Shows("Budget") && app.Shows("Hiring") && !app.Shows("Retro"));

        app.Click("ClearPersonFilter");
        app.Type("SearchBox", "text retro");
        Until("the search", () => app.Shows("Retro") && !app.Shows("Budget"));
        app.Type("SearchBox", "zzz");
        Until("no results", () => app.Shows("No meetings found"));
        app.Type("SearchBox", "@ali");
        Until("their meetings", () => app.Shows("Budget") && app.Shows("Hiring") && !app.Shows("Retro"));
        Shot("search suggestions");
        app.ClickNamed("Only meetings with Alice");
        Until("the filter", () => app.Find("PersonFilterText")?.Name == "With Alice" && app.Value("SearchBox") == "");

        app.Get("FolderViewToggle").Patterns.SelectionItem.Pattern.Select();
        app.TreeItem("Budget").Patterns.SelectionItem.Pattern.Select();
        app.ClickNamed("Meetings with Bob Smith");
        Until("the other filter", () => app.Find("PersonFilterText")?.Name == "With Bob Smith" && !app.Shows("Hiring"));
        Shot("filtered by participant");

        app.Click("ChoosePeopleButton");
        app.Named("Bob Smith", ControlType.MenuItem);
        Shot("choose participants");
        app.Menu("Bob Smith");   // was ticked
        Until("the name to go", () => app.Value("PeopleBox") == "Alice");
        app.Menu("Bob Smith");
        Until("the name to be back and saved", () => app.Value("PeopleBox") == "Alice, Bob Smith"
            && File.ReadAllText(Path.Combine(Meetings, "Budget.md")).Contains("person/Bob"));

        app.Type("PeopleBox", "Alice, Carol");
        app.Click("SavePeopleButton");
        Until("the tags", () => File.ReadAllText(Path.Combine(Meetings, "Budget.md")).Contains("tags: [meeting, person/Alice, person/Carol]"));
        Until("the unused filter to go", () => app.Shows("Retro"));   // nobody is called Bob Smith now
    }

    [Fact]
    public void Smart_search_finds_meetings_by_meaning()
    {
        Configure();
        Directory.CreateDirectory(Meetings);
        foreach (var (title, day, text) in new[] { ("Marketing", "02", "We will spend less on ads."), ("Lunch", "01", "Pizza again.") })
            File.WriteAllText(Path.Combine(Meetings, title + ".md"),
                $"---\ntype: meeting\ndate: 2026-12-{day} 10-00-00\naudio: recordings/{title}\nduration: 1800\napp_version: 0.17.0\n---\n\n# {title}\n\n## Short summary\n{text}\n");

        using (var app = new AppDriver(Exe))
        {
            Until("the list", () => app.Shows("Marketing"));
            app.Type("SearchBox", "budget cuts");
            Until("no word matches", () => app.Shows("No meetings found"));
            Assert.False(app.Shows("Related by meaning"));   // off until switched on

            OpenSettings(app);
            app.Expand("AdvancedExpander");
            app.SetChecked("SmartSearchCheck", true);
            Until("the model to be found", () => app.Find("SmartSearchStatus")?.Name == "✓ Ready.");
            app.Get("SmartSearchStatus").Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
            Shot("settings smart search");
            app.ClickNamed("Done");
            Until("the index", () => Directory.Exists(Path.Combine(DataDir, "search-index"))
                && Directory.GetFiles(Path.Combine(DataDir, "search-index"), "*.vec").Length == 2);
            app.Type("SearchBox", "budget planning");
            Until("the related meeting", () => app.Shows("Related by meaning") && app.Shows("We will spend less on ads."));
            Assert.False(app.Shows("Pizza"));
            Assert.False(app.Shows("No meetings found"));
            Shot("smart search");
        }
        using (var app = new AppDriver(Exe))   // it stays on
        {
            Until("the list", () => app.Shows("Marketing"));
            Thread.Sleep(1500);
            app.Type("SearchBox", "budget");
            Until("the related meeting", () => app.Shows("Related by meaning"));
        }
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
