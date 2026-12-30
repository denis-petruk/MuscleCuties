using System.Security.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.Core.Services.Health;
using MuscleCuties.Core.Services.Notifications;
using MuscleCuties.Core.Services.Profile;
using MuscleCuties.UI.Infrastructure.Network;
using MuscleCuties.UI.Services;
using MuscleCuties.UI.Services.Auth;
using MuscleCuties.UI.Services.Navigation;
using MuscleCuties.UI.Services.Notifications;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UI.Services.Security;
using MuscleCuties.UseCases.Features.Cycle.Overview;
#if IOS || MACCATALYST
using UIKit;
#endif

namespace MuscleCuties.UI.Composition;

/// <summary>Platform-specific wiring: handler tweaks that give the app's inputs and buttons their native</summary>
/// appearance, the platform services, and logging.</summary>
public static class PlatformCompositionExtensions
{
    // Matches AuthInputValidator's minimum length and character-class requirements.
    private const string NewPasswordRules =
        "required: upper; required: lower; required: digit; required: [-().&@?'#,/+_*]; minlength: 8;";

    /// <summary>Adjusts the native input and button handlers: Android inputs lose their default chrome and gain</summary>
    /// autofill hints, iOS entries lose the border and pick the right text-content type, and buttons get their</summary>
    /// corner radius with layout protection.</summary>
    public static MauiAppBuilder ConfigurePlatformInputHandlers(this MauiAppBuilder builder)
    {
        return builder.ConfigureMauiHandlers(_ =>
        {
            NumberFieldSelection.Register();
#if ANDROID
            EntryHandler.Mapper.AppendToMapping("MuscleCutiesInputChrome", (handler, _) =>
            {
                ClearAndroidInputChrome(handler.PlatformView);
                ConfigureAndroidAutofill(handler.PlatformView, handler.VirtualView.AutomationId);
            });
            PickerHandler.Mapper.AppendToMapping("MuscleCutiesInputChrome", (handler, _) =>
                ClearAndroidInputChrome(handler.PlatformView));
            DatePickerHandler.Mapper.AppendToMapping("MuscleCutiesInputChrome", (handler, _) =>
                ClearAndroidInputChrome(handler.PlatformView));
            TimePickerHandler.Mapper.AppendToMapping("MuscleCutiesInputChrome", (handler, _) =>
                ClearAndroidInputChrome(handler.PlatformView));
#elif IOS || MACCATALYST
            // RM00/CR01: Layout crash protection for native Button.LayoutButton
            // Safeguards against NullReferenceException in Button.LayoutButton -> CrossPlatformArrange
            // when buttons are unmapped or pages are popped while layout arrange is running.
            ButtonHandler.Mapper.AppendToMapping("MuscleCutiesButtonCornerRadiusAndLayoutProtection", (handler, _) =>
            {
                if (handler.PlatformView?.Layer is null || handler.VirtualView is null)
                    return;

                handler.PlatformView.Layer.CornerRadius = (nfloat)handler.VirtualView.CornerRadius;
                handler.PlatformView.Layer.MasksToBounds = handler.VirtualView.CornerRadius > 0;
            });
            EntryHandler.Mapper.AppendToMapping("MuscleCutiesInputChrome", (handler, _) =>
            {
                handler.PlatformView.BorderStyle = UITextBorderStyle.None;
                handler.PlatformView.BackgroundColor = UIColor.Clear;

                var textContentType = GetAuthFieldKind(handler.VirtualView.AutomationId) switch
                {
                    AuthFieldKind.LoginIdentifier or AuthFieldKind.AccountUsername => UITextContentType.Username,
                    AuthFieldKind.EmailAddress => UITextContentType.EmailAddress,
                    AuthFieldKind.CurrentPassword => UITextContentType.Password,
                    AuthFieldKind.NewPassword => UITextContentType.NewPassword,
                    AuthFieldKind.OneTimeCode => UITextContentType.OneTimeCode,
                    _ => null
                };

                if (textContentType is not null)
                    handler.PlatformView.TextContentType = textContentType;

                if (handler.VirtualView.AutomationId is "RegisterPassword")
                    handler.PlatformView.PasswordRules = UITextInputPasswordRules.Create(NewPasswordRules);

                // The caret and selection follow the brand accent; the hidden code field shows neither.
                handler.PlatformView.TintColor = IsHiddenCodeField(handler.VirtualView) ? UIColor.Clear : InputAccent;
            });
            EditorHandler.Mapper.AppendToMapping("MuscleCutiesInputTint", (handler, _) =>
                handler.PlatformView.TintColor = InputAccent);
            // System dialogs use the brand accent instead of the default blue.
            UIView.AppearanceWhenContainedIn(typeof(UIAlertController)).TintColor = InputAccent;
            // A credential is typed exactly, so these run after every mapping that sets the native text traits.
            foreach (var traits in new[]
                     {
                         nameof(ITextInput.Keyboard), nameof(ITextInput.IsSpellCheckEnabled),
                         nameof(ITextInput.IsTextPredictionEnabled)
                     })
                EntryHandler.Mapper.AppendToMapping(traits, (handler, entry) =>
                {
                    if (GetAuthFieldKind(entry.AutomationId) is AuthFieldKind.None)
                        return;
                    handler.PlatformView.AutocapitalizationType = UITextAutocapitalizationType.None;
                    handler.PlatformView.AutocorrectionType = UITextAutocorrectionType.No;
                    handler.PlatformView.SpellCheckingType = UITextSpellCheckingType.No;
                });
            EntryHandler.Mapper.AppendToMapping(nameof(ITextStyle.TextColor), (handler, entry) =>
            {
                if (IsHiddenCodeField(entry))
                    handler.PlatformView.TextColor = UIColor.Clear;
            });
#if IOS
            // M3/M4: UIKit draws a secure field's masking glyphs with the field's own font, and the app
            // font has no glyph for them, so a masked password looked empty. Masked entries use the
            // system font, and the typed text is kept when the reveal toggle flips IsPassword.
            EntryHandler.Mapper.ModifyMapping(nameof(IEntry.IsPassword), (handler, entry, original) =>
            {
                var field = handler.PlatformView;
                var typed = field.Text;
                original?.Invoke(handler, entry);
                if (entry.IsPassword)
                {
                    ApplyPasswordMaskFont(field);
                    if (string.IsNullOrEmpty(field.Text) && !string.IsNullOrEmpty(typed))
                        field.Text = typed;
                }
                else
                {
                    handler.UpdateValue(nameof(ITextStyle.Font));
                    if (string.IsNullOrEmpty(field.Text) && !string.IsNullOrEmpty(typed))
                        field.Text = typed;
                }
                ApplyPlaceholderFont(handler, entry);
            });
            EntryHandler.Mapper.ModifyMapping(nameof(ITextStyle.Font), (handler, entry, original) =>
            {
                original?.Invoke(handler, entry);
                if (entry.IsPassword)
                    ApplyPasswordMaskFont(handler.PlatformView);
                ApplyPlaceholderFont(handler, entry);
            });
            foreach (var placeholder in new[] { nameof(IPlaceholder.Placeholder), nameof(IPlaceholder.PlaceholderColor) })
                EntryHandler.Mapper.AppendToMapping(placeholder, ApplyPlaceholderFont);
            // L1: MAUI attaches a "Done" toolbar to every entry, and iOS draws it as a bottom bar whenever
            // an entry is focused, even if no software keyboard is on screen (hardware keyboard attached,
            // focus set in code). Wrap the toolbar in a host whose height follows the software keyboard:
            // no bar without a keyboard, the usual Done bar above a keyboard that covers the screen.
            EntryHandler.Mapper.AppendToMapping("MuscleCutiesKeyboardAccessory", (handler, _) =>
                TrackDoneAccessory(handler.PlatformView));
            ObserveSoftwareKeyboardVisibility();
#endif
            PickerHandler.Mapper.AppendToMapping("MuscleCutiesInputChrome", (handler, _) =>
            {
                handler.PlatformView.BorderStyle = UITextBorderStyle.None;
                handler.PlatformView.BackgroundColor = UIColor.Clear;
            });
            DatePickerHandler.Mapper.AppendToMapping("MuscleCutiesInputChrome", (handler, _) =>
            {
                handler.PlatformView.BorderStyle = UITextBorderStyle.None;
                handler.PlatformView.BackgroundColor = UIColor.Clear;
            });
            TimePickerHandler.Mapper.AppendToMapping("MuscleCutiesInputChrome", (handler, _) =>
            {
                handler.PlatformView.BorderStyle = UITextBorderStyle.None;
                handler.PlatformView.BackgroundColor = UIColor.Clear;
            });
#endif
        });
    }

    /// <summary>Registers the platform services: notifications, Apple sign-in and HealthKit where available, and a</summary>
    /// disabled health sync elsewhere.</summary>
    public static IServiceCollection RegisterPlatformServices(this IServiceCollection services)
    {
        services.AddSingleton<INavigationContextService, NavigationContextService>();
        services.AddSingleton<ITokenStorage, SecureStorageService>();
        services.AddSingleton(AccountSessionGate.Shared);
        services.AddSingleton<ILocalNotificationService, LocalNotificationService>();

#if IOS || MACCATALYST
        services.AddSingleton<AppleSignInService>();
        services.AddSingleton<IAppleSignInService>(sp => sp.GetRequiredService<AppleSignInService>());
        services.AddSingleton<IPlatformSignInService>(sp => sp.GetRequiredService<AppleSignInService>());
#endif

#if IOS
        services.AddSingleton<IFoodSearchDictation, Platforms.iOS.LocalFoodSearchDictation>();
        services.AddSingleton<Platforms.iOS.AppleHealthDataProvider>();
#if DEBUG
        if (MuscleCuties.UI.Services.Health.SyntheticHealthDataProvider.IsRequested)
        {
            // Simulator QA only: synthetic fixture instead of HealthKit (see SyntheticHealthDataProvider).
            services.AddSingleton<MuscleCuties.UI.Services.Health.SyntheticHealthDataProvider>();
            services.AddSingleton<IHealthDataProvider>(sp => sp.GetRequiredService<MuscleCuties.UI.Services.Health.SyntheticHealthDataProvider>());
            services.AddSingleton<IHealthAuthorizationProvider>(sp => sp.GetRequiredService<MuscleCuties.UI.Services.Health.SyntheticHealthDataProvider>());
        }
        else
#endif
        {
            services.AddSingleton<IHealthDataProvider>(sp => sp.GetRequiredService<Platforms.iOS.AppleHealthDataProvider>());
            services.AddSingleton<IHealthAuthorizationProvider>(sp => sp.GetRequiredService<Platforms.iOS.AppleHealthDataProvider>());
        }
        services.AddSingleton<IHealthSyncService, HealthSyncService>();
#else
        services.AddSingleton<IHealthSyncService, DisabledHealthSyncService>();
#endif
        services.AddScoped<ICyclePhaseNotificationService>(sp =>
            new CyclePhaseNotificationService(
                sp.GetRequiredService<ICycleOverviewUseCase>(),
                sp.GetRequiredService<ICyclePhaseProjectionUseCase>(),
                sp.GetRequiredService<ILocalNotificationService>()));
        services.AddScoped<IFeedbackEmailService, FeedbackEmailService>();

        return services;
    }

    /// <summary>Adds debug logging in debug builds only, so release builds write nothing.</summary>
    public static MauiAppBuilder ConfigureAppLogging(this MauiAppBuilder builder)
    {
#if DEBUG
        builder.Logging.AddDebug();
#endif
        return builder;
    }



#if IOS || MACCATALYST
    /// <summary>The brand accent of the appearance the field is shown in, so Day and Dusk each get their own.</summary>
    private static readonly UIColor InputAccent = UIColor.FromDynamicProvider(traits =>
        Resources.Styles.AppThemeResources.GetAdaptiveTokens(
            traits.UserInterfaceStyle == UIUserInterfaceStyle.Dark
                ? Resources.Styles.AdaptiveAppearance.Dusk
                : Resources.Styles.AdaptiveAppearance.Day).Accent.ToPlatform());

    /// <summary>The verification page draws the digits itself; its native field must stay invisible.</summary>
    private static bool IsHiddenCodeField(IView view) => view.AutomationId is "OtpEntry";
#endif

    /// <summary>What an auth input holds, so the platform can hint the keyboard and autofill correctly.</summary>
    private enum AuthFieldKind
    {
        None,
        LoginIdentifier,
        EmailAddress,
        AccountUsername,
        CurrentPassword,
        NewPassword,
        OneTimeCode
    }

    /// <summary>Maps an input's automation id to its field kind; an unknown id means no hint.</summary>
    private static AuthFieldKind GetAuthFieldKind(string? automationId)
    {
        return automationId switch
        {
            "LoginEmail" or "RecoveryIdentifierEntry" => AuthFieldKind.LoginIdentifier,
            "RegisterEmail" => AuthFieldKind.EmailAddress,
            "RegisterUsername" => AuthFieldKind.AccountUsername,
            "OtpEntry" or "RecoveryOtpEntry" => AuthFieldKind.OneTimeCode,
            "LoginPassword" or "ProfileCurrentPassword" or "ProfileSetupPassword" => AuthFieldKind.CurrentPassword,
            "RegisterPassword" or "RegisterConfirmPassword" or "ProfileNewPassword" or "ProfileConfirmPassword" or
                "NewPasswordEntry" or "ConfirmPasswordEntry" =>
                AuthFieldKind.NewPassword,
            _ => AuthFieldKind.None
        };
    }

#if IOS
    private const double DoneAccessoryHeight = 44;

    // A software keyboard is several hundred points tall; the accessory bar alone is about 44 pt.
    private const double SoftwareKeyboardMinimumHeight = 150;

    // A software keyboard must stay on screen this long before the Done bar is shown above it, so the
    // short keyboard flashes of automation typing never leave the bar behind (L1).
    private const int DoneAccessoryKeyboardSettleMilliseconds = 200;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UITextField, DoneAccessoryHostView> DoneAccessoryHosts = new();
    private static bool _softwareKeyboardVisible;
    private static bool _appliedKeyboardVisible;
    private static int _keyboardFrameVersion;
    private static nfloat _keyboardHostHeight;
    private static WeakReference<UITextField>? _lastEditingField;
    private static Foundation.NSObject? _keyboardWillShowObserver;
    private static Foundation.NSObject? _keyboardDidShowObserver;
    private static Foundation.NSObject? _keyboardWillHideObserver;
    private static Foundation.NSObject? _keyboardDidHideObserver;

    /// <summary>Keeps the system font on a masked field so its masking glyphs render (M3).</summary>
    private static void ApplyPasswordMaskFont(UITextField field)
    {
        var size = field.Font?.PointSize ?? UIFont.LabelFontSize;
        field.Font = UIFont.SystemFontOfSize(size, UIFontWeight.Regular);
    }

    /// <summary>Keeps the placeholder in the app font even when the masked field itself uses the system font (M3).</summary>
    private static void ApplyPlaceholderFont(IEntryHandler handler, IEntry entry)
    {
        if (!entry.IsPassword || string.IsNullOrEmpty(entry.Placeholder) ||
            handler.MauiContext?.Services.GetService<IFontManager>() is not { } fonts)
            return;

        handler.PlatformView.AttributedPlaceholder = new Foundation.NSAttributedString(entry.Placeholder,
            font: fonts.GetFont(entry.Font, UIFont.LabelFontSize),
            foregroundColor: entry.PlaceholderColor?.ToPlatform());
    }

    /// <summary>Hosts MAUI's Done toolbar at the height of the keyboard accessory strip. The toolbar is
    /// shown only while a software keyboard is on screen, so no Done bar floats alone at the bottom of
    /// the screen when no keyboard is shown (L1).</summary>
    private sealed class DoneAccessoryHostView : UIView
    {
        private readonly UIView _accessory;

        public DoneAccessoryHostView(UIView accessory)
        {
            _accessory = accessory;
            _accessory.Alpha = 0;
            AddSubview(accessory);
        }

        public void SetAccessoryVisible(bool visible)
        {
            _accessory.Alpha = visible ? 1 : 0;
            _accessory.UserInteractionEnabled = visible;
        }

        public override CoreGraphics.CGSize IntrinsicContentSize =>
            new(UIView.NoIntrinsicMetric, (nfloat)DoneAccessoryHeight);

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            _accessory.Frame = Bounds;
        }
    }

    /// <summary>Shares the keyboard visibility of every entry's Done bar.</summary>
    private static void ObserveSoftwareKeyboardVisibility()
    {
        if (_keyboardDidHideObserver is not null)
            return;

        var center = Foundation.NSNotificationCenter.DefaultCenter;
        _keyboardWillShowObserver = center.AddObserver(UIKeyboard.WillShowNotification, n => OnKeyboardFrameChanged(UIKeyboard.FrameEndFromNotification(n)));
        _keyboardDidShowObserver = center.AddObserver(UIKeyboard.DidShowNotification, n => OnKeyboardFrameChanged(UIKeyboard.FrameEndFromNotification(n)));
        _keyboardWillHideObserver = center.AddObserver(UIKeyboard.WillHideNotification, _ => OnKeyboardFrameChanged(null));
        _keyboardDidHideObserver = center.AddObserver(UIKeyboard.DidHideNotification, _ => OnKeyboardFrameChanged(null));
    }

    /// <summary>With a hardware keyboard attached iOS still posts show notifications, but with a keyboard
    /// frame that stays off screen or is only the accessory bar. Only a frame that fills the bottom of
    /// the window like a real software keyboard counts as visible (L1).</summary>
    private static bool IsSoftwareKeyboardOnScreen(CoreGraphics.CGRect frame)
    {
        var hostHeight = _keyboardHostHeight;
        return hostHeight > 0
            && frame.Height >= SoftwareKeyboardMinimumHeight
            && frame.Y + frame.Height <= hostHeight + 2;
    }

    private static void OnKeyboardFrameChanged(CoreGraphics.CGRect? frame)
    {
        _softwareKeyboardVisible = frame is { } value && IsSoftwareKeyboardOnScreen(value);
        var version = ++_keyboardFrameVersion;
        if (_softwareKeyboardVisible == _appliedKeyboardVisible)
            return;

        _ = ApplyKeyboardVisibilityWhenSettledAsync(version);
    }

    private static async Task ApplyKeyboardVisibilityWhenSettledAsync(int version)
    {
        await Task.Delay(DoneAccessoryKeyboardSettleMilliseconds).ConfigureAwait(false);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (version != _keyboardFrameVersion || _softwareKeyboardVisible == _appliedKeyboardVisible)
                return;

            _appliedKeyboardVisible = _softwareKeyboardVisible;
            ResizeDoneAccessory(_appliedKeyboardVisible);
        });
    }

    /// <summary>Grows the focused entry's Done bar above a software keyboard or collapses it when no
    /// keyboard is on screen (L1).</summary>
    private static void ResizeDoneAccessory(bool keyboardVisible)
    {
        if (_lastEditingField is null || !_lastEditingField.TryGetTarget(out var field))
            return;
        if (!DoneAccessoryHosts.TryGetValue(field, out var host))
            return;

        host.SetAccessoryVisible(keyboardVisible);
    }

    /// <summary>Wraps MAUI's Done toolbar for every entry so it is shown only above a software keyboard (L1).</summary>
    private static void TrackDoneAccessory(UITextField field)
    {
        if (field.InputAccessoryView is { } accessory && accessory is not DoneAccessoryHostView)
        {
            var host = new DoneAccessoryHostView(accessory)
            {
                Frame = new CoreGraphics.CGRect(0, 0, UIScreen.MainScreen.Bounds.Width, (nfloat)DoneAccessoryHeight)
            };
            DoneAccessoryHosts.Add(field, host);
            field.InputAccessoryView = host;
        }

        field.EditingDidBegin += OnEntryEditingDidBegin;
    }

    private static void OnEntryEditingDidBegin(object? sender, EventArgs e)
    {
        if (sender is not UITextField field)
            return;

        _keyboardHostHeight = field.Window?.Bounds.Height ?? 0;
        _lastEditingField = new WeakReference<UITextField>(field);
        if (!DoneAccessoryHosts.TryGetValue(field, out var host))
            return;

        host.SetAccessoryVisible(_appliedKeyboardVisible);
    }
#endif

#if ANDROID
    /// <summary>Removes the Android input's underline and padding so the app's own container draws the field.</summary>
    private static void ClearAndroidInputChrome(Android.Views.View view)
    {
        view.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent);
        view.SetBackgroundColor(Android.Graphics.Color.Transparent);
        view.SetPadding(0, 0, 0, 0);
    }

    /// <summary>Gives the field the autofill hint that matches what it holds, so password managers fill the right</summary>
    /// box.</summary>
    private static void ConfigureAndroidAutofill(Android.Widget.EditText editText, string? automationId)
    {
        var hint = GetAuthFieldKind(automationId) switch
        {
            AuthFieldKind.LoginIdentifier or AuthFieldKind.EmailAddress => Android.Views.View.AutofillHintEmailAddress,
            AuthFieldKind.CurrentPassword => Android.Views.View.AutofillHintPassword,
            AuthFieldKind.NewPassword => "newPassword",
            _ => null
        };

        if (hint is null) return;

        editText.ImportantForAutofill = Android.Views.ImportantForAutofill.Yes;
        editText.SetAutofillHints(hint);
    }
#endif
}
