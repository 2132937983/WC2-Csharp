using System.Xml.Linq;

namespace WC2.ScenarioEditor;

/// <summary>Disposable battle inputs live apart from editor files and normal campaign saves.
/// Keep input URIs short: the legacy save header has only 32 bytes for battle/BIN names.</summary>
// 试运行功能
public static class PlaygroundSession
{
    public static string Create(ScenarioDocument document)
    {
        // A playtest is a snapshot of authored state, not an exported map bundle.
        // The installed map already has a durable application-local directory.
        var xml = document.ExportXml();
        if (!string.IsNullOrEmpty(document.MapDefinition))
            xml.Root.SetAttributeValue("map-definition", document.Resolve(document.MapDefinition));
        xml.Root.SetAttributeValue("areasenable", "level.bin");
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true))
        {
            writer.Write(document.Enabled.Length);
            foreach (bool enabled in document.Enabled)
                writer.Write((byte)(enabled ? 1 : 0));
        }
        return Write(new()
        {
            ["level.xml"] = Encoding.UTF8.GetBytes(xml.ToString()),
            ["level.bin"] = bytes.ToArray()
        });
    }
    public static string Create(string source)
    {
        var xml = ScenarioDocument.Read(source);
        string Resolve(string value)
        {
            if (value.StartsWith("asset://") || value.StartsWith("user://") || Path.IsPathRooted(value))
                return GetPath(value);
            string local = Path.Combine(Path.GetDirectoryName(GetPath(source))!, value);
            return File.Exists(local) ? local : GetPath(value);
        }

        var files = new Dictionary<string, byte[]>();
        if ((string)xml.Root.Attribute("areasenable") is { Length: > 0 } mask)
        {
            files["level.bin"] = File.ReadAllBytes(Resolve(mask));
            xml.Root.SetAttributeValue("areasenable", "level.bin");
        }

        if ((string)xml.Root.Attribute("map-definition") is { Length: > 0 } map)
            xml.Root.SetAttributeValue("map-definition", Resolve(map));
        files["level.xml"] = System.Text.Encoding.UTF8.GetBytes(xml.ToString());
        return Write(files);
    }

    private static string Write(Dictionary<string, byte[]> files)
    {
        string relative = "pg/" + Guid.NewGuid().ToString("N")[..8], uri = "user://" + relative + "/";
        string folder = GetDocumentPath(relative);
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var (name, bytes) in files)
            {
                string path = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }

            string battle = Path.Combine(folder, "level.xml");
            var xml = XDocument.Load(battle);
            if (xml.Root?.Name != "battle")
                throw new InvalidDataException("请选择关卡 battle XML");
            var countries = xml.Root.Elements("list").Where(e => (string)e.Attribute("name") == "country").Elements("country").ToArray();
            // Respect authored player sides. AI-only inputs choose the first belligerent with land.
            var playable = countries
                .Where(c => BattleScenario.ParseAlliance((string)c.Attribute("alliance")) != (int)NEUTRAL && xml.Root.Elements("list")
                    .Where(e => (string)e.Attribute("name") == "area").Elements("area").Any(a => (string)a.Attribute("country") == (string)c.Attribute("id")))
                .ToArray();
            if (playable.Length == 0)
                throw new InvalidDataException("试运行需要至少一个拥有地块的非中立势力");
            if (!playable.Any(c => (string)c.Attribute("ai") == "0"))
                playable[0].SetAttributeValue("ai", "0");
            if (File.Exists(Path.Combine(folder, "level.bin")))
                xml.Root.SetAttributeValue("areasenable", uri + "level.bin");
            if ((string)xml.Root.Attribute("map-definition") is { Length: > 0 } map)
            {
                string path = map.StartsWith("asset://") || map.StartsWith("user://") || Path.IsPathRooted(map) ? GetPath(map) : Path.Combine(folder, map);
                // The map geometry remains shared; only its small descriptor is rebased into the session.
                XDocument descriptor = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)
                    ? new(new XElement("map", new XAttribute("document", Path.GetFullPath(path))))
                    : XDocument.Load(path);
                if (descriptor.Root.Name == "legacy-map")
                {
                    var resources = LegacyMapResources.Load(path);
                    resources.Validate();
                    resources.SaveReferenceDescriptor(Path.Combine(folder, "map.xml"));
                }
                else
                {
                    string data = descriptor.Root.Name == "map" ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, (string)descriptor.Root.Attribute("document"))) : path;
                    MapRuntime.MapDocument.Load(data).Save(Path.Combine(folder, "map.json"));
                    if (descriptor.Root.Name != "map")
                        descriptor = new(new XElement("map", new XAttribute("scene-scale", (string)descriptor.Root.Attribute("scene-scale") ?? "1")));
                    if (descriptor.Root.Attribute("links") is { } links)
                        links.Value = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, links.Value));
                    descriptor.Root.SetAttributeValue("document", "map.json");
                    descriptor.Save(Path.Combine(folder, "map.xml"));
                }
                xml.Root.SetAttributeValue("map-definition", uri + "map.xml");
            }

            xml.Save(battle);
            return uri + "level.xml";
        }
        catch
        {
            Directory.Delete(folder, true);
            throw;
        }
    }
}
