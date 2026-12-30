using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.Controls.Profile;

/// <summary>
///     What a new progress photo was given at save time. Both values are optional: an empty sheet is
///     a valid answer and never loses the photo.
/// </summary>
public sealed record ProgressPhotoDetails(double? WeightKg, string Note);

/// <summary>
///     In-app prompt for a new progress photo's optional weight and note.
/// </summary>
/// <remarks>
///     It replaces two sequential native text prompts. The iOS alert was drawn under the keyboard and
///     its system styling was the only surface on this page that did not belong to the app, and asking
///     twice split one decision across two screens. Dismissing the sheet — Skip, the close button or a
///     backdrop tap — means "no details", which matches the old behaviour, where cancelling a prompt
///     left the value null and the photo was still saved.
/// </remarks>
public partial class ProgressPhotoSheet : AnimatedModalView
{
    private TaskCompletionSource<ProgressPhotoDetails>? _pending;

    /// <summary>Initializes the sheet and wires its header close button to the skip answer.</summary>
    public ProgressPhotoSheet()
    {
        InitializeComponent();
        Header.CloseCommand = new Command(() => Complete(Skipped()));
        ApplyCopy();
    }

    /// <summary>Grows to its content: two fields and a footer, never the whole screen.</summary>
    protected override SheetSizing SheetSizingPolicy => SheetSizing.ContentFit;

    /// <summary>The host page already ends at the keyboard top, so the footer sits above the keys without extra surface
    /// padding; padding the surface again pushed the header off screen and left the footer outside its layout bounds,
    /// where taps on Save and Skip did nothing (G8).</summary>
    protected override bool ReservesKeyboardInset => false;

    /// <summary>Refreshes the translated copy before every opening, including a reopen.</summary>
    protected override void PrepareForOpen()
    {
        ApplyCopy();
        WeightEntry.Text = string.Empty;
        NoteEditor.Text = string.Empty;
    }

    /// <summary>
    ///     Opens the sheet and completes once it closes: with the typed details on Save, and with an
    ///     empty answer on Skip, the close button or a backdrop tap.
    /// </summary>
    public Task<ProgressPhotoDetails> ShowAsync()
    {
        // A second request while the sheet is open waits on the first answer instead of racing it.
        if (_pending is not null)
            return _pending.Task;

        var pending = new TaskCompletionSource<ProgressPhotoDetails>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = pending;
        IsOpen = true;
        return pending.Task;
    }

    /// <summary>
    ///     Answers an outstanding request when the page leaves, so a navigation away cannot leave the
    ///     caller awaiting a sheet that will never close.
    /// </summary>
    public void DismissIfPending() => Complete(Skipped());

    /// <summary>Runs the footer's save answer.</summary>
    private void OnSaveClicked(object? sender, EventArgs e) => CompleteFromInputs();

    /// <summary>Commits the sheet from the keyboard's Next key, so the last field needs no reach for the footer.</summary>
    private void OnWeightCompleted(object? sender, EventArgs e) => CompleteFromInputs();

    /// <summary>Runs the footer's skip answer.</summary>
    private void OnSkipClicked(object? sender, EventArgs e) => Complete(Skipped());

    /// <inheritdoc />
    internal override bool CanRequestClose => true;

    /// <inheritdoc />
    internal override void RequestClose() => Complete(Skipped());

    /// <summary>Treats a backdrop tap as a skip, never as a cancel that discards the photo.</summary>
    private void OnDismissTapped(object? sender, TappedEventArgs e) => Complete(Skipped());

    /// <summary>The answer for a sheet the user dismissed without typing anything.</summary>
    private static ProgressPhotoDetails Skipped() => new(null, string.Empty);

    /// <summary>Reads both fields, tolerating an empty or non-numeric weight.</summary>
    private void CompleteFromInputs()
    {
        var weightText = WeightEntry.Text?.Trim();
        double? weightKg = double.TryParse(weightText, out var parsedWeight) && parsedWeight > 0
            ? parsedWeight
            : null;
        Complete(new ProgressPhotoDetails(weightKg, NoteEditor.Text?.Trim() ?? string.Empty));
    }

    /// <summary>Closes the sheet once and hands the answer to the waiting caller.</summary>
    private void Complete(ProgressPhotoDetails details)
    {
        var pending = _pending;
        if (pending is null)
            return;

        _pending = null;
        IsOpen = false;
        pending.TrySetResult(details);
    }

    /// <summary>Applies the translated copy the native prompts used, so both locales keep working.</summary>
    private void ApplyCopy()
    {
        Header.Title = UiTextCatalog.TranslateRuntimeText("Progress Photo");
        Header.CloseDescription = UiTextCatalog.TranslateRuntimeText("Close");

        WeightLabel.Text = UiTextCatalog.TranslateRuntimeText("Enter your current weight (optional, kg):");
        WeightUnitLabel.Text = UiTextCatalog.Get("Common_Unit_Kg");
        NoteLabel.Text = UiTextCatalog.TranslateRuntimeText("Add an optional note:");
        SkipButton.Text = UiTextCatalog.TranslateRuntimeText("Skip");
        SaveButton.Text = UiTextCatalog.TranslateRuntimeText("Save");

        SemanticProperties.SetDescription(WeightEntry, WeightLabel.Text);
        SemanticProperties.SetDescription(NoteEditor, NoteLabel.Text);
        SemanticProperties.SetDescription(SkipButton, SkipButton.Text);
        SemanticProperties.SetDescription(SaveButton, SaveButton.Text);
    }
}
