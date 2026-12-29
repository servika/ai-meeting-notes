using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using static MeetingNotes.UI.Tests.AppDriver;

namespace MeetingNotes.UI.Tests;

/// <summary>Installs the released 0.11.0, sets it up in its own UI, then updates with the new installer.</summary>
[Trait("Suite", "Upgrade")]
public sealed class UpgradeTests
{
    // Up to 0.17.2 Setup installed for all users; since 0.17.3 for the current user.
    private static readonly string OldExe = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AI Meeting Notes", "MeetingNotes.App.exe");
    private static readonly string Exe = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "AI Meeting Notes", "MeetingNotes.App.exe");

    private static int Install(string variable)
    {
        using var setup = Process.Start(Environment.GetEnvironmentVariable(variable)!,
            "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART");
        Assert.True(setup.WaitForExit(180_000), "the installer hangs");
        return setup.ExitCode;
    }

    [Fact]
    public void Updating_keeps_settings_and_notes()
    {
        RequireCi();
        if (Directory.Exists(DataDir)) Directory.Delete(DataDir, true);
        var vault = Directory.CreateTempSubdirectory("mn-upgrade-vault-").FullName;
        var notePath = Path.Combine(vault, "Old meeting.md");
        File.WriteAllText(notePath, """
            ---
            type: meeting
            date: 2026-12-01 10-00-00
            audio: recordings/Old meeting
            duration: 1800
            app_version: 0.11.0
            ---

            # Old meeting

            ## Short summary
            Kept from before.

            ## Transcript

            [0:00] **You:** Hello.
            """);
        var note = File.ReadAllText(notePath);

        Assert.Equal(0, Install("MN_OLD_SETUP"));
        using (var old = new AppDriver(OldExe))
        {
            WaitFor("the old Settings button", () => old.Main!.FindFirstDescendant(c =>
                c.ByName("Settings").And(c.ByControlType(ControlType.Text)))).Parent.AsButton().Invoke();
            old.Type("VaultBox", vault);
            old.Type("AutoStopMinutesBox", "7");
            old.Type("VocabularyBox", "Kubernetes");
            old.Type("PromptBox", "My old prompt");
            Shot("0.11.0 settings");
            old.ClickNamed("Save settings");
            Until("0.11.0 to save", () => File.Exists(SettingsPath) && File.ReadAllText(SettingsPath).Contains("Kubernetes"));
        }

        Assert.Equal(0, Install("MN_NEW_SETUP"));
        Assert.False(File.Exists(OldExe), "the old version is still installed");
        Assert.StartsWith(Environment.GetEnvironmentVariable("MN_NEW_VERSION")!,
            FileVersionInfo.GetVersionInfo(Exe).ProductVersion);

        using var app = new AppDriver(Exe);
        Until("the old meeting in the list", () => app.Shows("Old meeting"));
        app.Click("SettingsButton");
        app.Named("Done", ControlType.Button);
        Assert.Equal(vault, app.Value("VaultBox"));
        Assert.Equal("", app.Value("SubfolderBox"));
        Assert.Equal("7", app.Value("AutoStopMinutesBox"));
        Shot("updated settings");
        app.Tab("Transcription");
        Assert.Equal("Kubernetes", app.Value("VocabularyBox"));
        app.ClickNamed("Done");
        // 0.11.0 saved the full path of its own whisper-cli, which went away with it.
        Until("the old whisper-cli path to go", () => !File.ReadAllText(SettingsPath).Contains("whisper-cli"));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(Exe)!, "vendor", "whisper-cli.exe")), "whisper-cli isn't installed");
        // The old prompt may belong to another summary model than the one now shown.
        Assert.Contains("My old prompt", File.ReadAllText(SettingsPath));
        Assert.Equal(note, File.ReadAllText(notePath));

        // An update never closes a running app (it could be recording): it stops instead.
        Assert.NotEqual(0, Install("MN_NEW_SETUP"));
        Assert.False(app.Process.HasExited);
        Assert.True(File.Exists(Exe));
    }
}
