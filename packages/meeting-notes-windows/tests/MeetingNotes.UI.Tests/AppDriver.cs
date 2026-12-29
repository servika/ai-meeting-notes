using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace MeetingNotes.UI.Tests;

/// <summary>Starts the app and operates it the way a user would. Elements are found by their x:Name.</summary>
public sealed class AppDriver : IDisposable
{
    public static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MeetingNotes");
    public static string SettingsPath => Path.Combine(DataDir, "settings.json");

    private readonly UIA3Automation _ui = new();
    private readonly string _exe;
    private static int _shot;

    public Process Process { get; }

    public AppDriver(string exe)
    {
        _exe = exe;
        Process = Process.Start(exe);
        try { WaitFor("the main window", () => Find("RecordButton"), 40); }
        catch { Dispose(); throw; }
    }

    /// <summary>These tests replace the user's settings: never on somebody's own PC.</summary>
    public static void RequireCi()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true")
            throw new InvalidOperationException("UI tests overwrite this user's app settings; they run only in CI.");
    }

    public static T WaitFor<T>(string what, Func<T?> probe, double seconds = 15) where T : class
    {
        var clock = Stopwatch.StartNew();
        Exception? last = null;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            try { if (probe() is { } found) return found; }
            catch (Exception ex) { last = ex; }   // elements come and go while we look
            Thread.Sleep(200);
        }
        Shot("FAILED " + what);
        throw new TimeoutException($"Waited {seconds}s for {what}. {last?.Message}");
    }

    public static void Until(string what, Func<bool> condition, double seconds = 15) =>
        WaitFor(what, () => condition() ? "" : null, seconds);

    public static void Shot(string name)
    {
        var dir = Environment.GetEnvironmentVariable("MN_SHOTS") ?? Path.GetTempPath();
        Directory.CreateDirectory(dir);
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
        try { Capture.Screen().ToFile(Path.Combine(dir, $"{++_shot:D2} {name}.png")); } catch { }
    }

    // ---- windows and elements ----

    private AutomationElement[] Windows() =>
        _ui.GetDesktop().FindAllChildren(c => c.ByProcessId(Process.Id));

    public Window? Main => Windows().FirstOrDefault(w => w.Name == "AI Meeting Notes")?.AsWindow();
    public Window? Card => Windows().FirstOrDefault(w => w.Name == "Meeting detected")?.AsWindow();

    /// <summary>The text field of an input dialog, found by the dialog's title.</summary>
    public AutomationElement DialogInput(string title) => WaitFor($"the \"{title}\" dialog", () =>
        Windows().SelectMany(w => w.FindAllChildren(c => c.ByControlType(ControlType.Window)).Prepend(w))
            .FirstOrDefault(w => w.Name == title)?.FindFirstDescendant(c => c.ByControlType(ControlType.Edit)));

    public AutomationElement? Dialog(string title) => Windows()
        .SelectMany(w => w.FindAllChildren(c => c.ByControlType(ControlType.Window)).Prepend(w)).FirstOrDefault(w => w.Name == title);

    public AutomationElement? Find(string id) => Main?.FindFirstDescendant(c => c.ByAutomationId(id));
    public AutomationElement Get(string id) => WaitFor(id, () => Find(id));
    public bool Shows(string text) => Texts().Any(t => t.Contains(text));
    private IEnumerable<string> Texts() =>
        Main?.FindAllDescendants(c => c.ByControlType(ControlType.Text)).Select(t => t.Name) ?? [];

    /// <summary>A button (or menu item, tab…) by its caption, in any of the app's windows.</summary>
    public AutomationElement Named(string name, ControlType type) => WaitFor($"{type} \"{name}\"", () =>
        Windows().Select(w => w.FindFirstDescendant(c => c.ByName(name).And(c.ByControlType(type))))
            .FirstOrDefault(e => e is not null));

    public AutomationElement TreeItem(string name) => WaitFor($"\"{name}\" in the tree", () =>
        Find("MeetingTree")?.FindFirstDescendant(c => c.ByName(name).And(c.ByControlType(ControlType.TreeItem))));
    public void Menu(string item) => Named(item, ControlType.MenuItem).AsMenuItem().Invoke();

    public void Click(string id) => Get(id).AsButton().Invoke();
    public void ClickNamed(string name, AutomationElement within) =>
        within.FindFirstDescendant(c => c.ByName(name).And(c.ByControlType(ControlType.Button))).AsButton().Invoke();
    public void ClickNamed(string name) => Named(name, ControlType.Button).AsButton().Invoke();
    public void Tab(string name) { Named(name, ControlType.TabItem).AsTabItem().Select(); Thread.Sleep(400); }
    public void Expand(string id) { Get(id).Patterns.ExpandCollapse.Pattern.Expand(); Thread.Sleep(400); }
    public void Type(string id, string text) => Get(id).Patterns.Value.Pattern.SetValue(text);
    public string Value(string id) => Get(id).Patterns.Value.Pattern.Value.Value;
    public bool Checked(string id) => Get(id).AsCheckBox().IsChecked == true;
    public void SetChecked(string id, bool on) => Get(id).AsCheckBox().IsChecked = on;
    public string Status => Find("StatusText")?.Name ?? "";
    public bool Recording => Find("RecordButton")?.Name.Contains("Stop") == true;

    public bool Exited(int seconds) => Process.WaitForExit(seconds * 1000);
    public Process StartAgain() => Process.Start(_exe);

    // ---- tray ----

    /// <summary>
    /// Right-click the tray icon and choose an item. The taskbar may hide the icon, so
    /// the click is delivered to the icon's own window, as Explorer would.
    /// </summary>
    public void Tray(string item)
    {
        const int trayMessage = 0x0400 + 1024, rightButtonUp = 0x0205;   // NotifyIcon's WM_TRAYMOUSEMESSAGE
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            var cls = new StringBuilder(256);
            GetClassName(hwnd, cls, cls.Capacity);
            if (pid == Process.Id && cls.ToString().StartsWith("WindowsForms10."))
                PostMessage(hwnd, trayMessage, 0, rightButtonUp);
            return true;
        }, 0);
        var found = WaitFor($"tray item \"{item}\"", () => _ui.GetDesktop()
            .FindFirstDescendant(c => c.ByProcessId(Process.Id).And(c.ByName(item)).And(c.ByControlType(ControlType.MenuItem))));
        Shot("tray menu");
        // A real click: UI Automation's own "invoke" blocks while Quit asks its question.
        var r = found.BoundingRectangle;
        FlaUI.Core.Input.Mouse.Click(new System.Drawing.Point(r.X + r.Width / 2, r.Y + r.Height / 2));
    }

    private delegate bool EnumProc(nint hwnd, nint param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, nint param);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, int msg, nint wParam, nint lParam);

    /// <summary>End the process the hard way, so only what was already saved survives.</summary>
    public void Dispose()
    {
        try { if (!Process.HasExited) { Process.Kill(true); Process.WaitForExit(5000); } } catch { }
        _ui.Dispose();
    }
}
