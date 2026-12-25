using Avalonia.Controls;

namespace Re.Module.Sharing.Desktop;

/// <summary>Reusable shared-profile review control. It is data-context driven by
/// <see cref="ShareReviewViewModel"/> and is hosted inline in Sharing and by the host review
/// presenter for the Netplay party flow; it needs no code-behind wiring.</summary>
internal sealed partial class ShareReviewView : UserControl
{
    public ShareReviewView()
    {
        InitializeComponent();
    }
}
