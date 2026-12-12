using Myra.Graphics2D.UI;
using WC2.MyraXml;
using Button = Myra.Graphics2D.UI.Button;

namespace WC2.ScenarioEditor;

/// <summary>Shared transactional ordered multi-selection for units and factions.</summary>
/// 和多选选择排序相关
internal sealed class ScenarioOrderedSelectionUI
{
    private readonly Widget root;
    private OrderedRosterDraft draft;
    private OrderedRosterDraft.Entry[] matches = [];
    private Action<string[]> apply;
    private string query = "", title = "", unitType = "", armyType = "", filterPicker = "", savedQuery = "";
    private bool selectedOnly;
    private int page, size = 15, width = -1;
    internal bool Open => draft != null;
    internal string Selection => string.Join(",", draft?.Selected ?? []);
    internal string Filter => unitType + "/" + armyType;
    private bool HasCategories => draft?.Entries.Any(e => e.UnitType != "") == true;

    private T Find<T>(string id)
        where T : Widget => ScenarioWidgets.Find<T>(root, id);
    internal ScenarioOrderedSelectionUI(Widget root, Action<Action> enqueue, Action<string, string, string, Action<string>> input)
    {
        this.root = root;
        void Bind(string id, Action action) => Find<Button>(id).Click += (_, _) => enqueue(() =>
        {
            GUIButton.PlayClickSound?.Invoke();
            action();
            Refresh();
        });
        Bind("rosterSearch", () => input("rosterSearch", "搜索名单（保留已选项）", query, Search));
        Bind("rosterSearchClear", () => Search(""));
        Bind("rosterSelected", () =>
        {
            selectedOnly = !selectedOnly;
            if (selectedOnly)
                query = "";
            page = 0;
        });
        Bind("rosterClear", () =>
        {
            draft.Selected.Clear();
            page = 0;
        });
        Bind("rosterPrevious", () => page--);
        Bind("rosterNext", () => page++);
        Bind("rosterCancel", Back);
        Bind("rosterUnitType", () => PickFilter("UnitType"));
        Bind("rosterArmyType", () => PickFilter("ArmyType"));
        Bind("rosterApply", () =>
        {
            var callback = apply;
            var selected = draft.Selected.ToArray();
            Cancel();
            callback(selected);
        });
        for (int i = 0; i < ScenarioConfigurationLayout.Slots; i++)
        {
            int slot = i;
            Bind("rosterRow" + i, () =>
            {
                int index = page * size + slot;
                if (index >= matches.Length)
                    return;
                if (filterPicker == "")
                    draft.Toggle(matches[index].Id);
                else
                {
                    if (filterPicker == "UnitType")
                    {
                        unitType = matches[index].Id;
                        armyType = "";
                    }
                    else
                        armyType = matches[index].Id;
                    filterPicker = "";
                    query = savedQuery;
                    selectedOnly = false;
                    page = 0;
                }
            });
        }
    }

    internal void Begin(string title, IEnumerable<OrderedRosterDraft.Entry> entries, IEnumerable<string> selected, Action<string[]> apply)
    {
        this.title = title;
        draft = new(entries, selected);
        this.apply = apply;
        query = unitType = armyType = filterPicker = savedQuery = "";
        selectedOnly = false;
        page = 0;
        Refresh();
    }

    private void PickFilter(string kind)
    {
        if (filterPicker == "")
            savedQuery = query;
        filterPicker = kind;
        query = "";
        page = 0;
    }

    internal void Back()
    {
        if (filterPicker != "")
        {
            filterPicker = "";
            query = savedQuery;
            page = 0;
            Refresh();
        }
        else
            Cancel();
    }

    internal void Cancel()
    {
        draft = null;
        apply = null;
        Find<Panel>("orderedRoster").Visible = false;
    }

    internal void Search(string value)
    {
        query = value;
        page = 0;
        Refresh();
    }

    private void Caption(string id, string text)
    {
        var button = Find<RoutedLegacyButton>(id);
        button.Original.TextSize = 11 * ScenarioConfigurationLayout.Unit;
        button.Original.SetText(text);
        while (text.Length > 1
            && button.Original.text.GetStringWidth(0, true) * button.Original.TextRenderScale > (button.Width ?? 120) - 8 * ScenarioConfigurationLayout.Unit)
        {
            text = text[..^1];
            button.Original.SetText(text + "…");
        }
    }

    internal void Refresh()
    {
        Find<Panel>("orderedRoster").Visible = Open;
        if (!Open)
            return;
        string Category(string key) => ScenarioDeploymentUI.Category(key);
        if (filterPicker == "")
            matches = draft.Search(query, selectedOnly, unitType, armyType);
        else
        {
            var categories = filterPicker == "UnitType" ? draft.Entries
                .Select(e => e.UnitType).Distinct()
                .OrderBy(n => n == "navy" ? 1 : 0)
                .ThenBy(n => n) : draft.Entries
                .Where(e => unitType == "" || e.UnitType == unitType)
                .Select(e => e.ArmyType).Distinct()
                .OrderBy(DeploymentPreferences.SecondaryOrder)
                .ThenBy(n => n);
            matches = new[]
            {
                ""
            }
                .Concat(categories)
                .Where(n => (n + " " + Category(n)).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
                .Select(n => new OrderedRosterDraft.Entry(n, Category(n), n))
                .ToArray();
        }

        int pages = Math.Max(1, (matches.Length + size - 1) / size);
        page = Math.Clamp(page, 0, pages - 1);
        Find<LegacyCaption>("rosterTitle").Text = title + (filterPicker == "" ? " · 按勾选先后编号" : filterPicker == "UnitType" ? " · 选择一级分类" : " · 选择二级分类");
        Caption("rosterSearch", query == "" ? "搜索名称或 ID…" : query);
        Caption("rosterSelected", selectedOnly ? "显示全部" : "已选名单（" + draft.Selected.Count + "）");
        Caption("rosterCancel", filterPicker == "" ? "取消" : "返回名单");
        Caption("rosterUnitType", "一级：" + Category(unitType));
        Caption("rosterArmyType", "二级：" + Category(armyType));
        Find<Button>("rosterUnitType").Visible = Find<Button>("rosterArmyType").Visible = HasCategories;
        foreach (string id in new[]
        {
            "rosterSelected",
            "rosterClear",
            "rosterApply"
        }

        )
            Find<Button>(id).Enabled = filterPicker == "";
        for (int i = 0; i < ScenarioConfigurationLayout.Slots; i++)
        {
            int index = page * size + i;
            var row = Find<RoutedLegacyButton>("rosterRow" + i);
            row.Visible = i < size && index < matches.Length;
            if (!row.Visible)
                continue;
            var entry = matches[index];
            int rank = draft.Selected.IndexOf(entry.Id);
            Caption(row.Id, (filterPicker != "" ? "" : rank < 0 ? "+ " : $"[{rank + 1}] ") + entry.Label);
            row.Original.greyValue = filterPicker != "" || rank >= 0 ? 1 : .65f;
        }

        Find<LegacyCaption>("rosterPage").Text = $"{page + 1}/{pages} · 已选 {draft.Selected.Count} · 未选项接在末尾";
        Find<Button>("rosterPrevious").Enabled = page > 0;
        Find<Button>("rosterNext").Enabled = page + 1 < pages;
    }

    internal void Layout(int w, int h)
    {
        void P(string id, int x, int y, int width, int height) => ScenarioConfigurationLayout.Place(root, id, x, y, width, height);
        P("orderedRoster", 20, 52, w, h);
        P("rosterTitle", 0, 0, w, 18);
        P("rosterSearch", 0, 24, w - 36, 22);
        P("rosterSearchClear", w - 30, 24, 30, 22);
        P("rosterSelected", 0, 52, 150, 22);
        P("rosterClear", 158, 52, 90, 22);
        P("rosterApply", w - 176, 52, 84, 22);
        P("rosterCancel", w - 84, 52, 84, 22);
        P("rosterUnitType", 0, 80, w / 2 - 4, 22);
        P("rosterArmyType", w / 2 + 4, 80, w / 2 - 4, 22);
        int count = ScenarioConfigurationLayout.Grid(root, "rosterRow", w, h, HasCategories ? 110 : 82, 24);
        ScenarioConfigurationLayout.Pager(root, "rosterPrevious", "rosterPage", "rosterNext", w, h);
        if (size != count || width != w)
        {
            size = count;
            width = w;
            Refresh();
        }
    }
}
