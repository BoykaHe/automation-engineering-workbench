using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace TiaOpenness.Gui.Views;

/// <summary>A drawing of the question TIA Portal asks, with the button to choose marked.</summary>
public partial class TiaQuestionPicture : UserControl
{
    public TiaQuestionPicture() => InitializeComponent();
    protected override AutomationPeer OnCreateAutomationPeer() => new PicturePeer(this);

    private sealed class PicturePeer(FrameworkElement owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override string GetClassNameCore() => nameof(TiaQuestionPicture);
        protected override bool IsControlElementCore() => true;
    }
}
