namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
///     Stops the platform from lifting the whole page above the keyboard while a sheet is open.
/// </summary>
/// <remarks>
///     A sheet makes its own room above the keys. The platform's lift on top of that pushed its title and
///     close button under the status bar. Overlapping sheets share one hold, and the last one gives it back.
/// </remarks>
internal sealed class KeyboardLiftHold(Action stopLift, Action resumeLift)
{
    private readonly HashSet<object> _sheets = [];

    /// <summary>Takes the hold for a sheet that opens.</summary>
    /// <remarks>A page that is already lifted can only be put back by the platform, so with the keys up the first
    /// sheet leaves the platform in charge.</remarks>
    public void Take(object sheet, bool isKeyboardUp)
    {
        if (isKeyboardUp && _sheets.Count == 0) return;
        if (_sheets.Add(sheet) && _sheets.Count == 1) stopLift();
    }

    /// <summary>Gives the hold back for a sheet that closed or left the screen; a sheet without it changes nothing.</summary>
    public void Release(object sheet)
    {
        if (_sheets.Remove(sheet) && _sheets.Count == 0) resumeLift();
    }
}
