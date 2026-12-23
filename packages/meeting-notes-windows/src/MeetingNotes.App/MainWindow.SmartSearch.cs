using System.IO;
using System.Windows;
using System.Windows.Controls;
using MeetingNotes.Core;

namespace MeetingNotes.App;

/// <summary>A meeting found by meaning, with the passage that fits.</summary>
public sealed record RelatedRow(Meeting Meeting, string When, string Passage)
{
    public string Title => Meeting.Title;
}

// Experimental search by meaning: keeps its index up to date in the background, and
// looks up what's typed once typing pauses.
public partial class MainWindow
{
    private readonly SmartSearchIndex _smartIndex = new(
        Path.Combine(Path.GetDirectoryName(SettingsPath)!, "search-index"));
    private bool _smartSearch, _smartNeedsUpdate, _smartIndexing;
    private string _smartProblem = "", _smartQuery = "";
    private CancellationTokenSource _smartIndexCts = new(), _smartSearchCts = new();
    private List<SmartHit> _smartHits = [];

    private SmartSearchIndex.Embed SmartEmbed(string url) =>
        (inputs, keepAlive, ct) => SmartSearch.EmbedAsync(_http, url, inputs, keepAlive, ct);

    /// <summary>Read new and changed meetings, if switched on. Cheap when there's nothing new.</summary>
    private async void UpdateSmartIndex()
    {
        if (!_smartSearch) return;
        _smartNeedsUpdate = true;
        // A run in progress picks the change up when it's done: restarting it on every
        // saved note could keep a long meeting from ever being finished.
        if (_smartIndexing) return;
        _smartIndexing = true;
        while (_smartNeedsUpdate && _smartSearch)
        {
            _smartNeedsUpdate = false;
            var (meetings, embed, ct) = (_allMeetings, SmartEmbed(OllamaUrlBox.Text), _smartIndexCts.Token);
            var running = true;
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (running && _smartSearch) SmartSearchProgress.Text = $"Reading meetings: {p.Done + 1} of {p.Total}";
            });
            try
            {
                await Task.Run(() => _smartIndex.UpdateAsync(meetings, embed, () => IsBusy, progress, ct), ct);
                _smartProblem = "";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { SmartFailed(ex); }
            running = false;
            SmartSearchProgress.Text = "";
        }
        _smartIndexing = false;
    }

    private void SmartFailed(Exception ex)
    {
        _smartProblem = ex.Message;
        DiagnosticLog.Exception("smart search", ex);
    }

    /// <summary>Look for meetings about <paramref name="query"/> once typing pauses.</summary>
    private async void SearchByMeaning(string query)
    {
        if (query == _smartQuery) return;
        _smartQuery = query;
        _smartSearchCts.Cancel();
        _smartSearchCts = new();
        _smartHits = [];
        if (!_smartSearch || !SmartSearch.IsUseful(query)) return;
        var ct = _smartSearchCts.Token;
        try
        {
            await Task.Delay(500, ct);
            var embed = SmartEmbed(OllamaUrlBox.Text);
            var hits = await Task.Run(() => _smartIndex.SearchAsync(query, embed, ct: ct), ct);
            if (ct.IsCancellationRequested) return;
            _smartHits = hits;
            // Ollama is back: finish reading the notes.
            if (_smartProblem.Length > 0) { _smartProblem = ""; UpdateSmartIndex(); }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { SmartFailed(ex); }
        FillList();
    }

    /// <summary>Show what was found by meaning and isn't in <paramref name="listed"/> already.</summary>
    private void ShowRelated(string query, List<Meeting> listed)
    {
        SearchByMeaning(query);
        var rows = _smartHits
            .Select(h => (Hit: h, Meeting: _allMeetings.FirstOrDefault(m => m.Path == h.Path)))
            .Where(h => h.Meeting is not null && !listed.Contains(h.Meeting)
                && (_person is null || MeetingPeople.TookPart(_person, h.Meeting)))
            .Select(h => new RelatedRow(h.Meeting!, h.Meeting!.Date.ToString("MMM d, HH:mm"), h.Hit.Passage.ReplaceLineEndings(" ")))
            .ToList();
        RelatedList.ItemsSource = rows;
        RelatedList.SelectedItem = rows.FirstOrDefault(r => r.Meeting.Path == _current?.Path);
        RelatedPanel.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var problem = _smartSearch && SmartSearch.IsUseful(query) ? _smartProblem : "";
        SmartProblemText.Text = problem.Length > 0 ? $"Smart search is unavailable: {problem}." : "";
        SmartProblemText.Visibility = problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRelatedSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingList || RelatedList.SelectedItem is not RelatedRow row) return;
        _fillingList = true;
        MeetingList.SelectedItem = null;   // so it can be picked there again
        _fillingList = false;
        ShowMeeting(row.Meeting);
    }

    // ---- settings ----

    private void OnSmartSearchToggled(object sender, RoutedEventArgs e)
    {
        _smartSearch = SmartSearchCheck.IsChecked == true;
        SmartSearchPanel.Visibility = _smartSearch ? Visibility.Visible : Visibility.Collapsed;
        if (_loadingSettings) return;
        if (_smartSearch) { _ = CheckSmartModelAsync(); return; }
        _smartIndexCts.Cancel();
        _smartIndexCts = new();
        _smartSearchCts.Cancel();
        _smartHits = [];
        _smartQuery = _smartProblem = "";
    }

    private async void OnCheckSmartModel(object sender, RoutedEventArgs e) => await CheckSmartModelAsync();

    private async Task CheckSmartModelAsync()
    {
        if (!_smartSearch) return;
        SmartSearchStatus.Text = "Checking Ollama…";
        SmartDownloadButton.Visibility = Visibility.Collapsed;
        var status = await _ollama.StatusAsync(OllamaUrlBox.Text);
        var ready = status.State == OllamaState.Running && status.Models.Contains(SmartSearch.Model);
        SmartSearchStatus.Text = status.State switch
        {
            OllamaState.NotInstalled => "⚠ Needs Ollama, a free local model runner. Get it from the Summary tab or ollama.com, then click Refresh.",
            OllamaState.InstalledNotRunning => "⚠ Ollama isn't running. Start it, then click Refresh.",
            _ when ready => "✓ Ready.",
            _ => $"⚠ Its model isn't downloaded yet ({SmartSearch.ModelSize}).",
        };
        SmartDownloadButton.Visibility = status.State == OllamaState.Running && !ready ? Visibility.Visible : Visibility.Collapsed;
        if (ready) UpdateSmartIndex();
    }

    private async void OnDownloadSmartModel(object sender, RoutedEventArgs e)
    {
        SmartDownloadButton.IsEnabled = false;
        var running = true;
        try
        {
            await _ollama.PullAsync(SmartSearch.Model, OllamaUrlBox.Text, new Progress<(double Fraction, string Status)>(p =>
            {
                if (running) SmartSearchStatus.Text = p.Fraction < 0 ? "Downloading…" : $"Downloading: {p.Fraction:P0}";
            }));
            running = false;
            await CheckSmartModelAsync();
        }
        catch (Exception ex)
        {
            running = false;
            DiagnosticLog.Exception("smart search: download", ex);
            SmartSearchStatus.Text = "Download failed: " + ex.Message;
        }
        SmartDownloadButton.IsEnabled = true;
    }
}
