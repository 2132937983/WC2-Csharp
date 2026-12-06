using System.Text.Json;

namespace WC2.MapRuntime;

public sealed record MapEdgeGeography(int First, int Second, bool Coast, bool River, float RiverWidthScale);

/// <summary>Independent authored tables. Display geometry never supplies game adjacency.</summary>
public sealed class MapAttributes
{
    public string[] Domains { get; }
    public string[] Types { get; }
    public string[] Names { get; }
    public bool[] NameItalic { get; }
    public int[] BaseTax { get; }
    public int[] BaseIndustry { get; }
    public bool HasEconomy { get; }
    public MapEdgeGeography[] Edges { get; } = [];
    public MapAttributes(MapGeometry geometry, MapLinks links)
    {
        var map = geometry.Document; int count = geometry.Regions.Length;
        Domains = geometry.Regions.Select(r => r.Domain is "sea" or "ocean" or "water" or "lake" ? "sea" : "land").ToArray();
        Types = Enumerable.Repeat("normal", count).ToArray(); Names = Enumerable.Repeat("", count).ToArray();
        NameItalic = new bool[count];
        BaseTax = new int[count]; BaseIndustry = new int[count];
        void Table(MapResource resource, string format, Action<JsonElement> read)
        {
            if (resource == null) return;
            using var json = JsonDocument.Parse(File.ReadAllText(map.Resolve(resource.Uri)));
            var root = json.RootElement;
            if (root.GetProperty("format").GetString() != format || root.GetProperty("version").GetInt32() != 1 ||
                root.GetProperty("topologyId").GetString() != map.TopologyId) throw new InvalidDataException("Attribute table topology/version mismatch: " + format);
            var seen = new HashSet<int>();
            foreach (var entry in root.GetProperty("regions").EnumerateArray()) {
                int id = entry.GetProperty("areaId").GetInt32();
                if (id < 0 || id >= count || !seen.Add(id) || entry.GetProperty("sourceRegionId").ToString() != geometry.Regions[id].SourceId)
                    throw new InvalidDataException("Attribute table region mapping mismatch");
            }
            if (seen.Count != count) throw new InvalidDataException("Incomplete attribute table mapping");
            read(root);
        }
        void Entries(JsonElement root, Action<int, JsonElement> read)
        {
            var seen = new HashSet<int>();
            foreach (var entry in root.GetProperty("entries").EnumerateArray()) {
                int id = entry.GetProperty("areaId").GetInt32();
                if (id < 0 || id >= count || !seen.Add(id) || entry.GetProperty("sourceRegionId").ToString() != geometry.Regions[id].SourceId)
                    throw new InvalidDataException("Attribute record mapping mismatch");
                read(id, entry);
            }
            if (seen.Count != count) throw new InvalidDataException("Incomplete attribute records");
        }
        Table(map.RegionGeography, "wc2-region-geography", root => Entries(root, (id, entry) => {
            var domain = entry.GetProperty("domain");
            if (domain.ValueKind == JsonValueKind.Null) return;
            string value = domain.GetString();
            if (value is not ("land" or "sea")) throw new InvalidDataException("Invalid region geography");
            Domains[id] = value;
        }));
        Table(map.RegionTypes, "wc2-region-types", root => Entries(root, (id, entry) => {
            string type = entry.GetProperty("type").GetString();
            if (type is not ("normal" or "port" or "large city" or "normal city" or "capital")) throw new InvalidDataException("Invalid region type");
            Types[id] = type;
            if(entry.TryGetProperty("nameItalic",out var italic)) {
                if(italic.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw new InvalidDataException("Invalid name italic style");
                NameItalic[id]=italic.GetBoolean();
            }
            if (entry.TryGetProperty("name", out var name)) {
                string text = name.GetString();
                if (text == null || text.Length > 120 || text.Any(char.IsControl)) throw new InvalidDataException("Invalid region name");
                Names[id] = text.Trim();
            }
        }));
        HasEconomy = map.RegionEconomy != null;
        Table(map.RegionEconomy, "wc2-region-economy", root => Entries(root, (id, entry) => {
            int tax = entry.GetProperty("baseTax").GetInt32(), industry = entry.GetProperty("baseIndustry").GetInt32();
            if (tax < 0 || industry < 0 || tax > 1000000000 || industry > 1000000000) throw new InvalidDataException("Invalid region economy");
            BaseTax[id] = tax; BaseIndustry[id] = industry;
        }));
        var edges = new List<MapEdgeGeography>();
        Table(map.LinkGeography, "wc2-link-geography", root => {
            if (links == null) throw new InvalidDataException("Link geography requires links");
            var seen = new HashSet<(int, int)>();
            var groups = new List<object>();
            foreach (string group in new[] { "topologyEdges", "remoteLinks" }) {
                var pairs = new List<int[]>();
                foreach (var entry in root.GetProperty(group).EnumerateArray()) {
                    int a = entry.GetProperty("first").GetInt32(), b = entry.GetProperty("second").GetInt32();
                    if (a < 0 || b < 0 || a >= count || b >= count || a == b || !links.Neighbors[a].Contains(b) || !seen.Add((Math.Min(a,b),Math.Max(a,b))))
                        throw new InvalidDataException("Link geography endpoints mismatch");
                    float width = entry.TryGetProperty("riverWidthScale", out var w) && w.ValueKind != JsonValueKind.Null ? w.GetSingle() : 1;
                    if (!float.IsFinite(width) || width < .1f || width > 8) throw new InvalidDataException("Invalid river width scale");
                    edges.Add(new(a,b,entry.GetProperty("coast").GetBoolean(),entry.GetProperty("river").GetBoolean(),width));
                    pairs.Add([Math.Min(a,b),Math.Max(a,b)]);
                }
                groups.Add(new object[] { group == "topologyEdges" ? "topology" : "remote", pairs.OrderBy(p=>p[0]).ThenBy(p=>p[1]).ToArray() });
            }
            if (seen.Count != links.EdgeCount) throw new InvalidDataException("Incomplete link geography");
            byte[] canonical = JsonSerializer.SerializeToUtf8Bytes(new object[] { map.TopologyId, groups[0], groups[1] });
            string revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(canonical)).ToLowerInvariant();
            if (root.GetProperty("linksId").GetString() != revision) throw new InvalidDataException("Link geography revision mismatch");
        });
        Edges = edges.ToArray();
    }
}
