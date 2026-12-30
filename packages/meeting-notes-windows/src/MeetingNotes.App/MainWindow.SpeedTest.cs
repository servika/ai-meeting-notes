using System.IO;
using System.Windows;
using MeetingNotes.Core;
using Microsoft.Win32;
using Clipboard = System.Windows.Clipboard;

namespace MeetingNotes.App;

// Settings → "Test this PC": times this PC and recommends models.
public partial class MainWindow
{
    private CancellationTokenSource? _speedTestCts;
    private (SpeedTestResult Result, SpeedAdvice Advice)? _speed;

    private bool _gpuVerified;   // the test saw this card recognize speech correctly
    private bool _gpuWanted;     // switch the card on if the running test approves it

    private async void OnSpeedTest(object sender, RoutedEventArgs e)
    {
        if (_speedTestCts is not null) _speedTestCts.Cancel();
        else await RunSpeedTestAsync();
    }

    /// <summary>A card that hasn't been tested yet is tested first, and switched on only if it passes.</summary>
    private async void OnGpuChecked(object sender, RoutedEventArgs e)
    {
        if (_gpuVerified) return;
        GpuCheck.IsChecked = false;
        if (IsBusy) { GpuNote.Text = "Your card has to be tested first. Try again when the current recording or processing is finished."; return; }
        _gpuWanted = true;
        if (_speedTestCts is null) await RunSpeedTestAsync();
    }

    private async Task RunSpeedTestAsync()
    {
        var outcome = "";
        using var cts = _speedTestCts = new CancellationTokenSource();
        SpeedTestButton.Content = "Stop test";
        SpeedReportButton.Content = "Copy report";
        SpeedApplyButton.Visibility = SpeedReportButton.Visibility = Visibility.Collapsed;
        SpeedProgress.Visibility = SpeedSpinner.Visibility = SpeedText.Visibility = Visibility.Visible;
        // Its own copy, so the test never adds a model to the user's list.
        var model = Path.Combine(Path.GetTempPath(), "meeting-notes-speed-test.bin");
        try
        {
            const string downloading = "Downloading the test model…";
            Show(0, downloading);
            await new ModelDownloader(_http).DownloadAsync(SpeedTest.Model,
                new Progress<double>(p => { if (SpeedText.Text == downloading) Show(p * 0.4, downloading); }),
                cts.Token, model);

            var test = new SpeedTest(ModelDownloader.ResolveWhisperCli(), ModelDownloader.ResolveGpuWhisperCli(),
                model, Path.Combine(AppContext.BaseDirectory, "speed-test.wav"));
            var progress = new Progress<(double Fraction, string Status)>(p => Show(0.4 + p.Fraction * 0.5, p.Status));
            var (cpu, gpu, problem, gpuName) = await Task.Run(() => test.RunAsync(progress, cts.Token), cts.Token);

            var pc = ReadPcInfo(gpuName);
            Show(0.9, "Testing the summary model…");
            var result = new SpeedTestResult(pc, cpu, gpu, problem, await MeasureOllamaAsync(pc, cts.Token));
            var advice = SpeedTest.Advise(result, _transcriptionRates.Learned);
            _speed = (result, advice);
            _gpuVerified = gpu is not null;
            if (gpu is null) GpuCheck.IsChecked = false;
            else if (_gpuWanted) GpuCheck.IsChecked = true;
            outcome = gpu is not null ? "✓ Your card passed the test. Meetings are transcribed on it from now on."
                : $"Your card can't be used for speech: {(problem ?? "it failed the test").TrimEnd('.')}. The processor does the work.";
            SaveSettings();
            DiagnosticLog.Write("speed test:\n" + SpeedReport());
            SpeedText.Text = Describe(result, advice);
            SpeedApplyButton.Visibility = SpeedReportButton.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) { outcome = SpeedText.Text = "Test stopped."; }
        catch (Exception ex)
        {
            DiagnosticLog.Exception("speed test", ex);
            outcome = SpeedText.Text = "The test failed: " + ex.Message;
        }
        finally
        {
            _speedTestCts = null;
            if (_gpuWanted) GpuNote.Text = outcome;
            _gpuWanted = false;
            SpeedTestButton.Content = "Test this PC";
            SpeedProgress.Visibility = SpeedSpinner.Visibility = GpuTestPanel.Visibility = Visibility.Collapsed;
            foreach (var f in new[] { model, model + ".part" })
                try { File.Delete(f); } catch { /* best effort */ }
        }

        void Show(double fraction, string status)
        {
            if (_speedTestCts != cts) return;   // a late report
            SpeedProgress.Value = fraction;
            SpeedText.Text = status;
            if (!_gpuWanted) return;
            GpuTestPanel.Visibility = Visibility.Visible;
            GpuProgress.Value = fraction;
            GpuNote.Text = "Testing your card first. " + status;
        }
    }

    /// <summary>Time the recommended summary model if it's downloaded, else the one in use.</summary>
    private async Task<OllamaSpeed?> MeasureOllamaAsync(PcInfo pc, CancellationToken ct)
    {
        var have = (await _ollama.StatusAsync(OllamaClient.LocalUrl, ct)).Models;
        var model = new[] { ModelAdvice.Ollama(pc.RamGB, pc.VramGB), OllamaModelBox.Text.Trim() }.FirstOrDefault(have.Contains);
        if (model is null) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        try { return await _ollama.MeasureAsync(model, OllamaClient.LocalUrl, limit.Token); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { DiagnosticLog.Exception("speed test: ollama", ex); return null; }
    }

    private static string Describe(SpeedTestResult r, SpeedAdvice a)
    {
        var card = r.Pc.Gpu.Length == 0 ? "no graphics card found"
            : r.Pc.Gpu + (r.Pc.HasDedicatedGpu ? $", {r.Pc.VramGB:0} GB" : " (shares the PC's memory)");
        var speech = $"Speech: {a.Whisper} on the {(a.UseGpu ? "graphics card" : "processor")}"
            + (a.SecondsPerHour <= 0 ? "." : $" - an hour's meeting takes about {Math.Max(1, Math.Round(a.SecondsPerHour / 60)):0} min"
                + (a.Measured ? ", going by your meetings." : " (an estimate; it gets better with real meetings)."));
        var summary = $"Summary: {a.Summary}"
            + (r.Ollama is { } o ? $" - {o.Model} writes {o.TokensPerSecond:0} tokens a second here"
                + (o.OnGpu is { } g ? $", {g:P0} on the graphics card" : "") + "." : ".");
        return string.Join("\n", new[]
        {
            $"{r.Pc.Cpu} · {r.Pc.RamGB} GB · {card}", speech, summary,
            r.GpuProblem is null ? null : $"The graphics card can't be used for speech: {r.GpuProblem.TrimEnd('.')}.",
        }.Where(l => l is not null));
    }

    private void OnApplySpeedAdvice(object sender, RoutedEventArgs e)
    {
        if (_speed is not { } s) return;
        GpuCheck.IsChecked = s.Advice.UseGpu;
        ModelBox.SelectedValue = ModelDownloader.ModelPath(s.Advice.Whisper);
        if (s.Advice.SecondsPerHour > 0)
            _estimate.Seed(SpeedTest.RateKey(s.Advice.Whisper, s.Advice.UseGpu), s.Advice.SecondsPerHour / 3600);
        if (!UsesClaude)
        {
            OllamaModelBox.Text = s.Advice.Summary;
            OnSummaryModelChanged(sender, e);
        }
        SaveSettings();
        SpeedApplyButton.Visibility = Visibility.Collapsed;
        SpeedText.Text += "\n✓ Selected below. Click Download next to a model you don't have yet.";
    }

    private void OnCopySpeedReport(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetDataObject(SpeedReport(), true); SpeedReportButton.Content = "Copied"; }
        catch (Exception ex) { DiagnosticLog.Exception("speed test: copy", ex); }   // another app holds the clipboard
    }

    private string SpeedReport() => _speed is not { } s ? "" : SpeedTest.Report(s.Result, s.Advice, AppVersion,
        System.Runtime.InteropServices.RuntimeInformation.OSDescription);

    /// <summary>Processor, memory and the strongest graphics card, as Windows knows them.</summary>
    private static PcInfo ReadPcInfo(string? usedGpu)
    {
        string cpu = "Unknown processor", gpu = "";
        double vram = 0;
        try
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                cpu = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? cpu;
            using var adapters = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in adapters?.GetSubKeyNames().Where(n => n.All(char.IsAsciiDigit)) ?? [])
                using (var a = adapters!.OpenSubKey(name))
                {
                    if (a?.GetValue("DriverDesc") is not string title) continue;
                    var gb = (a.GetValue("HardwareInformation.qwMemorySize") is long bytes ? bytes : 0) / 1_073_741_824.0;
                    if (gpu.Length == 0 || gb > vram) (gpu, vram) = (title, gb);
                }
        }
        catch (Exception ex) { DiagnosticLog.Exception("speed test: hardware", ex); }
        return new(cpu, ModelAdvice.SystemRamGB, vram >= PcInfo.DedicatedGB || usedGpu is null ? gpu : usedGpu, vram);
    }
}
