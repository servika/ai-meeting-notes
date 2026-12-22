using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MeetingNotes.Core;
using Control = System.Windows.Controls.Control;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace MeetingNotes.App;

/// <summary>A folder in the meetings tree, holding <see cref="FolderRow"/>s and <see cref="MeetingRow"/>s.</summary>
public sealed class FolderRow(FolderNode node, List<object> items, bool expanded, Action<string, bool> onExpanded)
{
    public string Path => node.Path;
    public string Name => node.Name;
    public string Title => node.Name;   // accessible name, shared with MeetingRow
    public int Count => node.Count;
    public List<object> Items => items;
    public bool IsSelected { get; set; }

    private bool _expanded = expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set { if (_expanded != value) { _expanded = value; onExpanded(Path, value); } }
    }
}

// Meetings grouped into folders: the tree view, and moving meetings around.
public partial class MainWindow
{
    private bool _asFolders;
    private HashSet<string> _collapsedFolders = [];   // new folders start open

    private void OnMeetingsViewChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        _asFolders = FolderViewToggle.IsChecked == true;
        MeetingTree.Visibility = _asFolders ? Visibility.Visible : Visibility.Collapsed;
        MeetingList.Visibility = _asFolders ? Visibility.Collapsed : Visibility.Visible;
        if (_loadingSettings) return;
        FillList();
        SaveSettings();
    }

    private void FillTree(FolderNode root, bool expandAll)
    {
        void Expanded(string path, bool open)
        {
            if (expandAll) return;
            if (open) _collapsedFolders.Remove(path); else _collapsedFolders.Add(path);
        }
        List<object> Items(FolderNode node) =>
        [
            .. node.Folders.Select(f => new FolderRow(f, Items(f),
                expandAll || !_collapsedFolders.Contains(f.Path), Expanded)),
            .. node.Meetings.Select(m =>
            {
                var row = ToRow(m, showFolder: false);
                row.IsSelected = m.Path == _current?.Path;
                return row;
            }),
        ];
        MeetingTree.ItemsSource = Items(root);
    }

    private void OnTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!_fillingList && e.NewValue is MeetingRow row && row.Meeting.Path != _current?.Path) ShowMeeting(row.Meeting);
    }

    // ---- context menus ----

    // A tree, unlike a list, doesn't select what is right-clicked.
    private void OnTreeRightClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemAt(e.OriginalSource) is { } item) item.IsSelected = true;
    }

    private void OnListMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var selected = sender == MeetingTree ? MeetingTree.SelectedItem : MeetingList.SelectedItem;
        var menu = selected switch
        {
            MeetingRow row => MeetingMenu(row.Meeting),
            FolderRow folder => FolderMenu(folder),
            _ => null,
        };
        if (menu is null) return;
        menu.PlacementTarget = (UIElement)sender;
        menu.Placement = e.CursorLeft < 0 ? PlacementMode.Center : PlacementMode.MousePoint;   // < 0: from the keyboard
        menu.IsOpen = true;
    }

    private static MenuItem Item(string header, RoutedEventHandler click, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += click;
        return item;
    }

    private ContextMenu MeetingMenu(Meeting m)
    {
        var active = IsBeingWorkedOn(m);
        var move = new MenuItem { Header = "Move to", IsEnabled = !active };
        foreach (var item in MoveItems(m)) move.Items.Add(item);
        var menu = new ContextMenu();
        menu.Items.Add(move);
        menu.Items.Add(Item("Rename…", OnRename));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Re-generate", OnRegenerate, !IsBusy));
        menu.Items.Add(Item("Trim recording…", OnTrimRecording, !IsBusy));
        menu.Items.Add(Item("Compress audio", OnCompressAudio, !IsBusy));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete", OnDelete, !active));
        return menu;
    }

    private List<Control> MoveItems(Meeting m)
    {
        // "_" would be taken for a keyboard shortcut.
        static string Label(string folder) => folder.Replace("_", "__").Replace("/", " › ");
        List<Control> items = [Item("No folder", (_, _) => MoveMeeting(m, ""), m.Folder.Length > 0)];
        if (_folders.Count > 0) items.Add(new Separator());
        items.AddRange(_folders.Select(f => Item(Label(f), (_, _) => MoveMeeting(m, f), f != m.Folder)));
        items.Add(new Separator());
        items.Add(Item("New folder…", (_, _) => { if (AskNewFolder("") is { } f) MoveMeeting(m, f); }));
        return items;
    }

    private ContextMenu FolderMenu(FolderRow folder)
    {
        var active = _allMeetings.Any(m => IsBeingWorkedOn(m) && MeetingFolders.Contains(folder.Path, m.Folder));
        var menu = new ContextMenu();
        menu.Items.Add(Item("New folder inside…", (_, _) => { if (AskNewFolder(folder.Path) is not null) RefreshMeetings(); }));
        menu.Items.Add(Item("Rename…", (_, _) => RenameFolder(folder.Path), !active));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete empty folder", (_, _) =>
        {
            if (!new MeetingStore(MeetingsDir).DeleteEmptyFolder(folder.Path))
                StatusText.Text = "Couldn't delete the folder - there are files in it.";
            RefreshMeetings();
        }, folder.Items.Count == 0));
        return menu;
    }

    private void OnFolderButton(object sender, RoutedEventArgs e)
    {
        if (SelectedMeeting() is not { } m) return;
        var menu = new ContextMenu { PlacementTarget = FolderButton, Placement = PlacementMode.Bottom };
        foreach (var item in MoveItems(m)) menu.Items.Add(item);
        menu.IsOpen = true;
    }

    // ---- actions ----

    private void OnNewFolder(object sender, RoutedEventArgs e)
    {
        if (!HasNotesFolder || AskNewFolder("") is null) return;
        FolderViewToggle.IsChecked = true;   // that's where it can be seen
        RefreshMeetings();
    }

    private string? AskNewFolder(string parent)
    {
        if (ShowInputDialog("New folder", "Folder name:", "") is not { } name) return null;
        var folder = new MeetingStore(MeetingsDir).CreateFolder(name, parent);
        if (folder is null) StatusText.Text = "That folder name can't be used, or is already taken.";
        return folder;
    }

    private void RenameFolder(string folder)
    {
        if (ShowInputDialog("Rename folder", "New name:", MeetingFolders.Name(folder)) is not { } name
            || name.Trim() == MeetingFolders.Name(folder)) return;
        UnloadPlayer();
        if (new MeetingStore(MeetingsDir).RenameFolder(folder, name) is null)
            StatusText.Text = "Couldn't rename the folder - the name is taken or can't be used.";
        RefreshMeetings();
    }

    private void MoveMeeting(Meeting m, string folder)
    {
        // Its file is being written to; it can be filed once that's done.
        if (IsBeingWorkedOn(m)) { StatusText.Text = "This meeting is still being recorded or processed."; return; }
        if (folder == m.Folder) return;
        var moved = new MeetingStore(m.Root).Move(m, folder);
        StatusText.Text = moved is null ? "Couldn't move the note."
            : folder.Length == 0 ? "Moved out of the folder." : $"Moved to {folder}.";
        RefreshMeetings();
    }

    // ---- drag and drop ----

    private Point _dragStart;
    private MeetingRow? _dragged;

    private static TreeViewItem? ItemAt(object source)
    {
        var at = source as DependencyObject;
        while (at is not null and not TreeViewItem)
            at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);
        return at as TreeViewItem;
    }

    private void OnTreeMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _dragged = ItemAt(e.OriginalSource)?.DataContext as MeetingRow;
    }

    private void OnTreeMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragged is not { } row || e.LeftButton != MouseButtonState.Pressed) return;
        var moved = e.GetPosition(null) - _dragStart;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragged = null;
        DragDrop.DoDragDrop(MeetingTree, new DataObject(typeof(MeetingRow), row), DragDropEffects.Move);
    }

    private void OnTreeDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(MeetingRow)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    // On a folder: into it. On a meeting: next to it. On empty space: out of any folder.
    private void OnTreeDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(typeof(MeetingRow)) is not MeetingRow row) return;
        MoveMeeting(row.Meeting, ItemAt(e.OriginalSource)?.DataContext switch
        {
            FolderRow folder => folder.Path,
            MeetingRow other => other.Meeting.Folder,
            _ => "",
        });
    }
}
