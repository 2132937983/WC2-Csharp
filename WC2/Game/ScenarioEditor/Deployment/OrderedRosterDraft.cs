namespace WC2.ScenarioEditor;

/// <summary>Search never changes selection. Selected entries form a unique ordered prefix;
/// remaining entries keep the caller's default order. The draft is applied explicitly.</summary>
/// 这个类简单来说支持多选排序，从而快捷地排序势力顺序和放兵时的国家顺序
internal sealed class OrderedRosterDraft
{
    internal sealed record Entry(string Id, string Label, string Search, string UnitType = "", string ArmyType = "");
    public Entry[] Entries
    {
        get;
    }

    // 按照点击先后排序的id列表
    public List<string> Selected { get; } = [];

    public OrderedRosterDraft(IEnumerable<Entry> entries, IEnumerable<string> selected)
    {
        Entries = entries.DistinctBy(e => e.Id).ToArray();
        Selected.AddRange(selected.Where(id => Entries.Any(e => e.Id == id)).Distinct());
    }

    // 通过这个操作改变位序
    public void Toggle(string id)
    {
        if (!Entries.Any(e => e.Id == id))
            return;
        if (!Selected.Remove(id))
            Selected.Add(id);
    }

    public Entry[] Search(string query, bool selectedOnly, string unitType = "", string armyType = "") => (selectedOnly ? Selected
        .Select(id => Entries.First(e => e.Id == id)) : Entries)
        .Where(e => selectedOnly || (unitType == "" || e.UnitType == unitType) && (armyType == "" || e.ArmyType == armyType))
        .Where(e => (e.Label + " " + e.Search).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
        .ToArray();
    public string[] Complete() => Selected.Concat(Entries.Select(e => e.Id).Except(Selected)).ToArray();
}
