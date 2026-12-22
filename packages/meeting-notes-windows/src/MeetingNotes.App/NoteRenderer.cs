using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using MeetingNotes.Core;
using FontFamily = System.Windows.Media.FontFamily;

namespace MeetingNotes.App;

/// <summary>Turns a parsed note (<see cref="NoteView"/>) into documents for the Summary and Transcript tabs.</summary>
internal static class NoteRenderer
{
    private const string Primary = "TextFillColorPrimaryBrush", Secondary = "TextFillColorSecondaryBrush",
        Accent = "AccentTextFillColorPrimaryBrush", Card = "ControlFillColorDefaultBrush";

    public static FlowDocument Summary(string content)
    {
        var doc = NewDocument();
        var sections = NoteView.Summary(content);
        if (sections.Count == 0) doc.Blocks.Add(Hint("No summary yet."));
        foreach (var s in sections)
        {
            var card = new Section { Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 12) };
            card.SetResourceReference(Block.BackgroundProperty, Card);
            card.Blocks.Add(Heading(s.Title, 15, Accent));

            // Topics ("### …") each get their own block with an accent bar.
            var target = card.Blocks;
            foreach (var line in s.Lines)
            {
                if (line.Kind == NoteLineKind.Heading)
                {
                    var topic = new Section
                    {
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(10, 0, 0, 0), Margin = new Thickness(0, 8, 0, 4),
                    };
                    topic.SetResourceReference(Block.BorderBrushProperty, Accent);
                    topic.Blocks.Add(Heading(line.Text, 14, Primary));
                    card.Blocks.Add(topic);
                    target = topic.Blocks;
                }
                else target.Add(Line(line));
            }
            doc.Blocks.Add(card);
        }
        return doc;
    }

    public static FlowDocument Transcript(string content)
    {
        var doc = NewDocument();
        var lines = NoteView.Transcript(content);
        if (lines.Count == 0) doc.Blocks.Add(Hint("No transcript yet."));
        foreach (var line in lines)
        {
            var p = new Paragraph { Margin = new Thickness(0, line.Speaker.Length > 0 ? 10 : 2, 0, 0) };
            if (line.Speaker.Length > 0)
                p.Inlines.Add(Styled(line.Speaker + "  ", line.Speaker == "You" ? Accent : Secondary, FontWeights.SemiBold));
            if (line.Marker.Length > 0)
                p.Inlines.Add(Styled(line.Marker + "  ", Secondary, size: 11));
            if (line.Speaker.Length > 0) p.Inlines.Add(new LineBreak());
            AddInline(p, line.Text);
            doc.Blocks.Add(p);
        }
        return doc;
    }

    private static FlowDocument NewDocument()
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"), FontSize = 13.5, PagePadding = new Thickness(14),
            TextAlignment = TextAlignment.Left, IsOptimalParagraphEnabled = false,
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, Primary);
        return doc;
    }

    private static Paragraph Heading(string text, double size, string brush)
    {
        var p = new Paragraph { FontSize = size, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        p.SetResourceReference(TextElement.ForegroundProperty, brush);
        AddInline(p, text);
        return p;
    }

    private static Paragraph Hint(string text)
    {
        var p = new Paragraph(new Run(text));
        p.SetResourceReference(TextElement.ForegroundProperty, Secondary);
        return p;
    }

    private static Paragraph Line(NoteLine line)
    {
        var marker = line.Kind switch
        {
            NoteLineKind.Bullet => "•", NoteLineKind.Numbered => line.Marker,
            NoteLineKind.Todo => "☐", NoteLineKind.Done => "☑", _ => "",
        };
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 5) };
        if (marker.Length > 0)
        {
            p.Margin = new Thickness(20, 0, 0, 5);
            p.TextIndent = -18;
            p.Inlines.Add(Styled(marker + "  ", line.Kind == NoteLineKind.Done ? Accent : Secondary));
        }
        AddInline(p, line.Text);
        return p;
    }

    private static Run Styled(string text, string brush, FontWeight? weight = null, double? size = null)
    {
        var run = new Run(text);
        run.SetResourceReference(TextElement.ForegroundProperty, brush);
        if (weight is { } w) run.FontWeight = w;
        if (size is { } s) run.FontSize = s;
        return run;
    }

    private static void AddInline(Paragraph p, string text)
    {
        foreach (var r in NoteView.Inline(text))
        {
            var run = new Run(r.Text);
            if (r.Bold) run.FontWeight = FontWeights.SemiBold;
            if (r.Italic) run.FontStyle = FontStyles.Italic;
            if (r.Code) run.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            if (r.Url is not null && Uri.TryCreate(r.Url, UriKind.Absolute, out var uri))
            {
                var link = new Hyperlink(run) { NavigateUri = uri, ToolTip = r.Url };
                link.RequestNavigate += (_, e) =>
                {
                    e.Handled = true;
                    try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
                };
                p.Inlines.Add(link);
            }
            else p.Inlines.Add(run);
        }
    }
}
