namespace MeetingNotes.Core.Tests;

/// <summary>Grouping meetings into folders: moving notes never loses a note or its audio.</summary>
public class MeetingFoldersTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("folders-tests-").FullName;
    private MeetingStore Store => new(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } GC.SuppressFinalize(this); }

    private string At(string path) => Path.Combine(_dir, path.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string path, string? content = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        var title = Path.GetFileNameWithoutExtension(path);
        File.WriteAllText(At(path), content ?? NoteFormat.BuildNote(
            title, "2026-06-24 10-00-00", "recordings/" + title, 60, 0, "", "hi", "0.14.0"));
    }

    private Meeting Get(string title, string folder = "") =>
        Store.List().Single(m => m.Title == title && m.Folder == folder);

    [Fact]
    public void Lists_meetings_in_folders_but_not_other_notes()
    {
        Write("Top.md"); Write("Clients/Acme/Call.md");
        Write("Diary/Monday.md", "# just a note"); Write("recordings/stray.md"); Write(".trash/Old.md");
        Assert.Equal(new HashSet<string> { "Clients/Acme|Call", "|Top" }, Store.List().Select(m => m.Folder + "|" + m.Title).ToHashSet());
        Assert.Equal(["Clients", "Clients/Acme"], Store.Folders());
        Assert.All(Store.List(), m => Assert.Equal(_dir, m.Root));
    }

    [Fact]
    public void Moving_keeps_the_audio_findable_and_deletable()
    {
        Write("Call.md"); Write("recordings/Call.system.wav", "x");
        Assert.Equal("Acme", Store.CreateFolder("Acme"));
        Assert.Equal(["Acme"], Store.Folders());   // empty, but shown

        Assert.Equal(At("Acme/Call.md"), Store.Move(Get("Call"), "Acme"));
        var moved = Get("Call", "Acme");
        Assert.NotNull(AudioRetention.FindTracks(moved.Root, moved.AudioBase).System);
        Assert.Equal(moved.Path, Store.CurrentPath("recordings/Call", "Call"));

        Assert.Equal(At("Acme/Kickoff.md"), Store.Rename(moved, "Kickoff"));
        Store.Delete(Get("Kickoff", "Acme"));
        Assert.False(File.Exists(At("recordings/Call.system.wav")));
    }

    [Fact]
    public void Processing_again_writes_into_the_folder()
    {
        Write("Acme/Call.md");
        var path = Store.CurrentPath("recordings/Call", "Call");
        Store.WriteNoteAt(path, DateTime.Now, "recordings/Call", 60, 0, "", "new text", "0.14.0");
        Assert.Contains("new text", File.ReadAllText(At("Acme/Call.md")));
        Assert.Single(Store.List());
    }

    [Fact]
    public void Moving_never_overwrites_a_note_with_the_same_name()
    {
        Write("Sync.md"); Write("Acme/Sync.md");
        var path = Store.Move(Get("Sync"), "Acme")!;
        Assert.Equal(At("Acme/Sync (2).md"), path);
        Assert.Contains("# Sync (2)", File.ReadAllText(path));
        Assert.Equal(2, Store.List().Count);
    }

    [Fact]
    public void A_note_that_would_vanish_from_the_list_stays_put()
    {
        Write("Ideas.md", "# not a meeting"); Write("Acme/Call.md");
        Assert.Null(Store.Move(Get("Ideas"), "Acme"));
        Assert.True(File.Exists(At("Ideas.md")));
    }

    [Fact]
    public void Renames_and_deletes_folders_without_losing_notes()
    {
        Write("Acme/Call.md"); Write("Other/Call.md");
        Assert.Null(Store.RenameFolder("Acme", "Other"));
        Assert.Equal("acme", Store.RenameFolder("Acme", "acme"));
        Assert.Equal("Acme- 2026", Store.RenameFolder("acme", "Acme: 2026"));
        Assert.False(Store.DeleteEmptyFolder("Acme- 2026"));
        Store.Move(Get("Call", "Acme- 2026"), "");
        Write("Acme- 2026/desktop.ini", "x");
        Assert.True(Store.DeleteEmptyFolder("Acme- 2026"));
        Assert.False(Directory.Exists(At("Acme- 2026")));
        Assert.Equal(2, Store.List().Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("..")]
    [InlineData("Recordings")]
    public void Rejects_unusable_names(string name) => Assert.Null(Store.CreateFolder(name));

    [Fact]
    public void A_name_cannot_escape_or_repeat()
    {
        Assert.Equal("Team", Store.CreateFolder("Team"));
        Assert.Null(Store.CreateFolder("Team"));
        Assert.Equal("Team/-x", Store.CreateFolder("../x", "Team"));
    }

    [Fact]
    public void Builds_the_tree()
    {
        Write("Top.md"); Write("Clients/Acme/Call.md"); Write("Clients/Intro.md");
        var tree = FolderNode.Tree([.. Store.Folders(), "Empty"], Store.List());
        Assert.Equal(3, tree.Count);
        Assert.Equal(["Clients", "Empty"], tree.Folders.Select(f => f.Name));
        Assert.Equal(2, tree.Folders[0].Count);
        Assert.Equal("Clients/Acme", Assert.Single(tree.Folders[0].Folders).Path);
        Assert.Equal("Top", Assert.Single(tree.Meetings).Title);
    }

    [Fact]
    public void The_version_has_no_commit_hash() => Assert.DoesNotContain('+', BuildInfo.Version);
}
