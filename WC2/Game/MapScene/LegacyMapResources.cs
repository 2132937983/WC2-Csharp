using System.Xml;
using System.Xml.Linq;

namespace WC2;

/// <summary>Explicit legacy map file names. Built-in maps retain their numbered
/// conventions; imported maps never replace global asset paths or another map's files.</summary>
public sealed class LegacyMapResources
{
    public string AreaData { get; private init; }
    public string AreaMark { get; private init; }
    public string Adjacency { get; private init; }
    public string AreaTax { get; private init; }
    public string[] BackgroundTiles { get; private init; }
    public string[] ZoneAtlases { get; private set; }
    public IReadOnlySet<int> InactiveAreaIds { get; private set; } = new HashSet<int>();

    public static LegacyMapResources Load(string definition)
    {
        using var reader = XmlReader.Create(GetPath(definition), new() { DtdProcessing = DtdProcessing.Prohibit });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != "legacy-map")
            throw new InvalidDataException("旧版地图入口必须为 legacy-map");
        string directory = Path.GetDirectoryName(GetPath(definition));
        string Resolve(string file)
        {
            if (string.IsNullOrWhiteSpace(file))
                throw new InvalidDataException("旧版地图缺少文件引用");
            string path = Path.GetFullPath(Path.Combine(directory, file));
            if (!File.Exists(path))
                throw new FileNotFoundException("缺少旧版地图文件：" + file);
            return path;
        }

        return new()
        {
            AreaData = Resolve((string)root.Attribute("area-data")),
            AreaMark = Resolve((string)root.Attribute("area-mark")),
            Adjacency = Resolve((string)root.Attribute("adjacency")),
            AreaTax = Resolve((string)root.Attribute("area-tax")),
            BackgroundTiles = root.Element("backgrounds").Elements("file").Select(e => Resolve((string)e.Attribute("path"))).ToArray(),
            ZoneAtlases = root.Element("zones").Elements("file").Select(e => Resolve((string)e.Attribute("path"))).ToArray()
        };
    }

    /// <summary>A Playground session owns a small, stable descriptor while the
    /// installed map assets remain shared. Absolute references live in XML, never
    /// in the legacy save header's fixed-size file-name fields.</summary>
    public void SaveReferenceDescriptor(string path)
    {
        new XDocument(new XElement("legacy-map",
            new XAttribute("area-data", AreaData), new XAttribute("area-mark", AreaMark),
            new XAttribute("adjacency", Adjacency), new XAttribute("area-tax", AreaTax),
            new XElement("backgrounds", BackgroundTiles.Select(p => new XElement("file", new XAttribute("path", p)))),
            new XElement("zones", ZoneAtlases.Select(p => new XElement("file", new XAttribute("path", p))))))
            .Save(path);
    }

    /// <summary>Validate binary dimensions/IDs before any allocation or GPU upload.</summary>
    public int Validate()
    {
        using var data = new BinaryReader(File.OpenRead(AreaData));
        int count = data.ReadInt32();
        if (count is < 1 or > 65534 || data.BaseStream.Length != 4L + count * 44L)
            throw new InvalidDataException("地块坐标 BIN 的数量或长度无效");
        // Mods may retain the original slot count and clear unused records.
        // A slot is truly unused only when BOTH its rectangle is empty and it
        // never occurs in the picking bitmap. IDs and BIN lengths stay intact.
        var active = new HashSet<int>();
        for (int id = 0; id < count; id++)
        {
            data.BaseStream.Position = 4L + id * 44L + 8;
            int areaWidth = data.ReadInt32(), areaHeight = data.ReadInt32();
            if (areaWidth != 0 || areaHeight != 0)
                active.Add(id);
        }
        using var marks = new BinaryReader(File.OpenRead(AreaMark));
        int width = marks.ReadInt32(), height = marks.ReadInt32();
        if (width < 13 || height < 13 || (long)width * height > 64_000_000 || marks.BaseStream.Length != 8L + (long)width * height * 2)
            throw new InvalidDataException("拾取 RAW 的尺寸或长度无效");
        while (marks.BaseStream.Position < marks.BaseStream.Length)
        {
            ushort id = marks.ReadUInt16();
            if (id != 65535 && id >= count)
                throw new InvalidDataException("拾取 RAW 包含越界地块 ID");
            if (id != 65535)
                active.Add(id);
        }
        using var adjacency = new BinaryReader(File.OpenRead(Adjacency));
        int adjacencyRows = adjacency.ReadInt32();
        if (adjacencyRows < 0 || adjacencyRows > 65535 || adjacencyRows <= active.DefaultIfEmpty(-1).Max()
            || adjacency.BaseStream.Length != 4L + adjacencyRows * 68L)
            throw new InvalidDataException("邻接 BIN 缺少有效地块行或长度无效");
        for (int id = 0; id < adjacencyRows; id++)
        {
            int neighbors = adjacency.ReadInt32();
            if (!active.Contains(id))
            {
                adjacency.BaseStream.Position += 64;
                continue;
            }
            if (neighbors is < 0 or > 16)
                throw new InvalidDataException("旧版邻接数必须为 0–16");
            for (int i = 0; i < 16; i++)
            {
                int other = adjacency.ReadInt32();
                if (i < neighbors && (other < 0 || other >= count || other == id))
                    throw new InvalidDataException("邻接 BIN 包含无效地块 ID");
            }
        }
        int mapWidth = width * 8 / 100 * 100, mapHeight = height * 8 / 100 * 100;
        int tiles = ((mapWidth + 499) / 500) * ((mapHeight + 499) / 500);
        if (BackgroundTiles.Length != tiles)
            throw new InvalidDataException($"底图需要 {tiles} 张瓦片，按从左到右、从上到下排列");
        using var taxReader = XmlReader.Create(AreaTax, new() { DtdProcessing = DtdProcessing.Prohibit });
        var tax = XDocument.Load(taxReader).Root;
        if (tax?.Name != "areas" || tax.Elements().Select(e => (int?)e.Attribute("id") ?? -1).Order().SequenceEqual(Enumerable.Range(0, count)) != true)
            throw new InvalidDataException("地块类型与税收 XML 必须包含每一个地块 ID");
        if (ZoneAtlases.Length == 0)
            throw new InvalidDataException("缺少地块区域图集");
        var images = new HashSet<int>();
        var validAtlases = new List<string>();
        var missingTextures = new List<string>();
        foreach (string atlas in ZoneAtlases)
        {
            var xml = new TiXmlDocument(atlas);
            if (!xml.LoadFile())
                throw new InvalidDataException("无法读取区域图集：" + atlas);
            string texture = xml.FirstChildElement("Texture")?.Attribute("name");
            if (string.IsNullOrWhiteSpace(texture))
                throw new InvalidDataException("区域图集缺少 Texture");
            string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(atlas), texture));
            if (ecGraphics.ResolveTextureFile(path, out _) == null)
            {
                // Stale original atlas XML can coexist with replacement atlases.
                // Accept it only if the other files cover EVERY active region.
                missingTextures.Add(texture);
                continue;
            }
            validAtlases.Add(atlas);
            for (var image = xml.FirstChildElement("Images")?.FirstChildElement("Image"); image != null; image = image.NextSiblingElement("Image"))
            {
                string name = image.Attribute("name");
                if (!int.TryParse(Path.GetFileNameWithoutExtension(name), out int id) || id < 0 || id >= count || !images.Add(id))
                    throw new InvalidDataException("区域图集地块 ID 无效或重复：" + name);
                if (image.FloatAttribute("w") <= 0 || image.FloatAttribute("h") <= 0)
                    throw new InvalidDataException("区域图集矩形尺寸无效：" + name);
            }
        }
        var uncovered = active.Except(images).Order().ToArray();
        if (uncovered.Length > 0)
            throw new InvalidDataException($"区域图集缺少 {uncovered.Length} 个有效地块（例如 #{uncovered[0]}）"
                + (missingTextures.Count > 0 ? "；缺少图片：" + missingTextures[0] : ""));
        InactiveAreaIds = Enumerable.Range(0, count).Where(id => !active.Contains(id)).ToHashSet();
        ZoneAtlases = validAtlases.ToArray();
        return count;
    }
}
