using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MintMic.UI;

// WPF flips a CheckBox or ToggleButton for a screen reader without raising Click, so nothing would happen.
// These two act the same whoever presses them.

/// <summary>An on/off switch.</summary>
public sealed class Switch : CheckBox
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(Switch owner) : CheckBoxAutomationPeer(owner), IToggleProvider
    {
        void IToggleProvider.Toggle()
        {
            if (!IsEnabled()) throw new System.Windows.Automation.ElementNotEnabledException();
            owner.OnClick();
        }
    }
}

/// <summary>A button that stays pressed.</summary>
public class PressButton : ToggleButton
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(PressButton owner) : ToggleButtonAutomationPeer(owner), IToggleProvider
    {
        void IToggleProvider.Toggle()
        {
            if (!IsEnabled()) throw new System.Windows.Automation.ElementNotEnabledException();
            owner.OnClick();
        }
    }
}
