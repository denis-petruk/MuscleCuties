using Microsoft.Maui.Handlers;
using MuscleCuties.UI.Services.Formatting;
#if IOS || MACCATALYST
using System.Runtime.CompilerServices;
using CoreFoundation;
using UIKit;
#endif

namespace MuscleCuties.UI.Composition;

/// <summary>Selects the whole value of every number field when it is tapped or shows another value, so typing replaces
/// it. One mapping on the shared entry handler covers weights, reps, grams and portions alike.</summary>
internal static class NumberFieldSelection
{
    internal static void Register()
    {
#if ANDROID
        EntryHandler.Mapper.AppendToMapping(nameof(ITextInput.Keyboard), (handler, entry) =>
            handler.PlatformView.SetSelectAllOnFocus(IsNumberField(entry)));
#elif IOS || MACCATALYST
        EntryHandler.Mapper.AppendToMapping(nameof(ITextInput.Keyboard), (handler, entry) =>
        {
            if (!IsNumberField(entry) || Fields.TryGetValue(handler.PlatformView, out _)) return;
            Fields.Add(handler.PlatformView, new State());
            handler.PlatformView.EditingDidBegin += (sender, _) => SelectSoon(sender as UITextField);
            handler.PlatformView.EditingChanged += OnTyped;
            // A field that already has the caret starts no new edit, so its own tap is watched as well.
            handler.PlatformView.AddGestureRecognizer(new UITapGestureRecognizer(tap => SelectSoon(tap.View as UITextField))
            {
                CancelsTouchesInView = false,
                ShouldRecognizeSimultaneously = static (_, _) => true
            });
        });
        // The next set takes over the same field while it may still be focused.
        EntryHandler.Mapper.ModifyMapping(nameof(IText.Text), (handler, entry, original) =>
        {
            var before = handler.PlatformView.Text;
            original?.Invoke(handler, entry);
            if (handler.PlatformView.IsEditing && handler.PlatformView.Text != before) SelectSoon(handler.PlatformView);
        });
#endif
    }

    private static bool IsNumberField(IEntry entry) =>
        NumberField.IsReplacedByTyping(entry.Keyboard == Keyboard.Numeric, entry.AutomationId);

#if IOS || MACCATALYST
    private sealed class State
    {
        public bool SelectionWaits { get; set; }
    }

    private static readonly ConditionalWeakTable<UITextField, State> Fields = new();

    /// <summary>Selects after the system has placed the caret for the same tap.</summary>
    private static void SelectSoon(UITextField? field)
    {
        if (field is null || !Fields.TryGetValue(field, out var state)) return;
        state.SelectionWaits = true;
        DispatchQueue.MainQueue.DispatchAsync(() =>
        {
            if (!state.SelectionWaits || !field.IsEditing) return;
            state.SelectionWaits = false;
            field.SelectedTextRange = field.GetTextRange(field.BeginningOfDocument, field.EndOfDocument);
        });
    }

    /// <summary>A value rewritten while she types keeps her caret, or the next digit would replace the first.</summary>
    private static void OnTyped(object? sender, EventArgs e)
    {
        if (sender is UITextField field && Fields.TryGetValue(field, out var state)) state.SelectionWaits = false;
    }
#endif
}
