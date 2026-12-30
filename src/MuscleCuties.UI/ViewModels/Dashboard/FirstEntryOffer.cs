namespace MuscleCuties.UI.ViewModels.Dashboard;

/// <summary>Remembers that a person has just finished sign-up and may see the "Your first entry" page once. The mark is
/// spent the moment the page is offered, so Back, Go to Today, a tab tap or a restart never brings it back.</summary>
public sealed class FirstEntryOffer(Func<bool> read, Action<bool> write)
{
    /// <summary>The preference that holds the mark between launches.</summary>
    public const string PreferenceKey = "mc_first_entry_pending";

    /// <summary>Allows one showing, after sign-up completes.</summary>
    public void Arm() => write(true);

    /// <summary>Withdraws the showing: at sign-out, or when the person has already checked in.</summary>
    public void Disarm()
    {
        if (read())
            write(false);
    }

    /// <summary>Spends the one showing. False when there is none left.</summary>
    public bool TryTake()
    {
        if (!read())
            return false;
        write(false);
        return true;
    }
}
