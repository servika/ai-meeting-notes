using System.Globalization;
using System.Text.Json;

namespace MeetingNotes.Core;

/// <summary>
/// "Time left" for a processing run. Before real progress flows it uses the rate
/// learned for the transcription model (seeded by model size); after that it
/// extrapolates from the observed progress. Port of the macOS estimate.
/// </summary>
public sealed class ProcessingEstimate(string ratesPath)
{
    private double _total;                    // up-front estimate, seconds; 0 = unknown
    private (double At, double Progress)? _anchor;

    public void Begin(double audioSeconds, string model)
    {
        _anchor = null;
        _total = Math.Max(0, audioSeconds) * Rate(model);
    }

    /// <summary>Seconds left, or null when there is nothing to go on yet.</summary>
    public double? Remaining(double elapsed, double progress)
    {
        if (progress is > 0.07 and < 0.99)
        {
            if (_anchor is not { } a) _anchor = (elapsed, progress);
            else if (progress > a.Progress + 0.01 && elapsed > a.At)
                return (1 - progress) / ((progress - a.Progress) / (elapsed - a.At));
        }
        return _total > 0 ? Math.Max(0, _total - elapsed) : null;
    }

    /// <summary>Learn from a finished run (a moving average, so one odd run doesn't dominate).</summary>
    public void Record(double audioSeconds, string model, double processingSeconds)
    {
        if (audioSeconds <= 1 || processingSeconds <= 0) return;
        var rates = Load();
        var seen = processingSeconds / audioSeconds;
        rates[model] = rates.TryGetValue(model, out var old) && old > 0 ? old * 0.6 + seen * 0.4 : seen;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ratesPath)!);
            File.WriteAllText(ratesPath, JsonSerializer.Serialize(rates));
        }
        catch { /* best effort - only the estimate suffers */ }
    }

    /// <summary>Start from a measured rate instead of a guess, unless real runs already taught a better one.</summary>
    public void Seed(string model, double rate)
    {
        if (Learned(model) is null) Record(100, model, 100 * rate);
    }

    /// <summary>The rate real runs taught, or null before the first one.</summary>
    public double? Learned(string model) =>
        Load().TryGetValue(model, out var rate) && rate > 0 ? rate : null;

    /// <summary>Processing seconds per second of audio.</summary>
    public double Rate(string model)
    {
        if (Load().TryGetValue(model, out var learned) && learned > 0) return learned;
        var m = model.ToLowerInvariant();
        return m.Contains("large") ? 1.5 : m.Contains("medium") ? 1.0 : m.Contains("small") ? 0.5
            : m.Contains("tiny") ? 0.1 : 0.25;
    }

    private Dictionary<string, double> Load()
    {
        try
        {
            if (File.Exists(ratesPath))
                return JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(ratesPath)) ?? [];
        }
        catch { /* unreadable: start over */ }
        return [];
    }

    /// <summary>"45s", "2m 05s", "1h 03m".</summary>
    public static string Short(double seconds)
    {
        var s = Math.Max(0, (int)Math.Round(seconds));
        return s < 60 ? $"{s}s"
            : s < 3600 ? string.Create(CultureInfo.InvariantCulture, $"{s / 60}m {s % 60:D2}s")
            : string.Create(CultureInfo.InvariantCulture, $"{s / 3600}h {s % 3600 / 60:D2}m");
    }
}
