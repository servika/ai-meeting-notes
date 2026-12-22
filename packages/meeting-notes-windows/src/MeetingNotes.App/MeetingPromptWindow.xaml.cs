using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MeetingNotes.App;

/// <summary>
/// The floating "Are you in a meeting?" card, shown over whatever app you're in
/// without taking the keyboard from it. Goes away by itself after a few seconds -
/// the offer stays in the main window and the tray menu until the call ends.
/// </summary>
public partial class MeetingPromptWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(8) };

    public event Action? Accepted;
    public event Action? Declined;

    public MeetingPromptWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            // Top centre of the main screen, below any top-docked taskbar.
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Top + 8;
        };
        _timer.Tick += (_, _) => { if (!IsMouseOver) Close(); };
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Clicking the card must not pull focus out of the call either, and it has no
        // place in Alt+Tab.
        var handle = new WindowInteropHelper(this).Handle;
        SetWindowLong(handle, GwlExStyle, GetWindowLong(handle, GwlExStyle) | WsExNoActivate | WsExToolWindow);
    }

    private void OnStart(object sender, RoutedEventArgs e) { Close(); Accepted?.Invoke(); }
    private void OnNotNow(object sender, RoutedEventArgs e) { Close(); Declined?.Invoke(); }

    private const int GwlExStyle = -20, WsExNoActivate = 0x08000000, WsExToolWindow = 0x00000080;
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
