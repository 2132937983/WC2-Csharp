using Microsoft.Xna.Framework;

namespace WC2;

public sealed partial class CScene
{
    private ecImage selectedOutlineZone;
    private Vector4[] selectedOutlineSegments = Array.Empty<Vector4>();

    private void RenderSelectedZoneOutline(float zoneScale)
    {
        int id = areaSelected.id;
        if (zoneImage == null || id < 0 || id >= zoneImage.Length) return;
        var zone = zoneImage[id];
        if (zone?.texture?.handle == null) return;
        if (selectedOutlineZone != zone)
        {
            // Read just the selected zone once; never scan pixels per frame or
            // approximate an irregular country with its bounding rectangle.
            ecGraphics.Instance().Flush();
            var tex = zone.texture; var rect = zone.textureRect;
            int x = (int)MathF.Round(rect.x * tex.xC), y = (int)MathF.Round(rect.y * tex.xC);
            int width = (int)MathF.Round(rect.w * tex.xC), height = (int)MathF.Round(rect.h * tex.xC);
            if (width <= 0 || height <= 0) return;
            var pixels = new Color[checked(width * height)];
            tex.handle.GetData(0, new Rectangle(x, y, width, height), pixels, 0, pixels.Length);
            var segments = new List<Vector4>();
            bool Inside(int px, int py) => px >= 0 && py >= 0 && px < width && py < height && pixels[py * width + px].A >= 128;
            // Coalesce straight runs rather than issue one draw per mask pixel.
            for (int row = 0; row <= height; row++) {
                int start = -1;
                for (int col = 0; col <= width; col++) {
                    bool edge = col < width && Inside(col, row - 1) != Inside(col, row);
                    if (edge && start < 0) start = col;
                    if (!edge && start >= 0) { segments.Add(new(start, row, col, row)); start = -1; }
                }
            }
            for (int col = 0; col <= width; col++) {
                int start = -1;
                for (int row = 0; row <= height; row++) {
                    bool edge = row < height && Inside(col - 1, row) != Inside(col, row);
                    if (edge && start < 0) start = row;
                    if (!edge && start >= 0) { segments.Add(new(col, start, col, row)); start = -1; }
                }
            }
            selectedOutlineSegments = segments.ToArray(); selectedOutlineZone = zone;
        }
        var texture = zone.texture;
        float X(float px) => areaData[id].AreaPos[0] + ((zone.flip[0] ? zone.textureRect.w * texture.xC - px : px) / texture.xC - zone.textureRect.refx) * zoneScale;
        float Y(float py) => areaData[id].AreaPos[1] + ((zone.flip[1] ? zone.textureRect.h * texture.xC - py : py) / texture.xC - zone.textureRect.refy) * zoneScale;
        var graphics = ecGraphics.Instance();
        float pixel = 1 / Math.Max(.0001f, camera.scale * graphics.layoutToScreenMultiplier[0]);
        for (int layer = 0; layer < 3; layer++) {
            float width = layer == 0 ? 5 : layer == 1 ? 3 : 1.25f;
            uint color = FlashAreaColor(SelectedOutlineColor, layer == 0 ? .12f : layer == 1 ? .26f : .85f);
            foreach (var edge in selectedOutlineSegments)
                graphics.RenderLine(X(edge.X), Y(edge.Y), X(edge.Z), Y(edge.W), color, width * pixel);
        }
    }
}
