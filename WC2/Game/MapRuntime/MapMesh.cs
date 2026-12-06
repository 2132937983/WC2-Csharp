using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WC2.MapRuntime;

public readonly record struct MapMeshRange(int FirstIndex, int IndexCount);
public readonly record struct MapDrawBatch(MapBounds Bounds, int FirstIndex, int IndexCount);

/// <summary>GPU-ready, indexed final geometry. No runtime Voronoi or polygon unions.</summary>
public sealed class MapMesh
{
    public VertexPositionColor[] Vertices { get; private set; }
    public int[] FillIndices { get; }
    public int[] BorderIndices { get; }
    public MapMeshRange[] Areas { get; }
    public MapMeshRange[] AreaVertices { get; }
    public MapMeshRange[] AreaBorders { get; }
    public MapDrawBatch[] FillBatches { get; }
    public MapDrawBatch[] BorderBatches { get; }
    public MapMesh(MapGeometry geometry)
    {
        var map = geometry.Document;
        using var stream = File.OpenRead(map.Resolve(map.Mesh.Uri));
        using var reader = new BinaryReader(stream);
        if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "BMSH" || reader.ReadUInt32() != 1)
            throw new InvalidDataException("Unsupported board mesh");
        uint count = reader.ReadUInt32(), vertexCount = reader.ReadUInt32(), indexCount = reader.ReadUInt32();
        if (count != geometry.Regions.Length || 20L + count * 8L + vertexCount * 8L + indexCount * 4L != stream.Length ||
            vertexCount > 50000000 || indexCount > 150000000) throw new InvalidDataException("Invalid board mesh dimensions");
        var records = new MapMeshRange[count];
        for (int i = 0; i < records.Length; i++)
        {
            uint first = reader.ReadUInt32(), length = reader.ReadUInt32();
            if (length % 3 != 0 || first + (long)length > indexCount || length == 0) throw new InvalidDataException("Invalid region mesh range");
            records[i] = new((int)first, (int)length);
        }
        var positions = new Vector2[vertexCount];
        for (int i = 0; i < positions.Length; i++)
        { float x = reader.ReadSingle(), y = reader.ReadSingle(); if (!float.IsFinite(x) || !float.IsFinite(y)) throw new InvalidDataException("Invalid mesh vertex"); positions[i] = new(x, y); }
        var sourceIndices = new int[indexCount];
        for (int i = 0; i < sourceIndices.Length; i++)
        { uint id = reader.ReadUInt32(); if (id >= vertexCount) throw new InvalidDataException("Invalid mesh index"); sourceIndices[i] = (int)id; }
        var vertices = new List<VertexPositionColor>();
        var allPositions = new Dictionary<(int, int), int>();
        var perArea = new List<int>[count];
        Areas = new MapMeshRange[count]; AreaVertices = new MapMeshRange[count]; AreaBorders = new MapMeshRange[count];
        static (int, int) Key(Vector2 p) => (BitConverter.SingleToInt32Bits(p.X == 0 ? 0 : p.X), BitConverter.SingleToInt32Bits(p.Y == 0 ? 0 : p.Y));
        for (int id = 0; id < records.Length; id++)
        {
            int firstVertex = vertices.Count; var unique = new Dictionary<(int, int), int>(); var indices = new List<int>();
            var record = records[id]; var color = RegionColor(map, geometry.Regions[id]);
            for (int i = 0; i < record.IndexCount; i++)
            {
                var p = positions[sourceIndices[record.FirstIndex + i]]; var key = Key(p);
                if (!unique.TryGetValue(key, out int vertex))
                { unique[key] = vertex = vertices.Count; vertices.Add(new(new Vector3(p, 0), color)); allPositions.TryAdd(key, vertex); }
                indices.Add(vertex);
            }
            perArea[id] = indices; AreaVertices[id] = new(firstVertex, vertices.Count - firstVertex);
        }
        var shared = new HashSet<(int, int)>(); var borders = new List<int>(); var ownBorders = new List<int>[count];
        int Vertex(Vector2 p)
        {
            var key = Key(p); if (allPositions.TryGetValue(key, out int id)) return id;
            allPositions[key] = id = vertices.Count; vertices.Add(new(new Vector3(p, 0), Color.White)); return id;
        }
        for (int id = 0; id < count; id++)
        {
            ownBorders[id] = new();
            foreach (var polygon in geometry.Regions[id].Polygons) foreach (var ring in polygon)
                for (int i = 0; i < ring.Length; i++)
                {
                    int a = Vertex(ring[i]), b = Vertex(ring[(i + 1) % ring.Length]); if (a == b) continue;
                    ownBorders[id].Add(a); ownBorders[id].Add(b);
                    if (shared.Add(a < b ? (a, b) : (b, a))) { borders.Add(a); borders.Add(b); }
                }
        }
        // Batch nearby areas: a few hundred calls even when tens of thousands
        // of regions are visible; local views skip whole batches by their bounds.
        float chunk = Math.Max(.0001f, (float)Math.Sqrt(map.Crop.Width * map.Crop.Height / Math.Max(1, count / 64.0)));
        var groups = Enumerable.Range(0, (int)count).GroupBy(id => (
            (int)MathF.Floor((geometry.Regions[id].Bounds.X + geometry.Regions[id].Bounds.Width / 2) / chunk),
            (int)MathF.Floor((geometry.Regions[id].Bounds.Y + geometry.Regions[id].Bounds.Height / 2) / chunk)));
        var fills = new List<int>(); var batches = new List<MapDrawBatch>();
        foreach (var group in groups)
        {
            int start = fills.Count; MapBounds bounds = geometry.Regions[group.First()].Bounds;
            foreach (int id in group) { bounds = MapBounds.Union(bounds, geometry.Regions[id].Bounds); Areas[id] = new(fills.Count, perArea[id].Count); fills.AddRange(perArea[id]); }
            batches.Add(new(bounds, start, fills.Count - start));
        }
        FillIndices = fills.ToArray(); FillBatches = batches.ToArray();
        var lineGroups = new Dictionary<(int, int), List<int>>(); var lineBounds = new Dictionary<(int, int), MapBounds>();
        for (int i = 0; i < borders.Count; i += 2)
        {
            var a = vertices[borders[i]].Position; var b = vertices[borders[i + 1]].Position;
            var key = ((int)MathF.Floor((a.X + b.X) / 2 / chunk), (int)MathF.Floor((a.Y + b.Y) / 2 / chunk));
            var bounds = new MapBounds(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
            if (!lineGroups.TryGetValue(key, out var list)) { lineGroups[key] = list = new(); lineBounds[key] = bounds; }
            else lineBounds[key] = MapBounds.Union(lineBounds[key], bounds);
            list.Add(borders[i]); list.Add(borders[i + 1]);
        }
        var lines = new List<int>(); var lineBatches = new List<MapDrawBatch>();
        foreach (var group in lineGroups) { int start = lines.Count; lines.AddRange(group.Value); lineBatches.Add(new(lineBounds[group.Key], start, group.Value.Count)); }
        BorderBatches = lineBatches.ToArray();
        // Individual outlines follow the shared border batch, for highlighted areas.
        for (int id = 0; id < count; id++) { AreaBorders[id] = new(lines.Count, ownBorders[id].Count); lines.AddRange(ownBorders[id]); }
        BorderIndices = lines.ToArray(); Vertices = vertices.ToArray();
    }
    public static Color RegionColor(MapDocument map, MapRegion region)
    {
        if (map.RegionColors.TryGetValue(region.Index, out string value))
        {
            string text = value.TrimStart('#');
            if (text.Length == 8 && uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out uint rgba))
                return new((byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8), (byte)rgba);
        }
        // Ownership and explicit saved colors may tint areas. An unassigned
        // region shows the original backing, without a diagnostic tile palette.
        return Color.Transparent;
    }
}
