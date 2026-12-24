using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Scrova.Controls;

/// <summary>A <see cref="SettingsCard"/> that keeps its control beside the text in this narrow window.</summary>
/// <remarks>
/// The toolkit moves the control onto its own line under 476 px, which this window does not
/// reach at its default width, although a toggle or a button still fits. The width comes from
/// a resource that the toolkit's template resolves in its own dictionary, so app resources
/// cannot replace it.
/// </remarks>
public sealed partial class CompactSettingsCard : SettingsCard
{
    private const double WrapWidth = 280;

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        if (VisualTreeHelper.GetChildrenCount(this) == 0
            || VisualTreeHelper.GetChild(this, 0) is not FrameworkElement root)
        {
            return;
        }

        foreach (var state in VisualStateManager.GetVisualStateGroups(root).SelectMany(group => group.States))
        {
            foreach (var trigger in state.StateTriggers.OfType<ControlSizeTrigger>())
            {
                // Collapses the range that wraps but keeps the icon, and lowers the one that also
                // drops the icon to widths where the control would no longer fit.
                trigger.MaxWidth = Math.Min(trigger.MaxWidth, WrapWidth);
                trigger.MinWidth = Math.Min(trigger.MinWidth, WrapWidth);
            }
        }
    }
}
