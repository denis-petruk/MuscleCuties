using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Notifications;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>One reminder switch. It is on only when reminders can actually arrive.</summary>
public sealed class ReminderItemViewModel(ReminderKind kind, Func<ReminderItemViewModel, bool, Task> set)
    : ObservableObject
{
    private bool _wanted;
    private bool _allowed;
    private bool _canChange;

    public ReminderKind Kind { get; } = kind;
    public string Title => UiTextCatalog.Get($"Profile_Reminders_{Kind}");
    public string Hint => UiTextCatalog.Get($"Profile_Reminders_{Kind}Hint");
    public string AutomationId => $"ProfilePrivacyReminder{Kind}Switch";

    public bool IsOn
    {
        get => _wanted && _allowed;
        set
        {
            if (value != IsOn)
                _ = set(this, value);
        }
    }

    /// <summary>False until the choice is read and while a change runs.</summary>
    public bool CanChange
    {
        get => _canChange;
        set => SetProperty(ref _canChange, value);
    }

    public bool IsBlocked => _wanted && !_allowed;

    public void Show((bool Wanted, bool Allowed) state)
    {
        (_wanted, _allowed) = state;
        OnPropertyChanged(nameof(IsOn));
    }
}

/// <summary>The reminder switches on the privacy page. Each choice applies at once.</summary>
public sealed class RemindersViewModel : ObservableObject
{
    private readonly ReminderSettings _settings;
    private readonly Func<Task> _apply;

    public RemindersViewModel(ReminderSettings settings, Func<Task> apply)
    {
        _settings = settings;
        _apply = apply;
        Items = [.. Enum.GetValues<ReminderKind>().Select(kind => new ReminderItemViewModel(kind, SetAsync))];
    }

    public IReadOnlyList<ReminderItemViewModel> Items { get; }

    /// <summary>True when something is wanted but notifications are not allowed.</summary>
    public bool IsBlocked => Items.Any(item => item.IsBlocked);

    /// <summary>Reads the choices, and schedules when permission arrived since the last look.</summary>
    public async Task RefreshAsync()
    {
        var wasBlocked = IsBlocked;
        await ReadAsync();
        foreach (var item in Items)
            item.CanChange = true;
        if (wasBlocked && !IsBlocked)
            await _apply();
    }

    public async Task SetAsync(ReminderItemViewModel item, bool enabled)
    {
        if (!item.CanChange)
            return;

        item.CanChange = false;
        // Leave the switch's own change callback first, so a refused change can move the thumb back.
        await Task.Yield();
        try
        {
            await _settings.SetAsync(item.Kind, enabled);
            await ReadAsync();
            await _apply();
        }
        finally
        {
            item.CanChange = true;
        }
    }

    private async Task ReadAsync()
    {
        foreach (var item in Items)
            item.Show(await _settings.ReadAsync(item.Kind));
        OnPropertyChanged(nameof(IsBlocked));
    }
}
