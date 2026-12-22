using MeetingNotes.Core;

namespace MeetingNotes.Core.Tests;

/// <summary>The search box. Checks the same cases as the macOS MeetingSearchTests.</summary>
public class MeetingSearchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mn-search-" + Guid.NewGuid().ToString("N"));
    private readonly List<Meeting> _all;

    public MeetingSearchTests()
    {
        Add("Clients/Acme/Budget", "03", "[Alice, Bob Smith]", "We approved the plan.");
        Add("Hiring", "02", "[alice, Сергій]", "Bob was mentioned.");
        Add("Retro", "01", "[]", "Nothing else.", "meeting, urgent");
        _all = new MeetingStore(_dir).List();
    }

    private void Add(string path, string day, string people, string body, string tags = "meeting")
    {
        var file = Path.Combine(_dir, path + ".md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $"---\ntype: meeting\ntags: [{tags}]\ndate: 2026-12-{day} 10-00-00\nmodel: large\npeople: {people}\n---\n\n# {Path.GetFileName(path)}\n{body}");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Theory]
    [InlineData("  ", "Budget Hiring Retro")]
    [InlineData("PLAN budget", "Budget")]
    [InlineData("plan hiring", "")]
    [InlineData("acme", "Budget")]
    [InlineData("urgent", "Retro")]
    [InlineData("сергі\u0438\u0306", "Hiring")]
    // Properties are not searched.
    [InlineData("meeting", "")]
    [InlineData("large", "")]
    // "@" looks at participants only.
    [InlineData("bob", "Budget Hiring")]
    [InlineData("@bob", "Budget")]
    [InlineData("@smi @ali", "Budget")]
    [InlineData("@ob", "")]
    [InlineData("@ali mentioned", "Hiring")]
    [InlineData("@", "Budget Hiring Retro")]
    public void Finds_meetings(string query, string titles) =>
        Assert.Equal(titles, string.Join(' ', _all.Where(m => MeetingSearch.Matches(query, m)).Select(m => m.Title)));

    [Theory]
    [InlineData("ali", "Alice 2")]
    [InlineData("bob sm", "Bob Smith 1")]
    [InlineData("@СЕР", "Сергій 1")]
    [InlineData("@", "Alice 2,Bob Smith 1,Сергій 1")]
    [InlineData("", "")]
    [InlineData("budget ali", "")]
    public void Suggests_participants(string query, string people) =>
        Assert.Equal(people, string.Join(',', MeetingSearch.Suggestions(query, _all).Select(p => $"{p.Name} {p.Count}")));
}
