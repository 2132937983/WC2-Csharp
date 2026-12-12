using System.IO.Compression;
using System.Xml.Linq;
using System.Text.Json.Nodes;

namespace WC2.ScenarioEditor;

/// <summary>Host file picker bridge; cancellation returns null.</summary>
/// 导出编辑的关卡
public static class ScenarioExport
{
    public static Func<string, byte[], Task<string>> PickDestination;
    public static byte[] Build(ScenarioDocument document, string name)
    {
        ScenarioDocument.ValidateSaveName(name);
        var xml = document.ExportXml();
        xml.Root.SetAttributeValue("areasenable", name + ".bin");
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            if (!string.IsNullOrEmpty(document.MapDefinition))
            {
                string path = document.Resolve(document.MapDefinition), assets = Path.GetFullPath(AssetsRoot) + Path.DirectorySeparatorChar;
                if (path.StartsWith(assets, StringComparison.OrdinalIgnoreCase))
                    xml.Root.SetAttributeValue("map-definition", "asset://" + Path.GetRelativePath(AssetsRoot, path).Replace('\\', '/'));
                else
                {
                    // User-created map combinations are descriptors, not copies of shared map art.
                    string entry = "maps/" + Path.GetFileName(path);
                    xml.Root.SetAttributeValue("map-definition", entry);
                    var descriptor = XDocument.Load(path);
                    string data = (string)descriptor.Root.Attribute("document");
                    if (data != null)
                    {
                        string dataPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), data));
                        string dataEntry = "maps/" + Path.GetFileName(dataPath);
                        descriptor.Root.SetAttributeValue("document", Path.GetFileName(dataPath));
                        var json = JsonNode.Parse(File.ReadAllText(dataPath));
                        int resourceIndex = 0;
                        void Rebase(JsonNode node)
                        {
                            if (node is JsonObject obj)
                            {
                                if (obj["uri"] is JsonValue uriNode && uriNode.TryGetValue<string>(out var uri))
                                {
                                    string resolved = uri.StartsWith("asset://", StringComparison.Ordinal)
                                        ? Path.GetFullPath(Path.Combine(AssetsRoot, uri[8..]))
                                        : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(dataPath), uri));
                                    if (resolved.StartsWith(assets, StringComparison.OrdinalIgnoreCase))
                                        obj["uri"] = "asset://" + Path.GetRelativePath(AssetsRoot, resolved).Replace('\\', '/');
                                    else
                                    {
                                        string file = "resources/" + (++resourceIndex) + "-" + Path.GetFileName(resolved);
                                        zip.CreateEntryFromFile(resolved, file);
                                        obj["uri"] = "../" + file;
                                    }
                                }

                                foreach (var child in obj.ToArray())
                                    if (child.Value is JsonObject or JsonArray)
                                        Rebase(child.Value);
                            }
                            else if (node is JsonArray list)
                                foreach (var child in list)
                                    if (child != null)
                                        Rebase(child);
                        }

                        Rebase(json);
                        using var stream = zip.CreateEntry(dataEntry).Open();
                        using var writer = new StreamWriter(stream);
                        writer.Write(json.ToJsonString());
                    }

                    using var mapStream = zip.CreateEntry(entry).Open();
                    descriptor.Save(mapStream);
                }
            }

            using (var stream = zip.CreateEntry(name + ".xml").Open())
                xml.Save(stream);
            using (var writer = new BinaryWriter(zip.CreateEntry(name + ".bin").Open()))
            {
                writer.Write(document.Enabled.Length);
                foreach (bool enabled in document.Enabled)
                    writer.Write((byte)(enabled ? 1 : 0));
            }
        }

        return output.ToArray();
    }
}
