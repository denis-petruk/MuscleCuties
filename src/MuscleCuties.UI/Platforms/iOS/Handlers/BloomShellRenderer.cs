using CoreGraphics;
using Microsoft.Maui.Controls.Handlers.Compatibility;
using Microsoft.Maui.Controls.Platform.Compatibility;
using Microsoft.Maui.Platform;
using MuscleCuties.UI.Resources.Styles;
using UIKit;

namespace MuscleCuties.UI.Platforms.iOS.Handlers;

/// <summary>The native shell tab bar with the selected tab in the accent colour on a quiet petal pill.</summary>
internal sealed class BloomShellRenderer : ShellRenderer
{
    protected override IShellTabBarAppearanceTracker CreateTabBarAppearanceTracker() => new PillAppearanceTracker();

    private sealed class PillAppearanceTracker : ShellTabBarAppearanceTracker
    {
        // Fits the narrowest supported item (375 pt over five tabs) and covers icon and title in the 49 pt bar. A
        // larger radius lets the ends of the longest Russian title fall outside the corners.
        private static readonly CGSize PillSize = new(72, 46);
        private const int PillRadius = 12;
        private static readonly UIOffset TitleLift = new(0, -2);

        public override void SetAppearance(UITabBarController controller, ShellAppearance appearance)
        {
            base.SetAppearance(controller, appearance);

            var tokens = AppThemeResources.CurrentTokens;
            var accent = tokens.Accent.ToPlatform();
            var bar = controller.TabBar;
            var pillAppearance = new UITabBarAppearance(bar.StandardAppearance);
            foreach (var item in new[]
                     {
                         pillAppearance.StackedLayoutAppearance, pillAppearance.InlineLayoutAppearance,
                         pillAppearance.CompactInlineLayoutAppearance
                     })
            {
                // Lifts every title off the pill's bottom edge; both states move, so selecting never shifts it.
                item.Normal.TitlePositionAdjustment = TitleLift;
                item.Selected.TitlePositionAdjustment = TitleLift;
                item.Selected.IconColor = accent;
                item.Selected.TitleTextAttributes = new UIStringAttributes { ForegroundColor = accent };
            }

            bar.StandardAppearance = pillAppearance;
            bar.ScrollEdgeAppearance = pillAppearance;
            // Set on the bar itself: an indicator image given to the appearance is never drawn. The pill is petal, not
            // accent: the page's own action is the one filled block on the screen.
            bar.SelectionIndicatorImage = Pill(tokens.Petal.ToPlatform());
        }

        private static UIImage Pill(UIColor color) => new UIGraphicsImageRenderer(PillSize).CreateImage(_ =>
        {
            color.SetFill();
            UIBezierPath.FromRoundedRect(new CGRect(CGPoint.Empty, PillSize), PillRadius).Fill();
        });
    }
}
