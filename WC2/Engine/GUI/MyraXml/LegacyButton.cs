using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>XML/layout node only. Its game counterpart remains an ordinary
/// WC2.GUIButton, with the original inheritance, rendering and touch handling.</summary>
public sealed class LegacyButton : Widget
{
    public string NormalImage { get; set; }
    public string PressedImage { get; set; }
    public string BackgroundImage { get; set; }
    public string Text { get; set; }
    public string TextImage { get; set; }
    public bool GreyPressed { get; set; }
    public bool Sound { get; set; } = true;
}
