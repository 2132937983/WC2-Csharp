using System.Text.Json;

namespace WC2.MapRuntime;

/// <summary>Independent authored topology. Never inferred from display polygons.</summary>
public sealed class MapLinks
{
    public int[][] Neighbors { get; }
    public int EdgeCount { get; }
    public string TopologyId { get; }
    public MapLinks(MapGeometry geometry, MapResource resource)
    {
        var map = geometry.Document;
        string path = map.Resolve(resource.Uri);
        if (!string.IsNullOrEmpty(resource.Sha256) && !MapDocument.HashFile(path).Equals(resource.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Link resource hash changed");
        using var stream = File.OpenRead(path); using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        static JsonElement Field(JsonElement node, string key) => node.TryGetProperty(key, out var value)
            ? value : throw new InvalidDataException($"Link resource missing {key}");
        static int Number(JsonElement node, string key) => node.TryGetProperty(key, out var value) && value.TryGetInt32(out int result)
            ? result : throw new InvalidDataException($"Invalid link {key}");
        if (Field(root, "format").GetString() != "wc2-region-links" || Number(root, "version") != 1 ||
            Field(root, "directed").ValueKind != JsonValueKind.False)
            throw new InvalidDataException("Unsupported region link format");
        TopologyId = Field(root, "topologyId").GetString();
        if (string.IsNullOrEmpty(TopologyId) || TopologyId != map.TopologyId || TopologyId != geometry.TopologyId)
            throw new InvalidDataException("Link resource does not match the map topology revision");
        var regions = Field(root, "regions"); int count = geometry.Regions.Length;
        if (regions.ValueKind != JsonValueKind.Array || regions.GetArrayLength() != count)
            throw new InvalidDataException("Link region count does not match map geometry");
        var seen = new bool[count];
        foreach (var region in regions.EnumerateArray()) {
            int id = Number(region, "areaId");
            if (id < 0 || id >= count || seen[id] || Field(region, "sourceRegionId").ToString() != geometry.Regions[id].SourceId)
                throw new InvalidDataException("Link source/runtime region ID mapping does not match geometry");
            seen[id] = true;
        }
        var edges = Field(root, "links");
        if (edges.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Expected region link edge list");
        var neighbors = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
        var pairs = new HashSet<ulong>();
        foreach (var edge in edges.EnumerateArray()) {
            int a = Number(edge, "first"), b = Number(edge, "second");
            if (a < 0 || b < 0 || a >= count || b >= count || a == b)
                throw new InvalidDataException("Invalid region link endpoint");
            ulong key = ((ulong)(uint)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
            if (!pairs.Add(key)) throw new InvalidDataException("Duplicate region link");
            neighbors[a].Add(b); neighbors[b].Add(a);
        }
        Neighbors = neighbors.Select(list => { list.Sort(); return list.ToArray(); }).ToArray();
        EdgeCount = pairs.Count;
    }
}
