using Microsoft.Xna.Framework;

namespace WC2.ScenarioEditor;

/// <summary>Display geometry brush hit test, independent of gameplay links and topology.</summary>
public static class ScenarioBrush
{
    /// <summary>屏幕圆形笔刷命中。新地图用最终多边形；旧地图保持原来的 RAW 网格取样。</summary>
    public static IEnumerable<int> HitScene(CScene scene, Vector2 center, float radius)
    {
        if (scene.DocumentMap is { } map)
        {
            float x = center.X, y = center.Y;
            scene.ScreenToScene(ref x, ref y);
            return HitRegions(map.Geometry, new(x / map.Scale, y / map.Scale), radius / scene.camera.scale / map.Scale);
        }

        var hits = new HashSet<int>();
        for (float dy = -radius; dy <= radius; dy += 4)
            for (float dx = -radius; dx <= radius; dx += 4)
            {
                if (dx * dx + dy * dy > radius * radius)
                    continue;
                float x = center.X + dx, y = center.Y + dy;
                scene.ScreenToScene(ref x, ref y);
                int id = (ushort)scene.areaMark.GetMark((int)x, (int)y);
                if (id < scene.areaCount)
                    hits.Add(id);
            }

        return hits;
    }

    /// <summary>地图局部坐标下的圆与多边形命中，包含边缘相交，排除只在孔洞内部的笔刷。</summary>
    public static IEnumerable<int> HitRegions(MapRuntime.MapGeometry geometry, Vector2 center, float radius)
    {
        var box = new MapRuntime.MapBounds(center.X - radius, center.Y - radius, radius * 2, radius * 2);
        foreach (var region in geometry.Query(box))
        {
            if (!region.Bounds.Intersects(box))
                continue;
            bool hit = region.Contains(center.X, center.Y);
            foreach (var polygon in region.Polygons)
            {
                if (hit)
                    break;
                foreach (var ring in polygon)
                {
                    for (int i = 0; i < ring.Length && !hit; i++)
                    {
                        var a = ring[i];
                        var edge = ring[(i + 1) % ring.Length] - a;
                        float t = edge.LengthSquared() > 0 ? Math.Clamp(Vector2.Dot(center - a, edge) / edge.LengthSquared(), 0, 1) : 0;
                        hit = Vector2.DistanceSquared(center, a + edge * t) <= radius * radius;
                    }

                    if (hit)
                        break;
                }
            }

            if (hit)
                yield return region.Index;
        }
    }
}
