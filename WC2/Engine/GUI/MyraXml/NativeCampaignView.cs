using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>XML-defined campaign chapter grid, preserving the old column slide
/// animation and game button identities. No legacy button input traversal.</summary>
public sealed class NativeCampaignView : NativeXmlSurface
{
    private readonly GUIMainMenu menu;
    private readonly Panel grid, left, right;
    internal float CenterOffset => (menu.rect.w - grid.Width.Value) * .5f;
    public NativeCampaignView(GUIMainMenu menu, bool tablet)
        : base(menu, tablet ? "ui/campaign-tablet.xmmp" : "ui/campaign-phone.xmmp",
            () => menu.lastPressed == 0, true, "Native campaign click: ")
    {
        this.menu = menu;
        grid = RootWidget.FindChildById<Panel>("chapters");
        left = RootWidget.FindChildById<Panel>("leftColumn"); right = RootWidget.FindChildById<Panel>("rightColumn");
        for (int i = 0; i < 4; i++)
        {
            var control = Control("chapter" + i); var column = i % 2 == 0 ? left : right;
            Button("chapter" + i).rect = new GUIRect(CenterOffset + column.Left,
                column.Top + control.Top, control.Width.Value, control.Height.Value);
        }
    }
    internal override void Synchronize()
    {
        // GUIMainMenu still animates these stable positions; the XML decides
        // their resting positions, row gaps, artwork and hit sizes.
        if (menu.buttonCampaigns[0] != null)
        {
            left.Left = (int)MathF.Round(menu.buttonCampaigns[0].rect.x - CenterOffset);
            right.Left = (int)MathF.Round(menu.buttonCampaigns[1].rect.x - CenterOffset);
        }
        base.Synchronize();
    }
}
