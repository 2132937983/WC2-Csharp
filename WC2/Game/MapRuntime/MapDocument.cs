using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace WC2.MapRuntime;

/// <summary>A reusable, saveable map object. Generated textures/meshes stay external.</summary>
public sealed class MapDocument
{
    public string Format { get; set; } = "wc2-map-document";
    public int Version { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Revision { get; set; } = "";
    public string TopologyId { get; set; } = "";
    public MapSource Source { get; set; } = new();
    public MapCrop Crop { get; set; } = new();
    public bool RepeatX { get; set; }
    public MapResource Geometry { get; set; } = new();
    public MapResource Mesh { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MapResource Links { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MapResource RegionTypes { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MapResource RegionEconomy { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MapResource RegionTerrain { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MapResource LinkAttributes { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MapResource RegionGeography { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MapResource LinkGeography { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MapResource RegionPresentation { get; set; }
    public MapViewState View { get; set; } = new();
    public Dictionary<int, string> RegionColors { get; set; } = new();
    public int? SelectedRegion { get; set; }
    [JsonIgnore] public string Directory { get; private set; } = "";
    public static readonly JsonSerializerOptions JsonOptions = new()
    { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public static MapDocument Load(string path)
        => Load(path, 0);

    private static MapDocument Load(string path, int depth)
    {
        if (depth > 4)
            throw new InvalidDataException("Map descriptor nesting is too deep");
        path = Path.GetFullPath(path);
        MapDocument map;
        if (Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = System.Xml.XmlReader.Create(path, new() { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
            var root = XDocument.Load(reader).Root;
            if (root?.Name == "map" && root.Attribute("document") is { } document)
                return Load(Path.Combine(Path.GetDirectoryName(path), document.Value), depth + 1);
            map = ImportManifest(path);
        }
        else map = JsonSerializer.Deserialize<MapDocument>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("Empty map document");
        map.Directory = Path.GetDirectoryName(path)!;
        map.Validate();
        return map;
    }

    public void Validate()
    {
        if (Format != "wc2-map-document" || Version != 1) throw new InvalidDataException("Unsupported map document version");
        if (string.IsNullOrWhiteSpace(Id) || Source == null || Crop == null || Geometry == null || Mesh == null ||
            View == null || RegionColors == null) throw new InvalidDataException("Incomplete map document");
        if (!double.IsFinite(Crop.X) || !double.IsFinite(Crop.Y) || !Positive(Crop.Width) || !Positive(Crop.Height) ||
            !Positive(Source.Width) || !Positive(Source.Height)) throw new InvalidDataException("Invalid map dimensions");
        if (string.IsNullOrEmpty(Source.Uri) || string.IsNullOrEmpty(Geometry.Uri) || string.IsNullOrEmpty(Mesh.Uri))
            throw new InvalidDataException("Map resources are missing");
        var resources = new List<MapResource> { Source, Geometry, Mesh };
        if (Links != null) {
            if (string.IsNullOrEmpty(Links.Uri)) throw new InvalidDataException("Missing link resource URI");
            resources.Add(Links);
        }
        foreach(var table in new[] { RegionTypes, RegionEconomy, RegionTerrain, LinkAttributes, RegionGeography, LinkGeography, RegionPresentation })
            if(table != null) {
                if(string.IsNullOrWhiteSpace(table.Uri))throw new InvalidDataException("Missing attribute table URI");
                resources.Add(table);
            }
        foreach (var resource in resources)
        {
            string file = Resolve(resource.Uri);
            if (!File.Exists(file)) throw new FileNotFoundException("Map resource not found", file);
            if (!string.IsNullOrEmpty(resource.Sha256) && !HashFile(file).Equals(resource.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Map resource revision changed: {resource.Uri}");
        }
        if (!float.IsFinite(View.X) || !float.IsFinite(View.Y) || !float.IsFinite(View.Zoom) || View.Zoom < 0)
            throw new InvalidDataException("Invalid saved map camera");
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0 && value < 1e8;
    public string Resolve(string uri)
    {
        if (uri.StartsWith("asset://", StringComparison.Ordinal)) return Path.GetFullPath(Path.Combine(AssetsRoot, uri[8..]));
        if (Path.IsPathRooted(uri)) return Path.GetFullPath(uri);
        string local = Path.GetFullPath(Path.Combine(Directory, uri));
        if (File.Exists(local)) return local;
        string asset = Path.Combine(AssetsRoot, uri);
        if (File.Exists(asset)) return Path.GetFullPath(asset);
        // Compatibility with the previous editor's source basename only.
        string mapAsset = Path.Combine(AssetsRoot, "maps", Path.GetFileName(uri));
        return File.Exists(mapAsset) ? Path.GetFullPath(mapAsset) : local;
    }

    public void Save(string path)
    {
        Validate();
        path = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(path)!;
        System.IO.Directory.CreateDirectory(directory);
        var saved = JsonSerializer.Deserialize<MapDocument>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;
        var resources = new List<(MapResource Source, MapResource Target)> {
            (Source, saved.Source), (Geometry, saved.Geometry), (Mesh, saved.Mesh) };
        if (Links != null) resources.Add((Links, saved.Links));
        if (RegionTypes != null) resources.Add((RegionTypes, saved.RegionTypes));
        if (RegionEconomy != null) resources.Add((RegionEconomy, saved.RegionEconomy));
        if (RegionTerrain != null) resources.Add((RegionTerrain, saved.RegionTerrain));
        if (LinkAttributes != null) resources.Add((LinkAttributes, saved.LinkAttributes));
        if (RegionGeography != null) resources.Add((RegionGeography, saved.RegionGeography));
        if (LinkGeography != null) resources.Add((LinkGeography, saved.LinkGeography));
        if (RegionPresentation != null) resources.Add((RegionPresentation, saved.RegionPresentation));
        foreach (var pair in resources)
        {
            string resourcePath = Resolve(pair.Source.Uri);
            pair.Target.Uri = pair.Source.Uri.StartsWith("asset://", StringComparison.Ordinal)
                ? pair.Source.Uri : Path.GetRelativePath(directory, resourcePath).Replace('\\', '/');
            // Plain named packages remain editable. Only preserve checksums for
            // older documents that explicitly opted into resource validation.
            pair.Target.Sha256 = string.IsNullOrEmpty(pair.Source.Sha256) ? "" : HashFile(resourcePath);
        }
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, JsonSerializer.Serialize(saved, JsonOptions)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static string HashFile(string path)
    { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant(); }

    private static MapDocument ImportManifest(string path)
    {
        using var reader = System.Xml.XmlReader.Create(path, new() { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != "board-package") throw new InvalidDataException("Expected an editor board-package manifest");
        var source = root.Element("source") ?? throw new InvalidDataException("Missing source");
        var scene = root.Element("scene") ?? throw new InvalidDataException("Missing scene");
        var areas = root.Element("areas") ?? throw new InvalidDataException("Missing areas");
        static double Number(XElement element, string name, double fallback = 0) =>
            double.TryParse((string)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : fallback;
        double width = Number(source, "crop-width", Number(scene, "width"));
        double sourceWidth = Number(source, "width");
        return new MapDocument
        {
            Id = (string)root.Attribute("id") ?? Path.GetFileName(Path.GetDirectoryName(path)),
            Name = (string)root.Attribute("name") ?? "Imported map",
            Revision = (string)root.Attribute("revision") ?? HashFile(path),
            TopologyId = (string)root.Attribute("topology-id") ?? "",
            Source = new MapSource { Uri = (string)source.Attribute("image") ?? "", Width = sourceWidth,
                Height = Number(source, "height"), Sha256 = (string)source.Attribute("sha256") ?? "",
                RepeatX = (string)source.Attribute("repeat-x") != "false",
                Appearance = (string)source.Attribute("appearance") },
            Crop = new MapCrop { X = Number(source, "crop-x"), Y = Number(source, "crop-y"), Width = width,
                Height = Number(source, "crop-height", Number(scene, "height")) },
            // v1's wrap-x meant crop-crosses-source-seam. Do not turn a regional
            // dateline crop into an endlessly repeating tiny map.
            RepeatX = (string)root.Attribute("version") == "1" ? Math.Abs(width - sourceWidth) < .001 :
                (string)scene.Attribute("wrap-x") == "true",
            Geometry = new MapResource { Uri = (string)areas.Attribute("geometry") ?? "board.geojson" },
            Mesh = new MapResource { Uri = (string)areas.Attribute("mesh") ?? "board.mesh.bin" },
            Links = root.Element("links") is { } links ? new MapResource { Uri = (string)links.Attribute("file") ?? "" } : null,
            RegionTypes = AttributeTable("regionTypes"), RegionEconomy = AttributeTable("regionEconomy"),
            RegionTerrain = AttributeTable("regionTerrain"), LinkAttributes = AttributeTable("linkAttributes"),
            RegionGeography = AttributeTable("regionGeography"), LinkGeography = AttributeTable("linkGeography"),
            RegionPresentation = AttributeTable("regionPresentation"),
        };
        MapResource AttributeTable(string name) => root.Element(name) is {} element
            ? new MapResource { Uri = (string)element.Attribute("file") ?? "", Sha256 = (string)element.Attribute("sha256") ?? "" } : null;
    }
}

public class MapResource {
    public string Uri { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Sha256 { get; set; }
}
public sealed class MapSource : MapResource
{
    public double Width { get; set; } public double Height { get; set; } public bool RepeatX { get; set; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Appearance { get; set; }
}
public sealed class MapCrop
{ public double X { get; set; } public double Y { get; set; } public double Width { get; set; } public double Height { get; set; } }
public sealed class MapViewState
{ public float X { get; set; } public float Y { get; set; } public float Zoom { get; set; } }
