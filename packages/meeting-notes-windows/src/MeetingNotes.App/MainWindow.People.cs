using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MeetingNotes.Core;

namespace MeetingNotes.App;

// Finding meetings by participant: the filter above the list, and the names under a meeting.
public partial class MainWindow
{
    private string? _person;   // list only meetings with this participant

    private void FilterByPerson(string? person)
    {
        _person = person;
        FillList();
    }

    /// <summary>Show the filter in use, dropping it when nobody is listed under that name any more.</summary>
    private void UpdatePersonFilter()
    {
        if (_person is { } p && !_allMeetings.Any(m => MeetingPeople.TookPart(p, m))) _person = null;
        PersonFilterText.Text = _person is null ? "" : "With " + _person;
        PersonFilterBar.Visibility = _person is null ? Visibility.Collapsed : Visibility.Visible;
        PeopleFilterButton.IsEnabled = _allMeetings.Any(m => m.People.Count > 0);
    }

    private void OnPeopleFilter(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = PeopleFilterButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(Item("Everyone", (_, _) => FilterByPerson(null), _person is not null));
        menu.Items.Add(new Separator());
        foreach (var (name, count) in MeetingPeople.All(_allMeetings))
        {
            // "_" would be taken for a keyboard shortcut.
            var item = Item($"{name.Replace("_", "__")} ({count})", (_, _) => FilterByPerson(name));
            item.IsChecked = name.Equals(_person, StringComparison.OrdinalIgnoreCase);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnChoosePeople(object sender, RoutedEventArgs e) =>
        ChoosePeople(ChoosePeopleButton, PeopleBox, () => OnSavePeople(sender, e));

    private void OnChooseRecordPeople(object sender, RoutedEventArgs e) =>
        ChoosePeople(ChooseRecordPeopleButton, RecordPeopleBox, SaveRecordingPeople);

    /// <summary>
    /// List everyone from the other meetings, to tick instead of typing the names again.
    /// The list stays open, so several can be ticked in one go.
    /// </summary>
    private void ChoosePeople(UIElement button, System.Windows.Controls.TextBox box, Action? picked = null)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom, MaxHeight = 400 };
        var choices = MeetingPeople.Choices(_allMeetings);
        var listed = NoteFormat.ParsePeopleInput(box.Text);
        foreach (var name in choices)
        {
            // "_" would be taken for a keyboard shortcut.
            var item = Item(name.Replace("_", "__"), (_, _) =>
            {
                box.Text = MeetingPeople.Toggled(name, box.Text, choices);
                picked?.Invoke();
            });
            item.IsCheckable = item.StaysOpenOnClick = true;
            item.IsChecked = listed.Contains(name, StringComparer.OrdinalIgnoreCase);
            menu.Items.Add(item);
        }
        if (choices.Count == 0) menu.Items.Add(Item("People you add to meetings will be listed here", (_, _) => { }, false));
        menu.IsOpen = true;
    }

    /// <summary>Offer the participants whose name is being typed in the search box.</summary>
    private void ShowPersonSuggestions(string query)
    {
        PersonSuggestions.Children.Clear();
        foreach (var (name, count) in MeetingSearch.Suggestions(query, _allMeetings))
        {
            if (name.Equals(_person, StringComparison.OrdinalIgnoreCase)) continue;
            var button = new Wpf.Ui.Controls.Button
            {
                Content = new TextBlock { Text = $"{name} ({count})", TextTrimming = TextTrimming.CharacterEllipsis },
                Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Person24),
                FontSize = 12, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
                ToolTip = "Show meetings with " + name,
            };
            AutomationProperties.SetName(button, "Only meetings with " + name);
            button.Click += (_, _) =>
            {
                _person = name;
                SearchBox.Text = "";   // refills the list
            };
            PersonSuggestions.Children.Add(button);
        }
    }

    private void OnClearPersonFilter(object sender, RoutedEventArgs e) => FilterByPerson(null);

    private void ShowPeopleChips(List<string> people)
    {
        PeopleChips.Children.Clear();
        foreach (var name in people)
        {
            var chip = new Wpf.Ui.Controls.Button
            {
                Content = new TextBlock { Text = name }, FontSize = 12, Padding = new Thickness(10, 2, 10, 2),
                Margin = new Thickness(0, 0, 6, 4), CornerRadius = new CornerRadius(10),
                ToolTip = "Show meetings with " + name,
            };
            AutomationProperties.SetName(chip, "Meetings with " + name);
            chip.Click += (_, _) => FilterByPerson(name);
            PeopleChips.Children.Add(chip);
        }
        PeopleChips.Visibility = people.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
