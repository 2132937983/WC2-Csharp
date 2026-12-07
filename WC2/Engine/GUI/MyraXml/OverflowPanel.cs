using Microsoft.Xna.Framework;
using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>Myra 1.6.8 draws unclipped children outside a Panel but its stock
/// HitTest rejects them first. Opt-in container that keeps both rules aligned.</summary>
public sealed class OverflowPanel : Panel
{
    public override Widget HitTest(Point point)
    {
        if (Desktop == null || !Visible) return null;
        if (ClipToBounds || ContainsGlobalPoint(point)) return base.HitTest(point);
        // Same last-on-top rule as native Myra; ZIndex sorting is stable.
        foreach (var child in Widgets.Reverse().OrderByDescending(child => child.ZIndex))
        {
            var hit = child.HitTest(point);
            if (hit != null) return hit;
        }
        return null;
    }
}
