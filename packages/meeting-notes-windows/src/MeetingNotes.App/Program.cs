using MeetingNotes.Core;
using MeetingNotes.Voice;

namespace MeetingNotes.App;

internal static class Program
{
    /// <summary>The app - or, started by itself with an argument, the engine that tells voices apart.</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is [SpeakerRecognizer.WorkerArgument, .. var work]) return VoiceWorker.Run(work);
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
