using System.Text.Json;
using Microsoft.Xna.Framework;

namespace WC2.MapRuntime;

public readonly record struct MapBounds(float X, float Y, float Width, float Height)
{
    public bool Intersects(MapBounds other) => X <= other.X + other.Width && X + Width >= other.X &&
        Y <= other.Y + other.Height && Y + Height >= other.Y;
    public bool Contains(float x, float y) => x >= X && x <= X + Width && y >= Y && y <= Y + Height;
    public static MapBounds Union(MapBounds a, MapBounds b)
    { float x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y); return new(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y); }
}

public sealed class MapRegion
{
    public int Index { get; init; }
    public string SourceId { get; init; } = "";
    public string Domain { get; init; } = "";
    public Vector2[][][] Polygons { get; init; } = Array.Empty<Vector2[][]>();
    public MapBounds Bounds { get; init; }
    public bool Contains(float x, float y)
    {
        if (!Bounds.Contains(x, y)) return false;
        foreach (var polygon in Polygons)
        {
            bool inside = false;
            foreach (var ring in polygon)
            {
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                {
                    Vector2 a = ring[j], b = ring[i];
                    double cross = (double)(b.X - a.X) * (y - a.Y) - (double)(b.Y - a.Y) * (x - a.X);
                    if (Math.Abs(cross) < 1e-7 && x >= Math.Min(a.X, b.X) && x <= Math.Max(a.X, b.X) &&
                        y >= Math.Min(a.Y, b.Y) && y <= Math.Max(a.Y, b.Y)) return true;
                    if ((a.Y > y) != (b.Y > y) && x < (double)(b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                        inside = !inside;
                }
            }
            if (inside) return true;
        }
        return false;
    }
}

/// <summary>Final display polygons and an exact picking index; independent of RAW resolution.</summary>
public sealed class MapGeometry
{
    public MapDocument Document { get; }
    public string TopologyId { get; }
    public MapRegion[] Regions { get; }
    private readonly Dictionary<(int, int), List<int>> buckets = new();
    private readonly List<int> largeRegions = new();
    private readonly float bucketSize;

    public MapGeometry(MapDocument document)
    {
        Document = document;
        using var json = JsonDocument.Parse(File.ReadAllText(document.Resolve(document.Geometry.Uri)));
        TopologyId = json.RootElement.TryGetProperty("metadata", out var metadata) &&
            metadata.TryGetProperty("topologyId", out var topology) && topology.ValueKind == JsonValueKind.String
            ? topology.GetString() : "";
        if (!string.IsNullOrEmpty(document.TopologyId) && !string.IsNullOrEmpty(TopologyId) && document.TopologyId != TopologyId)
            throw new InvalidDataException("Map document and geometry topology revisions differ");
        var features = json.RootElement.GetProperty("features");
        if (features.GetArrayLength() < 1 || features.GetArrayLength() > 60000) throw new InvalidDataException("Invalid map region count");
        Regions = new MapRegion[features.GetArrayLength()];
        foreach (var feature in features.EnumerateArray())
        {
            var props = feature.GetProperty("properties");
            int index = props.GetProperty("areaId").GetInt32();
            if (index < 0 || index >= Regions.Length || Regions[index] != null) throw new InvalidDataException("Region IDs must be unique and contiguous");
            var geometry = feature.GetProperty("geometry");
            var coordinates = geometry.GetProperty("coordinates");
            string type = geometry.GetProperty("type").GetString();
            if (type != "Polygon" && type != "MultiPolygon") throw new InvalidDataException("Expected polygon map geometry");
            var polygons = (type == "Polygon" ? new[] { coordinates } : coordinates.EnumerateArray().ToArray())
                .Select(polygon => polygon.EnumerateArray().Select(ring => ring.EnumerateArray().Select(point =>
                {
                    float x = point[0].GetSingle(), y = point[1].GetSingle();
                    if (!float.IsFinite(x) || !float.IsFinite(y)) throw new InvalidDataException("Nonfinite map coordinate");
                    return new Vector2(x, y);
                }).ToArray()).ToArray()).ToArray();
            if (polygons.Length == 0 || polygons.Any(p => p.Length == 0 || p.Any(r => r.Length < 3)))
                throw new InvalidDataException("Empty region polygon");
            float minX = polygons.Min(p => p.Min(r => r.Min(v => v.X))), minY = polygons.Min(p => p.Min(r => r.Min(v => v.Y)));
            float maxX = polygons.Max(p => p.Max(r => r.Max(v => v.X))), maxY = polygons.Max(p => p.Max(r => r.Max(v => v.Y)));
            Regions[index] = new MapRegion { Index = index, SourceId = props.TryGetProperty("sourceRegionId", out var id) ? id.ToString() : index.ToString(),
                Domain = props.TryGetProperty("domainKind", out var kind) ? kind.GetString() ?? "" : "", Polygons = polygons,
                Bounds = new(minX, minY, maxX - minX, maxY - minY) };
        }
        bucketSize = Math.Max(.0001f, (float)Math.Sqrt(document.Crop.Width * document.Crop.Height / Regions.Length) * 2);
        foreach (var region in Regions)
        {
            int minX = Bucket(region.Bounds.X), maxX = Bucket(region.Bounds.X + region.Bounds.Width);
            int minY = Bucket(region.Bounds.Y), maxY = Bucket(region.Bounds.Y + region.Bounds.Height);
            if ((long)(maxX - minX + 1) * (maxY - minY + 1) > 4096) { largeRegions.Add(region.Index); continue; }
            for (int y = minY; y <= maxY; y++) for (int x = minX; x <= maxX; x++)
            { if (!buckets.TryGetValue((x, y), out var list)) buckets[(x, y)] = list = new(); list.Add(region.Index); }
        }
    }
    private int Bucket(float position) => (int)MathF.Floor(position / bucketSize);
    /// <summary>Broad-phase candidates for a display-space brush; exact polygon checks remain with the caller.</summary>
    public IEnumerable<MapRegion> Query(MapBounds bounds)
    {
        int minX=Bucket(bounds.X),maxX=Bucket(bounds.X+bounds.Width),minY=Bucket(bounds.Y),maxY=Bucket(bounds.Y+bounds.Height);
        if((long)(maxX-minX+1)*(maxY-minY+1)>Math.Max(4096,buckets.Count*4L)){
            foreach(var region in Regions)if(region.Bounds.Intersects(bounds))yield return region;
            yield break;
        }
        var seen=new HashSet<int>();
        for(int y=minY;y<=maxY;y++)for(int x=minX;x<=maxX;x++)
            if(buckets.TryGetValue((x,y),out var candidates))foreach(int id in candidates)
                if(seen.Add(id)&&Regions[id].Bounds.Intersects(bounds))yield return Regions[id];
        foreach(int id in largeRegions)if(seen.Add(id)&&Regions[id].Bounds.Intersects(bounds))yield return Regions[id];
    }
    public int? HitTest(float x, float y)
    {
        float width = (float)Document.Crop.Width;
        if (Document.RepeatX) x = ((x % width) + width) % width;
        if (x < 0 || x >= width || y < 0 || y >= Document.Crop.Height) return null;
        int? found = null;
        if (buckets.TryGetValue((Bucket(x), Bucket(y)), out var candidates))
            foreach (int id in candidates) if (Regions[id].Contains(x, y)) { found = id; break; }
        foreach (int id in largeRegions) if ((!found.HasValue || id < found.Value) && Regions[id].Contains(x, y)) { found = id; break; }
        return found;
    }
}
