namespace MeetingNotes.Core.Tests;

public class ProcessingEstimateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("estimate-tests-").FullName;
    private ProcessingEstimate New() => new(Path.Combine(_dir, "rates.json"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } GC.SuppressFinalize(this); }

    [Fact]
    public void Starts_from_the_model_then_follows_real_progress()
    {
        var e = New();
        e.Begin(100, "small");                             // seeded at 0.5
        Assert.Equal(40, e.Remaining(10, 0.05)!.Value, 3);
        Assert.Equal(38, e.Remaining(12, 0.10)!.Value, 3); // first real sample: the anchor
        Assert.Equal(80, e.Remaining(22, 0.20)!.Value, 3); // 1% per second from there on
    }

    [Fact]
    public void Learns_how_fast_this_pc_is()
    {
        New().Record(100, "small", 300);
        Assert.Equal(3, New().Rate("small"), 3);
        New().Record(100, "small", 100);
        Assert.Equal(2.2, New().Rate("small"), 3);
    }

    [Fact]
    public void A_tested_speed_is_a_start_but_never_replaces_a_real_one()
    {
        Assert.Null(New().Learned("small"));
        New().Seed("small", 0.2);
        Assert.Equal(0.2, New().Learned("small")!.Value, 6);
        New().Seed("small", 9);
        Assert.Equal(0.2, New().Rate("small"), 6);
    }

    [Fact]
    public void Says_nothing_when_it_knows_nothing()
    {
        var e = New();
        e.Begin(0, "base");
        Assert.Null(e.Remaining(5, 0));
    }

    [Theory]
    [InlineData(45, "45s")]
    [InlineData(125, "2m 05s")]
    [InlineData(3780, "1h 03m")]
    public void Formats(double seconds, string text) => Assert.Equal(text, ProcessingEstimate.Short(seconds));
}
