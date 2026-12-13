using Microsoft.Xna.Framework;

namespace WC2;

/// <summary>An inverted square pyramid, drawn at the destination rather than across the map.
/// Brightness indicates whether the unit retains movement after the complete action.</summary>
public static class MovementTargetMarker
{
    public static Color ColorFor(int targetType, bool hasMovementLeft) => targetType switch
    {
        3 => hasMovementLeft ? new Color(0, 220, 0) : new Color(46, 156, 66),
        4 => hasMovementLeft ? new Color(240, 0, 0) : new Color(168, 45, 42),
        _ => hasMovementLeft ? new Color(220, 220, 0) : new Color(194, 152, 29)
    };

    // Pixel-space anchors from tools/ui/build-movement-pyramid.py. Runtime changes
    // only tint, scale and position; all lighting and cap shadows are in the neutral art.
    public const float ArtworkTipX = 64;
    public const float ArtworkTipY = 138;
    public const float ArtworkHeight = 130;

    public static void Draw(float x, float y, float height, Color color)
    {
        var image = g_GameRes.imageMovementPyramid;
        if (image == null) return;
        image.SetColor(color.PackedValue);
        image.RenderEx(x, y, 0, height / ArtworkHeight, 0);
    }

}

public sealed partial class CScene
{
    private bool RenderMovementTargetMarker(CArea target)
    {
        if (!g_GameSettings.enhancedMovement || SelectedMovementRange == null || areaSelected == null)
            return false;
        var army = areaSelected.GetArmy(SelectedArmyIndex);
        int remaining = SelectedMovementRange.RemainingAfterOperation(this, army, target.id);
        if (remaining < 0) return false;
        var point = DocumentMap?.Anchor(target.id)
            ?? new Vector2(target.info.armyPos[0], target.info.armyPos[1]);
        float height = 23.04f;
        if (DocumentMap is { } map)
        {
            var bounds = map.Geometry.Regions[target.id].Bounds;
            float span = Math.Min(map.Presentation.Spans[target.id], Math.Min(bounds.Width, bounds.Height));
            // Pure geometry scaling, without the unit renderer's minimum pixel size.
            height = span * map.Scale * .324f;
        }
        else if (areaData != null && target.id < areaData.Length)
        {
            var size = areaData[target.id].AreaSize;
            height = Math.Min(height, Math.Min(size[0], size[1]) * .324f);
        }
        // Keep both size and separation proportional on small regions. Centre the small
        // bob around a tip exactly 1.2 marker-heights north of the army anchor.
        float bob = (verticalArrowTimer / 20f + .5f) * height * .16f;
        MovementTargetMarker.Draw(point.X, point.Y - height * 1.2f + bob, height,
            MovementTargetMarker.ColorFor(target.targetType, remaining > 0));
        return true;
    }
}
