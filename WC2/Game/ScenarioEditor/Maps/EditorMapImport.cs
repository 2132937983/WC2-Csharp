using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using WC2.MapRuntime;

namespace WC2.ScenarioEditor;

/// <summary>Imports reusable map assets, not scenario factions or armies. A package
/// becomes visible in the catalog only after all references and map data validate.</summary>
public static class EditorMapImport
{
    internal const long MaximumBytes = 2L * 1024 * 1024 * 1024;
    private const int MaximumFiles = 16384;
    private static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static Dictionary<string, byte[]> Templates() => new()
    {
        ["new-map.template.txt"] = File.ReadAllBytes(GetPath("maps/templates/new-map.template.txt")),
        ["legacy-map.template.txt"] = File.ReadAllBytes(GetPath("maps/templates/legacy-map.template.txt"))
    };

    /// <summary>Desktop: select the entrance TXT/JSON; copy only referenced siblings,
    /// including textures named by legacy atlas XML. Original files are never modified.</summary>
    public static EditorMapEntry ImportPath(string path)
    {
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return Import([new(Path.GetFileName(path), null) { OpenSource = () => File.OpenRead(path) }]);
        }
        string directory = Path.GetDirectoryName(Path.GetFullPath(path));
        var references = References(path).Append(Path.GetFullPath(path)).Distinct(StringComparer.OrdinalIgnoreCase);
        var files = new List<ScenarioInputFile>();
        foreach (string file in references)
        {
            files.Add(new(Path.GetRelativePath(directory, file).Replace('\\', '/'), null)
            {
                OpenSource = () => File.OpenRead(file)
            });
        }
        return Import(files.ToArray(), Path.GetFileName(path));
    }

    /// <summary>Index the authorized directory, then stream only the selected
    /// entrance and its dependencies. Unrelated files are never opened or copied.</summary>
    public static EditorMapEntry Import(ScenarioInputFile[] files, string entrance = null)
    {
        if (files == null || files.Length == 0)
            return null;
        string root = GetDocumentPath("maps/imports/" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        ScenarioInputFile[] expanded = null;
        try
        {
            expanded = entrance != null && files.Any(f => f.Name.Equals(entrance, StringComparison.OrdinalIgnoreCase))
                ? files : ExpandFiles(files);
            var available = new Dictionary<string, ScenarioInputFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in expanded)
                if (!available.TryAdd(Local(root, file.Name), file))
                    throw new InvalidDataException("地图包包含重复文件路径：" + file.Name);
            long total = 0;
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Materialize(string target)
            {
                if (written.Contains(target))
                    return;
                if (!available.TryGetValue(target, out var file))
                    throw new FileNotFoundException("缺少地图文件：" + Path.GetRelativePath(root, target));
                written.Add(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using var source = file.OpenRead();
                using var output = File.Create(target);
                var buffer = new byte[65536];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) != 0)
                {
                    total += read;
                    if (total > MaximumBytes)
                        throw new InvalidDataException("所选地图引用的资源超过 2 GiB");
                    output.Write(buffer, 0, read);
                }
            }

            string manifest;
            if (entrance != null)
                manifest = Required(root, entrance, Materialize);
            else
            {
                var manifests = available.Where(pair => IsEntranceExtension(pair.Key) && IsSourceManifest(pair.Value))
                    .Select(pair => pair.Key).ToArray();
                if (manifests.Length != 1)
                    throw new InvalidDataException("请选择要导入的 TXT（也兼容旧 JSON 入口）");
                manifest = manifests[0];
                Materialize(manifest);
            }
            // Resolves every reference, also rejecting absolute paths and traversal.
            _ = References(manifest, Materialize, available.Keys.ToArray()).ToArray();
            return Register(manifest, root);
        }
        catch
        {
            Directory.Delete(root, true);
            throw;
        }
        finally
        {
            ReleaseFiles(expanded);
        }
    }

    private static string ReadSourceText(ScenarioInputFile file)
    {
        using var input = file.OpenRead();
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (bytes.Length + read > 1024 * 1024)
                throw new InvalidDataException("地图入口配置不能超过 1 MiB");
            bytes.Write(buffer, 0, read);
        }
        bytes.Position = 0;
        using var reader = new StreamReader(bytes, Encoding.UTF8, true);
        return reader.ReadToEnd();
    }

    private static bool IsSourceManifest(ScenarioInputFile file)
    {
        try
        {
            using var json = ParseEntrance(file.Name, ReadSourceText(file));
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("format", out var format)
                && format.ValueKind == JsonValueKind.String && format.GetString() == "wc2-editor-map";
        }
        catch (JsonException) { return false; }
        catch (InvalidDataException) { return false; }
    }

    private static bool IsManifest(string path)
    {
        try
        {
            using var json = ParseEntrance(path, File.ReadAllText(path));
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("format", out var format)
                && format.ValueKind == JsonValueKind.String && format.GetString() == "wc2-editor-map";
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool IsEntranceExtension(string name) => Path.GetExtension(name).Equals(".txt", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(name).Equals(".json", StringComparison.OrdinalIgnoreCase);

    internal static JsonDocument ParseEntrance(string name, string text) => Path.GetExtension(name).Equals(".txt", StringComparison.OrdinalIgnoreCase)
        ? EditorMapText.Parse(text) : JsonDocument.Parse(text, Options);

    /// <summary>List TXT choices explicitly, including malformed ones so selecting
    /// a mistyped file produces its line-number error rather than hiding the file.</summary>
    public static string[] EntranceNames(ScenarioInputFile[] files) => files.Where(file =>
    {
        if (Path.GetExtension(file.Name).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!Path.GetExtension(file.Name).Equals(".json", StringComparison.OrdinalIgnoreCase))
            return false;
        return IsSourceManifest(file);
    }).Select(f => f.Name).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Index ZIP entries lazily. Large archives spool to disk once rather
    /// than allocating an array for every compressed and decompressed image.</summary>
    public static ScenarioInputFile[] ExpandFiles(ScenarioInputFile[] files)
    {
        var result = new List<ScenarioInputFile>();
        var leases = new List<MapArchiveSource>();
        void Add(ScenarioInputFile file)
        {
            _ = Local(GetDocumentPath("maps"), file.Name);
            if (result.Count >= MaximumFiles)
                throw new InvalidDataException("地图目录文件过多（上限 16384）");
            result.Add(file);
        }
        try
        {
            foreach (var file in files)
            {
                if (!file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    Add(file);
                    continue;
                }
                var archive = new MapArchiveSource(file, MaximumBytes);
                leases.Add(archive);
                int firstEntry = result.Count;
                foreach (var entry in archive.Entries.Where(e => e.Name.Length > 0))
                {
                    string name = entry.FullName;
                    Add(new(name, null) { OpenSource = () => archive.Open(name), SourceLease = archive });
                }
                if (result.Count == firstEntry)
                    archive.Dispose();
            }
            return result.ToArray();
        }
        catch
        {
            foreach (var lease in leases)
                lease.Dispose();
            throw;
        }
    }

    public static void ReleaseFiles(ScenarioInputFile[] files)
    {
        if (files == null)
            return;
        foreach (var lease in files.Select(f => f.SourceLease).OfType<IDisposable>().Distinct())
            lease.Dispose();
    }

    /// <summary>Package-relative paths only. This also protects ZIP extraction and
    /// prevents a manifest from borrowing unrelated files on the importing device.</summary>
    private static string Local(string directory, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains(':') || Path.IsPathRooted(name)
            || name.Replace('\\', '/').Split('/').Any(p => p is "" or "." or ".."))
            throw new InvalidDataException("地图文件引用必须为包内相对路径：" + name);
        string path = Path.GetFullPath(Path.Combine(directory, name));
        if (!path.StartsWith(Path.GetFullPath(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("地图文件引用越界");
        return path;
    }

    private static string Required(string directory, string name, Action<string> materialize = null)
    {
        string path = Local(directory, name);
        materialize?.Invoke(path);
        if (!File.Exists(path))
            throw new FileNotFoundException("缺少地图文件：" + name);
        return path;
    }

    private static XDocument Xml(string path)
    {
        using var reader = XmlReader.Create(path, new() { DtdProcessing = DtdProcessing.Prohibit, ConformanceLevel = ConformanceLevel.Document });
        return XDocument.Load(reader);
    }

    private static JsonDocument Read(string path)
    {
        var json = ParseEntrance(path, File.ReadAllText(path));
        var root = json.RootElement;
        if (root.GetProperty("format").GetString() != "wc2-editor-map" || root.GetProperty("version").GetInt32() != 1
            || string.IsNullOrWhiteSpace(root.GetProperty("id").GetString()) || string.IsNullOrWhiteSpace(root.GetProperty("name").GetString())
            || root.GetProperty("kind").GetString() is not ("legacy" or "document"))
        {
            json.Dispose();
            throw new InvalidDataException("地图入口格式、版本或名称无效");
        }
        return json;
    }

    private static string Switches(JsonElement root) => root.TryGetProperty("areasEnable", out var mask)
        && mask.ValueKind != JsonValueKind.Null ? mask.GetString() : null;

    private static string[] AtlasFiles(JsonElement legacy, string directory, Action<string> materialize = null,
        IReadOnlyList<string> available = null)
    {
        var result = new List<string>();
        foreach (var entry in legacy.GetProperty("zoneAtlases").EnumerateArray())
        {
            string pattern = entry.GetString();
            string path = Local(directory, pattern);
            string parent = Path.GetDirectoryName(path);
            if (available != null)
                foreach (string candidate in available.Where(p => Path.GetDirectoryName(p).Equals(parent, StringComparison.OrdinalIgnoreCase)
                    && System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(Path.GetFileName(path), Path.GetFileName(p), true)))
                    materialize(candidate);
            var matches = Directory.Exists(parent)
                ? Directory.GetFiles(parent, Path.GetFileName(path)).Order(StringComparer.OrdinalIgnoreCase).ToArray() : [];
            if (matches.Length == 0)
                throw new FileNotFoundException("缺少区域图集：" + pattern);
            result.AddRange(matches);
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] BackgroundFiles(JsonElement legacy, string directory, Action<string> materialize = null)
    {
        if (legacy.TryGetProperty("backgroundTiles", out var tiles))
            return tiles.EnumerateArray().Select(e => Required(directory, e.GetString(), materialize)).ToArray();
        string markPath = Required(directory, legacy.GetProperty("areaMark").GetString(), materialize);
        using var mark = new BinaryReader(File.OpenRead(markPath));
        int w = mark.ReadInt32(), h = mark.ReadInt32();
        if (w is < 13 or > 100000 || h is < 13 or > 100000)
            throw new InvalidDataException("拾取 RAW 尺寸无效");
        int count = checked(((w * 8 / 100 * 100 + 499) / 500) * ((h * 8 / 100 * 100 + 499) / 500));
        if (count > MaximumFiles)
            throw new InvalidDataException("底图瓦片过多");
        string pattern = legacy.GetProperty("backgroundPattern").GetString();
        if (!pattern.Contains("{index}", StringComparison.Ordinal))
            throw new InvalidDataException("底图命名模式需要包含 {index}");
        return Enumerable.Range(1, count).Select(i => Required(directory, pattern.Replace("{index}", i.ToString()), materialize)).ToArray();
    }

    private static IEnumerable<string> References(string manifest, Action<string> materialize = null, IReadOnlyList<string> available = null)
    {
        var availableFiles = available == null ? null : new HashSet<string>(available, StringComparer.OrdinalIgnoreCase);
        using var json = Read(manifest);
        var root = json.RootElement;
        string directory = Path.GetDirectoryName(manifest);
        if (Switches(root) is { } mask)
            yield return Required(directory, mask, materialize);
        if (root.GetProperty("kind").GetString() == "legacy")
        {
            var legacy = root.GetProperty("legacy");
            foreach (string key in new[] { "areaData", "areaMark", "adjacency", "areaTax" })
                yield return Required(directory, legacy.GetProperty(key).GetString(), materialize);
            foreach (string file in BackgroundFiles(legacy, directory, materialize))
                yield return file;
            foreach (string atlas in AtlasFiles(legacy, directory, materialize, available))
            {
                yield return atlas;
                foreach (string texture in AtlasTextures(atlas, materialize, availableFiles))
                    yield return texture;
            }
        }
        else
        {
            string document = Required(directory, root.GetProperty("document").GetString(), materialize);
            yield return document;
            // Standard board-package XML and map-document JSON are both accepted.
            // Check literal references before MapDocument's compatibility fallbacks.
            string mapDirectory = Path.GetDirectoryName(document);
            if (Path.GetExtension(document).Equals(".xml", StringComparison.OrdinalIgnoreCase))
            {
                var xml = Xml(document).Root;
                if (xml?.Name != "board-package")
                    throw new InvalidDataException("新版 document 请指向导出的 board-package XML 或 map-document JSON");
                foreach (var element in xml.Elements())
                    foreach (string key in new[] { "image", "geometry", "mesh", "file" })
                        if (element.Attribute(key) is { } reference)
                            yield return Required(mapDirectory, reference.Value, materialize);
            }
            else
            {
                using var data = JsonDocument.Parse(File.ReadAllText(document));
                foreach (var property in data.RootElement.EnumerateObject())
                    if (property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("uri", out var uri))
                        yield return Required(mapDirectory, uri.GetString(), materialize);
            }
        }
    }

    private static string[] AtlasTextures(string atlas, Action<string> materialize = null, IReadOnlySet<string> available = null)
    {
        // Legacy atlas XML contains two top-level elements (<Texture/><Images/>).
        // The game's parser supports that historical form; prohibit DTDs here too.
        var settings = new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit };
        using var reader = XmlReader.Create(atlas, settings);
        var files = new List<string>();
        int declarations = 0;
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.Element && reader.Name == "Texture")
            {
                declarations++;
                string name = reader.GetAttribute("name");
                string requested = Local(Path.GetDirectoryName(atlas), name);
                string actual = ecGraphics.ResolveTextureFile(requested, out _,
                    available == null ? File.Exists : available.Contains);
                if (actual == null)
                    continue; // Global legacy validation still requires coverage of every active ID.
                materialize?.Invoke(actual);
                files.Add(actual);
            }
        if (declarations != 1)
            throw new InvalidDataException("区域图集必须引用一张 Texture：" + Path.GetFileName(atlas));
        return files.ToArray();
    }

    private static EditorMapEntry Register(string manifest, string rootDirectory)
    {
        using var json = Read(manifest);
        var root = json.RootElement;
        string directory = Path.GetDirectoryName(manifest);
        bool legacy = root.GetProperty("kind").GetString() == "legacy";
        string wrapper = Path.Combine(rootDirectory, "_wc2-map.xml");
        string normalizedDocument = Path.Combine(rootDirectory, "_wc2-document.json");
        if (File.Exists(wrapper) || File.Exists(normalizedDocument) || File.Exists(Path.Combine(rootDirectory, "entry.xml")))
            throw new InvalidDataException("地图包使用了保留文件名 _wc2-map.xml、_wc2-document.json 或 entry.xml");
        XElement map;
        int count;
        if (legacy)
        {
            var source = root.GetProperty("legacy");
            map = new XElement("legacy-map");
            foreach (var (key, attribute) in new[] { ("areaData", "area-data"), ("areaMark", "area-mark"), ("adjacency", "adjacency"), ("areaTax", "area-tax") })
                map.SetAttributeValue(attribute, Path.GetRelativePath(rootDirectory, Required(directory, source.GetProperty(key).GetString())));
            map.Add(new XElement("backgrounds", BackgroundFiles(source, directory).Select(p => new XElement("file", new XAttribute("path", Path.GetRelativePath(rootDirectory, p))))));
            map.Add(new XElement("zones", AtlasFiles(source, directory).Select(p => new XElement("file", new XAttribute("path", Path.GetRelativePath(rootDirectory, p))))));
            new XDocument(map).Save(wrapper);
            var validated = LegacyMapResources.Load(wrapper);
            count = validated.Validate();
            // Publish only useful atlas references; do not carry stale original
            // XML into Playground descriptors or exported scenario references.
            map.Element("zones").ReplaceNodes(validated.ZoneAtlases.Select(p => new XElement("file",
                new XAttribute("path", Path.GetRelativePath(rootDirectory, p)))));
            new XDocument(map).Save(wrapper);
        }
        else
        {
            string path = Required(directory, root.GetProperty("document").GetString());
            var document = MapDocument.Load(path);
            var geometry = new MapGeometry(document);
            var mesh = new MapMesh(geometry);
            var links = document.Links == null ? null : new MapLinks(geometry, document.Links);
            _ = new MapAttributes(geometry, links);
            _ = new MapPresentation(geometry, mesh);
            if (document.LinkAttributes != null)
                EditorMapAssembly.ValidateLinkAttributes(geometry, links, document.LinkAttributes);
            float scale = root.TryGetProperty("sceneScale", out var value) ? value.GetSingle() : 1;
            if (!float.IsFinite(scale) || scale <= 0 || scale > 10000)
                throw new InvalidDataException("sceneScale 必须大于 0 且不超过 10000");
            document.Save(normalizedDocument);
            map = new XElement("map", new XAttribute("document", Path.GetFileName(normalizedDocument)),
                new XAttribute("scene-scale", scale.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            new XDocument(map).Save(wrapper);
            count = geometry.Regions.Length;
        }

        string switches = Switches(root) is { } mask ? Required(directory, mask) : "";
        if (switches != "")
        {
            using var reader = new BinaryReader(File.OpenRead(switches));
            if (reader.ReadInt32() != count || reader.BaseStream.Length != 4L + count)
                throw new InvalidDataException("地块开关 BIN 与地图数量不一致");
            while (reader.BaseStream.Position < reader.BaseStream.Length)
                if (reader.ReadByte() > 1)
                    throw new InvalidDataException("地块开关只能使用 0 或 1");
        }
        string id = "external-" + Path.GetFileName(rootDirectory);
        var entry = new EditorMapEntry(id, root.GetProperty("name").GetString(), legacy, 1, wrapper, count,
            root.GetProperty("id").GetString(), switches);
        // Publish last: a failed import never appears as a partly installed map.
        new XDocument(new XElement("map", new XAttribute("id", id), new XAttribute("name", entry.Name),
            new XAttribute("kind", legacy ? "legacy" : "layered"), new XAttribute("definition", "_wc2-map.xml"),
            new XAttribute("regions", count), new XAttribute("keywords", entry.Keywords),
            new XAttribute("areasenable", switches == "" ? "" : Path.GetRelativePath(rootDirectory, switches))))
            .Save(Path.Combine(rootDirectory, "entry.xml"));
        return entry;
    }
}
