using System.Xml.Linq;

namespace WC2.ScenarioEditor;

public sealed record EditorBuffEntry(string Id, string Name, ARMY_CARD Kind, string Keywords);
/// <summary>One editor catalog for single-unit and bulk buff editing; no card execution dependencies.</summary>
 // 编辑器可选 buff 的目录
public static class EditorBuffCatalog
{
    private static readonly Lazy<EditorBuffEntry[]> entries = new(() =>
    {
        var xml = XDocument.Load(GetPath("ui/editor-buffs.xml"));
        var values = xml.Root.Elements("buff").Select(e =>
        {
            if (!Enum.TryParse<ARMY_CARD>((string)e.Attribute("kind"), true, out var kind) || !Enum.IsDefined(kind))
                throw new InvalidDataException("Unsupported editor buff kind");
            string id = (string)e.Attribute("id"), name = (string)e.Attribute("name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                throw new InvalidDataException("Editor buff requires id and name");
            return new EditorBuffEntry(id, name, kind, (string)e.Attribute("keywords") ?? "");
        }).ToArray();
        if (values
            .Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Length || values
            .Select(e => e.Kind).Distinct().Count() != values.Length)
            throw new InvalidDataException("Duplicate editor buff definition");
        return values;
    });
    // All：取得全部条目，首次访问时加载，之后缓存
    public static IReadOnlyList<EditorBuffEntry> All => entries.Value;

    // 按id寻找buff
    public static EditorBuffEntry Find(string id) => All.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
    // 取得 buff 的显示名称
    public static string Title(ARMY_CARD kind) => All.FirstOrDefault(e => e.Kind == kind)?.Name ?? kind.ToString();
    // Search(query)：按标识、名称、枚举名和关键词搜索
    public static IEnumerable<EditorBuffEntry> Search(string query) => All
        .Where(e => $"{e.Id} {e.Name} {e.Kind} {e.Keywords}".Contains(query?.Trim() ?? "", StringComparison.OrdinalIgnoreCase));
}
