using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>A titled group of activity options in the generation chooser.</summary>
public sealed partial class WorkoutActivityGroupSection : ObservableObject
{
    /// <summary>Builds the section and keeps its chosen count in sync with its items.</summary>
    public WorkoutActivityGroupSection(
        string groupTitle,
        string groupDescription,
        IReadOnlyList<WorkoutActivityOptionItem> items,
        bool isExpanded = false)
    {
        GroupTitle = groupTitle;
        GroupDescription = groupDescription;
        Items = items;
        IsExpanded = isExpanded;
        foreach (var item in items)
        {
            item.PropertyChanged += OnItemPropertyChanged;
        }
        SelectedCount = items.Count(item => item.IsSelected);
    }

    /// <summary>Heading of the group.</summary>
    public string GroupTitle { get; }
    /// <summary>Explanation shown once under the group heading.</summary>
    public string GroupDescription { get; }
    /// <summary>The options in this group.</summary>
    public IReadOnlyList<WorkoutActivityOptionItem> Items { get; }

    /// <summary>How many activities in this group are chosen; the collapsed header shows it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private int _selectedCount;

    /// <summary>True when at least one activity in the group is chosen.</summary>
    public bool HasSelection => SelectedCount > 0;

    /// <summary>True while the dropdown shows its rows.</summary>
    [ObservableProperty]
    private bool _isExpanded;

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkoutActivityOptionItem.IsSelected))
        {
            SelectedCount = Items.Count(item => item.IsSelected);
        }
    }
}
