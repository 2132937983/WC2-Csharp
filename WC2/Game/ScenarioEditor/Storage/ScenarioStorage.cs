using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace WC2.ScenarioEditor;

public sealed record ScenarioInputFile(string Name, byte[] Bytes)
{
    // Large map folders supply deferred streams instead of retaining every image
    // in managed memory. Scenario XML/BIN pickers can still use the byte payload.
    public Func<Stream> OpenSource { get; init; }
    public IDisposable SourceLease { get; init; }
    public Stream OpenRead() => OpenSource?.Invoke() ?? new MemoryStream(Bytes, false);
}
public sealed record ScenarioLibraryEntry(string Path, string Title);
/// <summary>Shared storage commands; mobile hosts grant access using the system picker.</summary>
public static class ScenarioStorage
{
    public static Func<Task<string>> ChooseFolder;
    public static Func<IReadOnlyDictionary<string, byte[]>, Task<string>> WriteFolder;
    public static Func<Task<ScenarioInputFile[]>> ChooseFiles;
    public static Func<Task<ScenarioInputFile[]>> ChooseMapFolder;
    public static Func<IReadOnlyDictionary<string, byte[]>, Task<string>> WriteMapTemplates;
    public static string FolderLabel;

    /// <summary>Desktop XML selection uses its neighboring mask automatically;
    /// selecting a BIN locates the battle XML that explicitly references it.</summary>
    public static string ResolveExternalScenario(string path)
    {
        path = Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase))
            return path;
        var matches = new List<string>();
        foreach (string xml in Directory.EnumerateFiles(Path.GetDirectoryName(path), "*.xml"))
        {
            try
            {
                using var reader = XmlReader.Create(xml, new() { DtdProcessing = DtdProcessing.Prohibit });
                reader.MoveToContent();
                string mask = reader.GetAttribute("areasenable");
                if (reader.Name == "battle" && !string.IsNullOrEmpty(mask)
                    && Path.GetFileName(mask).Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
                    matches.Add(xml);
            }
            catch (XmlException) { }
        }
        if (matches.Count != 1)
            throw new InvalidDataException(matches.Count == 0
                ? "找不到引用此 BIN 的关卡 XML，请选择关卡 XML 或完整 ZIP。"
                : "多个关卡引用此 BIN，请直接选择要编辑的 XML。");
        return matches[0];
    }
    public static ScenarioLibraryEntry[] List(bool assets, string search)
    {
        string root = assets ? AssetsRoot : DocumentFilePath;
        if (!Directory.Exists(root))
            return [];
        var result = new List<ScenarioLibraryEntry>();
        foreach (string path in Directory.EnumerateFiles(root, "*.xml", SearchOption.AllDirectories))
        {
            string title = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!assets && (title.StartsWith("pg/") || title.StartsWith("playground/")))
                continue;
            if (!title.Contains(search ?? "", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                using var reader = XmlReader.Create(path, new()
                {
                    DtdProcessing = DtdProcessing.Prohibit
                });
                reader.MoveToContent();
                if (reader.Name == "battle")
                    result.Add(new(path, title));
            }
            catch (XmlException)
            {
            }
        }

        return result.OrderBy(e => e.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static Dictionary<string, byte[]> SaveFiles(ScenarioDocument document, string name)
    {
        using var archive = new ZipArchive(new MemoryStream(ScenarioExport.Build(document, name)));
        return archive.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var input = e.Open();
            using var output = new MemoryStream();
            input.CopyTo(output);
            return output.ToArray();
        });
    }

    public static string Import(ScenarioInputFile[] files)
    {
        if (files == null || files.Length == 0)
            return null;
        string root = Path.GetFullPath(GetDocumentPath("imported/" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        try
        {
            long total = 0;
            int count = 0;
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Write(string name, Stream input, long length)
            {
                string normalized = name.Replace('\\', '/');
                if (normalized.Split('/').Any(s => s is ".." or "" or ".") || Path.IsPathRooted(normalized) || normalized.Contains(':'))
                    throw new InvalidDataException("导入文件路径无效");
                if (++count > 512 || (total += length) > 256L * 1024 * 1024)
                    throw new InvalidDataException("导入内容过大");
                string path = Path.GetFullPath(Path.Combine(root, normalized));
                if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !paths.Add(path))
                    throw new InvalidDataException("导入文件路径重复或越界");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using var output = File.Create(path);
                input.CopyTo(output);
            }

            foreach (var file in files)
            {
                using var input = new MemoryStream(file.Bytes);
                if (file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    using var archive = new ZipArchive(input);
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.Name == "")
                            continue;
                        using var stream = entry.Open();
                        Write(entry.FullName, stream, entry.Length);
                    }
                }
                else
                    Write(Path.GetFileName(file.Name), input, file.Bytes.Length);
            }

            var scenarios = ListImported(root);
            if (scenarios.Length != 1)
                throw new InvalidDataException("请选择一个关卡 XML 及配套 BIN，或只包含一个关卡的 ZIP");
            string scenario = scenarios[0];
            var xml = ScenarioDocument.Read(scenario);
            string mask = (string)xml.Root.Attribute("areasenable");
            if (!string.IsNullOrEmpty(mask))
            {
                string local = Path.Combine(Path.GetDirectoryName(scenario), Path.GetFileName(mask));
                if (File.Exists(local))
                {
                    xml.Root.SetAttributeValue("areasenable", Path.GetFileName(local));
                    xml.Save(scenario);
                }
                else if (mask.StartsWith("user://") || !File.Exists(ResolveImported(scenario, mask)))
                    throw new InvalidDataException("缺少地块开关 BIN；请同时选中 XML 和 BIN，或导入完整 ZIP");
            }

            return scenario;
        }
        catch
        {
            Directory.Delete(root, true);
            throw;
        }
    }

    private static string ResolveImported(string source, string value)
    {
        if (value.StartsWith("asset://") || value.StartsWith("user://"))
            return GetPath(value);
        string local = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source), value));
        return File.Exists(local) ? local : GetPath(value);
    }

    private static string[] ListImported(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
        .Where(path => Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        .Where(path =>
    {
        using var reader = XmlReader.Create(path, new()
        {
            DtdProcessing = DtdProcessing.Prohibit
        });
        reader.MoveToContent();
        return reader.Name == "battle";
    }).ToArray();
}
