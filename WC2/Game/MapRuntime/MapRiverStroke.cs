using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WC2.MapRuntime;

/// <summary>Continuous display strokes over already-authored river contours.
/// Joins use miters with a bevel limit; no rounding or centerline smoothing.</summary>
public sealed class MapRiverStroke
{
    private sealed class Node
    {
        public Vector2 Point;
        public readonly List<(int Other, float Width)> Links = new();
    }
    private readonly Node[] nodes;
    private readonly (int First, int Second, float Width)[] edges;
    private readonly Vector2[] projected;
    public VertexPositionColor[] Vertices { get; }
    public int VertexCount { get; private set; }
    public static float WidthPixels(float pixelsPerUnit, float widthScale) => Math.Max(.6f, .16f * pixelsPerUnit * widthScale);
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    public MapRiverStroke(IEnumerable<MapDecoration.RiverSegment> segments)
    {
        var list = new List<Node>(); var pairs = new List<(int, int, float)>();
        var lookup = new Dictionary<(long, long), int>();
        int Index(Vector2 point)
        {
            var key = ((long)Math.Round(point.X * 100000), (long)Math.Round(point.Y * 100000));
            if (lookup.TryGetValue(key, out int id)) return id;
            id = list.Count; lookup.Add(key, id); list.Add(new Node { Point = point }); return id;
        }
        foreach (var segment in segments)
        {
            int a = Index(segment.First), b = Index(segment.Second); if (a == b) continue;
            pairs.Add((a, b, segment.WidthScale));
            list[a].Links.Add((b, segment.WidthScale)); list[b].Links.Add((a, segment.WidthScale));
        }
        nodes = list.ToArray(); edges = pairs.ToArray(); projected = new Vector2[nodes.Length];
        Vertices = new VertexPositionColor[edges.Length * 18];
    }

    public void Update(Matrix transform, float pixelsPerUnit)
    {
        VertexCount = 0;
        for (int i = 0; i < nodes.Length; i++) projected[i] = Vector2.Transform(nodes[i].Point, transform);
        void Triangle(Vector2 a, Vector2 b, Vector2 c)
        {
            var color = new Color(95, 151, 177);
            Vertices[VertexCount++] = new(new Vector3(a, 0), color);
            Vertices[VertexCount++] = new(new Vector3(b, 0), color);
            Vertices[VertexCount++] = new(new Vector3(c, 0), color);
        }
        foreach (var (first, second, width) in edges)
        {
            var a = projected[first]; var b = projected[second]; var direction = b - a;
            if (direction.LengthSquared() < 1e-12f) continue;
            direction.Normalize(); var normal = new Vector2(-direction.Y, direction.X) * (WidthPixels(pixelsPerUnit, width) / 2);
            Triangle(a + normal, b + normal, b - normal); Triangle(a + normal, b - normal, a - normal);
        }
        for (int index = 0; index < nodes.Length; index++)
        {
            var links = nodes[index].Links; var center = projected[index];
            if (links.Count < 2) continue;
            if (links.Count == 2)
            {
                var d0 = projected[links[0].Other] - center; var d1 = projected[links[1].Other] - center;
                if (d0.LengthSquared() < 1e-12f || d1.LengthSquared() < 1e-12f) continue;
                d0.Normalize(); d1.Normalize(); float turn = Cross(d0, d1);
                if (Math.Abs(turn) < 1e-5f) continue;
                float r0 = WidthPixels(pixelsPerUnit, links[0].Width) / 2, r1 = WidthPixels(pixelsPerUnit, links[1].Width) / 2;
                float sign = -Math.Sign(turn);
                var p0 = new Vector2(-d0.Y, d0.X) * (r0 * sign);
                var p1 = new Vector2(-d1.Y, d1.X) * (-r1 * sign);
                var tip = p0 + d0 * (Cross(p1 - p0, d1) / turn);
                if (tip.Length() <= 3 * Math.Max(r0, r1))
                {
                    Triangle(center, center + p0, center + tip);
                    Triangle(center, center + tip, center + p1);
                }
                else Triangle(center, center + p0, center + p1);
            }
            else
            {
                // At confluences, join the actual strip corners. No circular cap
                // can wash out the junction's authored angular outline.
                var corners = new List<Vector2>(links.Count * 2);
                foreach (var (other, width) in links)
                {
                    var d = projected[other] - center; if (d.LengthSquared() < 1e-12f) continue;
                    d.Normalize(); var n = new Vector2(-d.Y, d.X) * (WidthPixels(pixelsPerUnit, width) / 2);
                    corners.Add(n); corners.Add(-n);
                }
                corners.Sort((a, b) => MathF.Atan2(a.Y, a.X).CompareTo(MathF.Atan2(b.Y, b.X)));
                for (int i = 0; i < corners.Count; i++) Triangle(center, center + corners[i], center + corners[(i + 1) % corners.Count]);
            }
        }
    }
}
