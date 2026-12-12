using Microsoft.Xna.Framework;

namespace WC2;

/// <summary>Shared local-space attachment for the ship and its layered transport badge.</summary>
internal static class TransportMarkLayout
{
    // Current mark_carriers_* backgrounds share this artwork: the visible tip is
    // (28,70) in a 64x86 atlas rectangle. Normalize to support SD/HD atlas loading.
    // Replacement background art must update this attachment point as well.
    internal static Vector2 Tip(ecImage badge)=>new(badge.width*28/64,badge.height*70/86);

    internal static Vector2 Place(ecImage ship,ecImage badge,float shipX,float shipY,float direction,float badgeScale)
    {
        var center=new Vector2(shipX+(ship.width*.5f-ship.textureRect.refx)*direction,
            shipY+ship.height*.5f-ship.textureRect.refy);
        var tip=Tip(badge);
        return center-(tip-new Vector2(badge.textureRect.refx,badge.textureRect.refy))*badgeScale;
    }
}
