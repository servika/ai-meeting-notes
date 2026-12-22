namespace MeetingNotes.Core;

/// <summary>
/// Meetings grouped by topic: real folders inside the meetings folder, so Obsidian and
/// Explorer show the same structure. Only notes move - audio stays in <c>recordings/</c>,
/// which notes refer to by file name and relative to the root. Port of MeetingFolders.swift.
/// <para>
/// Folders are identified by their path relative to the root ("Clients/Acme"); "" is
/// the root itself.
/// </para>
/// </summary>
public static class MeetingFolders
{
    public const string Recordings = "recordings";

    public sealed record Contents(List<(string Path, string Folder)> Notes, List<string> Folders);

    /// <summary>
    /// Every meeting note under <paramref name="root"/>, and the folders worth showing.
    /// The meetings folder can be a whole vault, so below the top level only notes marked
    /// <c>type: meeting</c> count, and only folders that hold meetings or nothing at all
    /// (just created) are listed.
    /// </summary>
    public static Contents Scan(string root)
    {
        var found = new Contents([], []);
        if (Directory.Exists(root)) Walk(new DirectoryInfo(root), "", found);
        found.Folders.Sort(StringComparer.CurrentCultureIgnoreCase);
        return found;
    }

    private static (bool Meetings, bool Empty) Walk(DirectoryInfo dir, string folder, Contents found)
    {
        bool meetings = false, empty = true;
        FileSystemInfo[] items;
        try { items = dir.GetFileSystemInfos(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (false, false); }
        foreach (var item in items)
        {
            if (IsClutter(item.Name)) continue;
            if (item is DirectoryInfo sub)
            {
                // Links could lead in circles. (OneDrive folders are not links.)
                if (sub.LinkTarget is not null) continue;
                if (folder.Length == 0 && sub.Name.Equals(Recordings, StringComparison.OrdinalIgnoreCase)) continue;
                var path = Join(folder, sub.Name);
                var inside = Walk(sub, path, found);
                if (inside.Meetings || inside.Empty) found.Folders.Add(path);
                meetings |= inside.Meetings;
                empty &= inside.Empty;
                continue;
            }
            empty = false;
            if (!item.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase)) continue;
            if (folder.Length > 0 && !IsMeeting(item.FullName)) continue;
            found.Notes.Add((item.FullName, folder));
            meetings = true;
        }
        return (meetings, empty);
    }

    /// <summary>Hidden folders, and what Explorer and Finder leave behind.</summary>
    internal static bool IsClutter(string name) => name.StartsWith('.')
        || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads just the start of the file: a vault can hold thousands of other notes.</summary>
    internal static bool IsMeeting(string path)
    {
        try
        {
            using var reader = new StreamReader(path);
            var head = new char[2048];
            var n = reader.ReadBlock(head, 0, head.Length);
            return NoteFormat.FrontmatterValue("type", new string(head, 0, n)) == "meeting";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A usable folder name, or null.</summary>
    public static string? ValidName(string raw, string parent)
    {
        // Windows drops trailing dots and spaces by itself; a leading dot would hide it.
        var name = MeetingStore.Sanitize(raw).Trim('.', ' ');
        return name.Length == 0
            || (parent.Length == 0 && name.Equals(Recordings, StringComparison.OrdinalIgnoreCase)) ? null : name;
    }

    public static string Join(string parent, string name) => parent.Length == 0 ? name : parent + "/" + name;
    public static string Parent(string folder) => folder.Contains('/') ? folder[..folder.LastIndexOf('/')] : "";
    public static string Name(string folder) => folder[(folder.LastIndexOf('/') + 1)..];

    /// <summary>Is <paramref name="folder"/> this folder or somewhere below it?</summary>
    public static bool Contains(string outer, string folder) => folder == outer || folder.StartsWith(outer + "/");
}

/// <summary>One level of the folder tree. Meetings keep the order they come in.</summary>
public sealed record FolderNode(string Path, List<FolderNode> Folders, List<Meeting> Meetings)
{
    public string Name => MeetingFolders.Name(Path);

    /// <summary>Meetings here and in every folder below.</summary>
    public int Count => Meetings.Count + Folders.Sum(f => f.Count);

    public static FolderNode Tree(IEnumerable<string> folders, IEnumerable<Meeting> meetings)
    {
        var list = meetings.ToList();
        var all = new HashSet<string>();
        foreach (var start in folders.Concat(list.Select(m => m.Folder)))
            for (var f = start; f.Length > 0 && all.Add(f); f = MeetingFolders.Parent(f)) { }
        var children = all.ToLookup(MeetingFolders.Parent);
        var byFolder = list.ToLookup(m => m.Folder);
        FolderNode Node(string path) => new(path,
            children[path].OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).Select(Node).ToList(),
            byFolder[path].ToList());
        return Node("");
    }
}
