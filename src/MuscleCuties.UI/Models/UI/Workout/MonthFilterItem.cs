using System.ComponentModel;

namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>
///     Model for month selection chips in WorkoutHistoryPage.
/// </summary>
public sealed record MonthFilterItem(
    int Year,
    int Month,
    string DisplayName,
    bool IsAllMonths = false) : INotifyPropertyChanged
{
    private bool _isSelected;

    /// <summary>Highlights the month chip currently filtering the history list.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    /// <summary>Raises the chip's selection change so the shared choice style repaints.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;
}
