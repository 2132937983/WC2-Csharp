using System.Xml.Linq;

namespace WC2.ScenarioEditor;

/// <summary>Map assets, independent of any scenario's factions, switches or armies.</summary>
public sealed record EditorMapEntry(string Id, string Name, bool Legacy, int MapId, string Definition, int Regions, string Keywords, string Switches = "");
public sealed class EditorMapCatalog
{
    public IReadOnlyList<EditorMapEntry> Entries
    {
        get; private set;
    }

    public EditorMapCatalog()
    {
        Reload();
    }

    public void Reload()
    {
        Entries = ScenarioDocument.Read("maps/catalog.xml").Root.Elements("map")
            .Select(e => new EditorMapEntry(
                (string)e.Attribute("id"),
                (string)e.Attribute("name"),
                (string)e.Attribute("kind") == "legacy",
                (int?)e.Attribute("map") ?? 1,
                (string)e.Attribute("definition") ?? "",
                (int?)e.Attribute("regions") ?? 0,
                (string)e.Attribute("keywords") ?? "",
                (string)e.Attribute("areasenable") ?? ""
            ))
            .ToArray();
        string imports = GetDocumentPath("maps/imports");
        if (Directory.Exists(imports))
        {
            var external = Directory.GetDirectories(imports).Select(d => Path.Combine(d, "entry.xml"))
                .Where(File.Exists).Select(path =>
            {
                var e = ScenarioDocument.Read(path).Root;
                string directory = Path.GetDirectoryName(path);
                string switches = (string)e.Attribute("areasenable") ?? "";
                return new EditorMapEntry((string)e.Attribute("id"), (string)e.Attribute("name"),
                    (string)e.Attribute("kind") == "legacy", 1,
                    Path.Combine(directory, (string)e.Attribute("definition")), (int)e.Attribute("regions"),
                    (string)e.Attribute("keywords") ?? "", switches == "" ? "" : Path.Combine(directory, switches));
            });
            Entries = Entries.Concat(external).ToArray();
        }
        if (Entries.Any(e => string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.Name) || !e.Legacy && string.IsNullOrWhiteSpace(e.Definition)) || Entries
            .Select(e => e.Id).Distinct().Count() != Entries.Count)
            throw new InvalidDataException("地图目录包含无效或重复条目");
    }

    // 按条件搜索地图条目
    public EditorMapEntry[] Search(bool legacy, string query) => Entries
        .Where(e => e.Legacy == legacy && (e.Name + " " + e.Id + " " + e.Keywords).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
        .ToArray();
}
