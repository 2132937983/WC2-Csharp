using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using WC2.MapRuntime;

namespace WC2.ScenarioEditor;

// 管理新地图模式的地图集合
public enum MapPart
{
    Geometry,
    Background,
    Links,
    Types,
    Economy,
    Geography,
    LinkGeography,
    LinkAttributes,
    Presentation
}

public sealed record MapPartSource(
    MapPart Part,
    string Id,
    string Name,
    string Uri,
    string Package,
    string Topology = "",
    string Revision = "",
    MapSource Background = null
);
/// <summary>Independent resource choices; geometry and its mesh/crop travel together.</summary>
public sealed class EditorMapAssembly
{
    public static readonly MapPart[] Parts = Enum.GetValues<MapPart>();
    // 把分项枚举转换成中文名称，如“经济”“海岸与河流”。
    public static string Title(MapPart part) => part switch
    {
        MapPart.Geometry => "地块形状",
        MapPart.Background => "底图",
        MapPart.Links => "地块链接",
        MapPart.Types => "地块类型",
        MapPart.Economy => "经济",
        MapPart.Geography => "海陆属性",
        MapPart.LinkGeography => "海岸与河流",
        MapPart.LinkAttributes => "链接属性",
        _ => "渲染点位"
    };
    private readonly List<MapPartSource> sources = new();
    private readonly EditorMapCatalog catalog;
    public string DefaultSwitches => catalog.Entries.FirstOrDefault(e => e.Id == this[MapPart.Geometry]?.Package)?.Switches;

    private readonly Dictionary<string, MapDocument> packages = new();
    private readonly Dictionary<MapPart, MapPartSource> selected = new();
    public MapPartSource this[MapPart part] => selected.GetValueOrDefault(part);
    public bool Changed
    {
        get; private set;
    }

    public EditorMapAssembly(EditorMapCatalog catalog, MapDocument current = null)
    {
        this.catalog = catalog;
        foreach (var entry in catalog.Entries.Where(e => !e.Legacy))
        {
            var document = MapDocument.Load(GetPath(entry.Definition));
            packages.Add(entry.Id, document);
            sources.Add(new(MapPart.Geometry, entry.Id, entry.Name, entry.Definition, entry.Id, document.TopologyId, document.Revision));
            foreach (var part in Parts.Where(p => p != MapPart.Geometry))
            {
                if (Resource(document, part) is not { } resource)
                    continue;
                string uri = Portable(document.Resolve(resource.Uri));
                if (sources.Any(s => s.Part == part && s.Uri == uri))
                    continue;
                string name = part == MapPart.Background
                    ? entry.Id.StartsWith("external-", StringComparison.Ordinal) ? entry.Name + " · 底图" : "世界底图 · 中性色"
                    : entry.Name;
                sources.Add(new(
                    part,
                    entry.Id + ":" + part,
                    name,
                    uri,
                    entry.Id,
                    document.TopologyId,
                    document.Revision,
                    part == MapPart.Background ? document.Source : null
                ));
            }
        }

        var catalogXml = ScenarioDocument.Read("maps/catalog.xml").Root;
        foreach (var resource in catalogXml.Elements("resource"))
        {
            var part = Enum.Parse<MapPart>((string)resource.Attribute("part"));
            string uri = (string)resource.Attribute("file");
            string topology = "", revision = "";
            if (part != MapPart.Background)
            {
                using var json = JsonDocument.Parse(File.ReadAllText(GetPath(uri)));
                topology = json.RootElement.GetProperty("topologyId").GetString();
                revision = json.RootElement.TryGetProperty("geometryRevision", out var r) ? r.GetString() : "";
            }

            var background = part == MapPart.Background ? new MapSource
            {
                Uri = uri,
                Width = (double)resource.Attribute("width"),
                Height = (double)resource.Attribute("height"),
                RepeatX = (string)resource.Attribute("repeat-x") != "false",
                Appearance = (string)resource.Attribute("appearance")
            }

            : null;
            sources.Add(new(
                part,
                (string)resource.Attribute("id"),
                (string)resource.Attribute("name"),
                Portable(GetPath(uri)),
                "",
                topology,
                revision,
                background
            ));
        }

        var geometry = sources.FirstOrDefault(s => s.Part == MapPart.Geometry && current != null
            && packages[s.Package].Resolve(packages[s.Package].Geometry.Uri) == current.Resolve(current.Geometry.Uri)) ?? sources.First(s => s.Part == MapPart.Geometry);
        Select(geometry);
        if (current != null)
            foreach (var part in Parts.Where(p => p != MapPart.Geometry))
            {
                var resource = Resource(current, part);
                if (resource == null)
                    selected[part] = null;
                else
                {
                    string uri = Portable(current.Resolve(resource.Uri));
                    var source = sources.FirstOrDefault(s => s.Part == part && s.Uri == uri);
                    if (source == null)
                    {
                        source = new(
                            part,
                            "current:" + part,
                            "当前工程",
                            uri,
                            "",
                            current.TopologyId,
                            current.Revision,
                            part == MapPart.Background ? current.Source : null
                        );
                        sources.Add(source);
                    }

                    selected[part] = source;
                }
            }

        Changed = false;
    }

    // 获取某分项可选的资源，同时过滤不兼容项，并按名称、ID、路径搜索。没有选择链接时，不提供链接地理和链接属性选项。
    public MapPartSource[] Options(MapPart part, string query = "") => part is MapPart.LinkGeography or MapPart.LinkAttributes && this[MapPart.Links] == null ? [] : sources
        .Where(s => s.Part == part && Compatible(s) && (s.Name + " " + s.Id + " " + s.Uri).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
        .ToArray();
    // 做初步兼容判断：一般要求拓扑 ID 一致；渲染点位还要匹配几何版本。底图和地块形状本身不受过滤
    private bool Compatible(MapPartSource source) => source.Part is MapPart.Geometry or MapPart.Background
        || source.Topology == this[MapPart.Geometry].Topology
        && (source.Part != MapPart.Presentation || source.Revision == "" || source.Revision == this[MapPart.Geometry].Revision);
    // 修改当前选择。换地块形状时保留兼容的已选项，并替换不兼容项；换链接来源时会清除不配套的链接属性。
    public void Select(MapPartSource source)
    {
        if (!Compatible(source))
            throw new InvalidDataException("分项与当前地块形状不兼容");
        if (source.Part == MapPart.Geometry)
        {
            selected[MapPart.Geometry] = source;
            var document = packages[source.Package];
            foreach (var part in Parts.Where(p => p != MapPart.Geometry))
            {
                if (selected.ContainsKey(part) && (selected[part] == null || Compatible(selected[part])))
                    continue;
                var resource = Resource(document, part);
                selected[part] = resource == null ? null : sources.First(s => s.Part == part && s.Uri == Portable(document.Resolve(resource.Uri)));
            }
        }
        else
            selected[source.Part] = source;
        if (source.Part == MapPart.Links)
            foreach (var dependent in new[]
            {
                MapPart.LinkGeography,
                MapPart.LinkAttributes
            }

            )
                if (this[dependent] is { } prior && prior.Package != source.Package)
                    selected[dependent] = null;
        Changed = true;
    }

    // 将可选分项设为“不使用”。地块形状和底图不能清空；清空链接也会清空依赖它的两个属性表。
    public void Clear(MapPart part)
    {
        if (part is MapPart.Geometry or MapPart.Background)
            throw new InvalidOperationException("地块形状和底图不可为空");
        selected[part] = null;
        if (part == MapPart.Links)
        {
            selected[MapPart.LinkGeography] = null;
            selected[MapPart.LinkAttributes] = null;
        }

        Changed = true;
    }

    // 按当前选择组装地图描述，并实际读取几何、网格、链接、属性和点位进行校验。成功后返回地图描述与几何数据。
    public (MapDocument Document, MapGeometry Geometry) Validate()
    {
        var document = MapDocument.Load(GetPath(this[MapPart.Geometry].Uri));
        document.Source.Uri = this[MapPart.Background].Uri;
        var background = this[MapPart.Background].Background;
        document.Source.Width = background.Width;
        document.Source.Height = background.Height;
        document.Source.RepeatX = background.RepeatX;
        document.Source.Appearance = background.Appearance;
        document.Source.Sha256 = "";
        foreach (var part in Parts.Where(p => p is not (MapPart.Geometry or MapPart.Background)))
            SetResource(document, part, this[part] is { } source ? new MapResource { Uri = source.Uri } : null);
        document.Validate();
        var geometry = new MapGeometry(document);
        var mesh = new MapMesh(geometry);
        var links = document.Links == null ? null : new MapLinks(geometry, document.Links);
        _ = new MapAttributes(geometry, links);
        _ = new MapPresentation(geometry, mesh);
        if (document.LinkAttributes != null)
            ValidateLinkAttributes(geometry, links, document.LinkAttributes);
        return (document, geometry);
    }

    // 专门检查链接属性文件：格式、拓扑、地块 ID、链接集合和版本是否匹配，避免属性套错链接。
    internal static void ValidateLinkAttributes(MapGeometry geometry, MapLinks links, MapResource resource)
    {
        if (links == null)
            throw new InvalidDataException("链接属性需要地块链接");
        using var json = JsonDocument.Parse(File.ReadAllText(geometry.Document.Resolve(resource.Uri)));
        var root = json.RootElement;
        if (root.GetProperty("format").GetString() != "wc2-link-attributes" || root.GetProperty("version").GetInt32() != 1
            || root.GetProperty("topologyId").GetString() != geometry.TopologyId)
            throw new InvalidDataException("链接属性与地块形状不兼容");
        var mapping = root.GetProperty("regions").EnumerateArray().ToArray();
        if (mapping.Length != geometry.Regions.Length || mapping
            .Select(e => e.GetProperty("areaId").GetInt32()).Distinct().Count() != mapping.Length || mapping.Any(e => e.GetProperty("areaId").GetInt32() is int id
                && (id < 0 || id >= mapping.Length || e.GetProperty("sourceRegionId").ToString() != geometry.Regions[id].SourceId)))
            throw new InvalidDataException("链接属性的地块 ID 不匹配");
        var groups = new List<object>();
        var seen = new HashSet<(int, int)>();
        foreach (string group in new[]
        {
            "topologyEdges",
            "remoteLinks"
        }

        )
        {
            var pairs = root.GetProperty(group).EnumerateArray()
                .Select(e => new[] { e.GetProperty("first").GetInt32(), e.GetProperty("second").GetInt32() })
                .Select(p => new[] { Math.Min(p[0], p[1]), Math.Max(p[0], p[1]) })
                .OrderBy(p => p[0])
                .ThenBy(p => p[1])
                .ToArray();
            foreach (var pair in pairs)
                if (pair[0] < 0 || pair[1] >= links.Neighbors.Length || !links.Neighbors[pair[0]].Contains(pair[1]) || !seen.Add((pair[0], pair[1])))
                    throw new InvalidDataException("链接属性与所选链接不匹配");
            groups.Add(new object[] { group == "topologyEdges" ? "topology" : "remote", pairs });
        }

        string revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new object[] { geometry.TopologyId, groups[0], groups[1] }))).ToLowerInvariant();
        if (seen.Count != links.EdgeCount || root.GetProperty("linksId").GetString() != revision)
            throw new InvalidDataException("链接属性版本不匹配");
    }

    // 把组合结果保存成新的地图描述 JSON 和入口 XML，返回 user://maps/editor-map-N.xml。不会复制所有素材，也不会覆盖原地图资源。
    public string SaveDescriptor(MapDocument validated)
    {
        string directory = GetDocumentPath("maps");
        Directory.CreateDirectory(directory);
        int number = 1;
        string stem;
        do
        {
            stem = Path.Combine(directory, "editor-map-" + number++);
        }
        while (File.Exists(stem + ".xml") || File.Exists(stem + ".json"));
        validated.Save(stem + ".json");
        var package = ScenarioDocument.Read(this[MapPart.Geometry].Uri).Root;
        var wrapper = new XDocument(new XElement(
            "map",
            new XAttribute("document", Path.GetFileName(stem) + ".json"),
            new XAttribute("scene-scale", (string)package.Attribute("scene-scale") ?? "1")
        ));
        wrapper.Save(stem + ".xml");
        return "user://maps/" + Path.GetFileName(stem) + ".xml";
    }

    // 转化为assets开头的路径
    public static string Portable(string path)
    {
        string assets = Path.GetFullPath(AssetsRoot) + Path.DirectorySeparatorChar;
        return path.StartsWith(assets, StringComparison.OrdinalIgnoreCase) ? "asset://" + Path.GetRelativePath(AssetsRoot, path).Replace('\\', '/') : path;
    }

    private static MapResource Resource(MapDocument document, MapPart part) => part switch
    {
        MapPart.Background => document.Source,
        MapPart.Links => document.Links,
        MapPart.Types => document.RegionTypes,
        MapPart.Economy => document.RegionEconomy,
        MapPart.Geography => document.RegionGeography,
        MapPart.LinkGeography => document.LinkGeography,
        MapPart.LinkAttributes => document.LinkAttributes,
        MapPart.Presentation => document.RegionPresentation,
        _ => null
    };
    private static void SetResource(MapDocument document, MapPart part, MapResource resource)
    {
        switch (part)
        {
            case MapPart.Links:
                document.Links = resource;
                break;
            case MapPart.Types:
                document.RegionTypes = resource;
                break;
            case MapPart.Economy:
                document.RegionEconomy = resource;
                break;
            case MapPart.Geography:
                document.RegionGeography = resource;
                break;
            case MapPart.LinkGeography:
                document.LinkGeography = resource;
                break;
            case MapPart.LinkAttributes:
                document.LinkAttributes = resource;
                break;
            case MapPart.Presentation:
                document.RegionPresentation = resource;
                break;
        }
    }
}
