using Myra.Graphics2D;
using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>Native stack layout with WC2's first-child-on-top paint order.
/// Atlas shadows extend past the hit rectangles and overlap the next row.</summary>
public sealed class LegacyMenuStack : VerticalStackPanel
{
    public override void InternalRender(RenderContext context)
    {
        foreach (var child in Widgets.Reverse()) child.Render(context);
    }
}
