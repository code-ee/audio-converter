using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace AudioConverter.App;

/// <summary>
/// The file drop target. A plain Grid has no UI Automation peer, so assistive technology (and UI tests) could not
/// see the drop area; this exposes it as a named group while keeping its children accessible.
/// </summary>
public sealed class DropArea : Grid
{
    protected override AutomationPeer OnCreateAutomationPeer() => new DropAreaAutomationPeer(this);

    private sealed class DropAreaAutomationPeer(DropArea owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetClassNameCore() => nameof(DropArea);
    }
}
