using System.Globalization;
using System.Xml.Linq;
using Microsoft.Xna.Framework;
using Myra.Graphics2D.UI;
using WC2.MyraXml;
using Button = Myra.Graphics2D.UI.Button;

namespace WC2.ScenarioEditor;

/// <summary>Faction list, transactional draft form, definition pickers and color editing.</summary>
/// 势力相关的面板UI
internal sealed class ScenarioFactionUI
{
    private readonly CEditState state;
    private readonly Widget root;
    private readonly Action<Action> enqueue;
    private readonly Action<string, string, string, Action<string>> beginInput;
    private FactionCatalog catalog;
    private ScenarioDocument rosterDocument;
    private string[] rosterPrefix = [];
    private readonly Dictionary<string, string> fields = new();
    private string originalId, pickerKind = "", pickerQuery = "";
    private int page, pickerPage, formPage;
    private int listSize = 15, pickerSize = 15, layoutWidth = -1;
    private string[] options = [];
    internal bool Editing
    {
        get; private set;
    }
    internal bool Picking => pickerKind != "";
    internal string Mode => Picking ? pickerKind : Editing ? "Form" : "List";
    internal IReadOnlyDictionary<string, string> Fields => fields;
    internal int OptionCount => options.Length;

    private static readonly Dictionary<string, string> inputs = new()
    {
        ["factionId"] = "id",
        ["factionMoney"] = "money",
        ["factionIndustry"] = "industry",
        ["factionTax"] = "taxfactor",
        ["factionTech"] = "techlevel",
        ["factionAlliance"] = "alliance",
        ["factionR"] = "r",
        ["factionG"] = "g",
        ["factionB"] = "b",
        ["factionA"] = "a",
        ["factionHex"] = "hex"
    };
    private T Find<T>(string id)
        where T : Widget => ScenarioWidgets.Find<T>(root, id) ?? throw new InvalidDataException("势力界面缺少 " + id);
    public ScenarioFactionUI(CEditState state, Widget root, Action<Action> enqueue, Action<string, string, string, Action<string>> beginInput)
    {
        this.state = state;
        this.root = root;
        this.enqueue = enqueue;
        this.beginInput = beginInput;
        Bind("factionAdd", () => Begin(null));
        Bind("factionEdit", () => Begin(state.SelectedCountry));
        Bind("factionDelete", () =>
        {
            string id = state.SelectedCountry;
            if (state.Document.Runtime.Country(id) == null)
                return;
            state.UI.ConfirmDiscard(() =>
            {
                state.DeleteFaction(id);
                rosterPrefix = rosterPrefix.Where(selected => selected != id).ToArray();
                Refresh();
            }, $"确定删除势力 {id}？\n该势力驻军将清除，地块改为无主；建筑和地块开关保留。可撤销。", true);
        });
        Bind("factionCompose", () =>
        {
            if (rosterDocument != state.Document)
            {
                rosterDocument = state.Document;
                rosterPrefix = [];
            }

            state.UI.OpenRoster("势力顺序", state.Document.Runtime.Countries
                .Select(c => new OrderedRosterDraft.Entry(c.id, $"{c.id} / {c.name}", c.id + " " + c.name)), rosterPrefix, selected =>
            {
                state.Change(() => state.Document.ReorderFactions(selected), "已按多选序号调整势力顺序。");
                rosterPrefix = selected;
                page = 0;
                Refresh();
            });
        });
        Bind("factionUp", () => Move(-1));
        Bind("factionDown", () => Move(1));
        Bind("factionFork", () =>
        {
            state.ForkFaction();
            int index = state.Document.Runtime.Countries.FindIndex(c => c.id == state.SelectedCountry);
            if (index >= 0)
                page = index / listSize;
            Refresh();
        });
        Bind("factionPrevious", () =>
        {
            page--;
            Refresh();
        });
        Bind("factionNext", () =>
        {
            page++;
            Refresh();
        });
        for (int i = 0; i < ScenarioConfigurationLayout.Slots; i++)
        {
            int row = i;
            Bind("factionRow" + i, () => Select(row));
        }

        for (int i = 0; i < ScenarioConfigurationLayout.Slots; i++)
        {
            int row = i;
            Bind("factionPickRow" + i, () => Pick(row));
        }

        Bind("factionBasicTab", () => SetPage(0));
        Bind("factionEconomyTab", () => SetPage(1));
        Bind("factionColorTab", () => SetPage(2));
        foreach (var pair in inputs)
        {
            string id = pair.Key, key = pair.Value;
            Bind(id, () => beginInput(id, FieldTitle(key), fields[key], s => SetField(key, s)));
        }

        Bind("factionName", () => OpenPicker("name"));
        Bind("factionCommander", () => OpenPicker("commander"));
        Bind("factionAI", () => SetField("ai", "1"));
        Bind("factionPlayer", () => SetField("ai", "0"));
        Bind("defeatArmy", () => SetField("defeated", "army"));
        Bind("defeatCore", () => SetField("defeated", "core"));
        Bind("defeatLand", () => SetField("defeated", "land"));
        Bind("techMinus", () => Step("techlevel", -1, 1, 5));
        Bind("techPlus", () => Step("techlevel", 1, 1, 5));
        Bind("allianceMinus", () => StepAlliance(-1));
        Bind("alliancePlus", () => StepAlliance(1));
        Bind("factionApply", () => Apply());
        Bind("factionCancel", Cancel);
        Bind("factionSearch", () => beginInput("factionSearch", "搜索旗帜或将领", pickerQuery, s =>
        {
            pickerQuery = s;
            pickerPage = 0;
            RefreshPicker();
        }));
        Bind("factionPickPrevious", () =>
        {
            pickerPage--;
            RefreshPicker();
        });
        Bind("factionPickNext", () =>
        {
            pickerPage++;
            RefreshPicker();
        });
        Bind("factionPickBack", () =>
        {
            pickerKind = "";
            Refresh();
        });
        Find<LegacyFactionColorPicker>("factionColorPicker").ColorChanged += color =>
        {
            SetColorFields(color);
            RefreshForm(false);
        };
    }

    private void Bind(string id, Action action) => Find<Button>(id).Click += (_, _) => enqueue(() =>
    {
        GUIButton.PlayClickSound?.Invoke();
        action();
    });
    private static string FieldTitle(string key) => key switch
    {
        "id" => "势力 ID",
        "money" => "基础经济",
        "industry" => "基础工业",
        "taxfactor" => "税收倍率",
        "techlevel" => "科技等级 1–5",
        "alliance" => "阵营 a–z",
        "hex" => "HEX · RRGGBB 或 RRGGBBAA",
        _ => key.ToUpperInvariant() + " · 0–255"
    };
    private void EnsureCatalog() => catalog ??= new FactionCatalog(g_GameRes.imageFlag.Where(p => p.Value != null).Select(p => p.Key));
    private void Caption(string id, string text)
    {
        var control = Find<RoutedLegacyButton>(id);
        var button = control.Original;
        button.SetText(text);
        float available = Math.Max(0, (control.Width ?? 178) - 12 * (ecGraphics.Instance().widthMode == 3 ? 2 : 1));
        if (button.text == null)
            return;
        while (text.Length > 0 && button.text.GetStringWidth(0, true) * button.TextRenderScale > available)
        {
            text = text[..^1];
            button.SetText(text + "...");
        }
    }

    private void Active(string id, bool active) => Find<RoutedLegacyButton>(id).Original.greyValue = active ? 1 : .55f;
    public void Refresh()
    {
        if (state.Document == null)
            return;
        EnsureCatalog();
        Find<Panel>("factionList").Visible = !Editing && !Picking;
        Find<Panel>("factionForm").Visible = Editing && !Picking;
        Find<Panel>("factionPicker").Visible = Picking;
        if (Picking)
        {
            RefreshPicker();
            return;
        }

        if (Editing)
        {
            RefreshForm();
            return;
        }

        var countries = state.Document.Countries.ToArray();
        int pages = Math.Max(1, (countries.Length + listSize - 1) / listSize);
        page = Math.Clamp(page, 0, pages - 1);
        for (int i = 0; i < ScenarioConfigurationLayout.Slots; i++)
        {
            var button = Find<RoutedLegacyButton>("factionRow" + i);
            int index = page * listSize + i;
            button.Visible = i < listSize && index < countries.Length;
            if (!button.Visible)
                continue;
            string id = (string)countries[index].Attribute("id"), name = (string)countries[index].Attribute("name");
            Caption("factionRow" + i, $"id=\"{id}\" name=\"{name}\"");
            Active("factionRow" + i, id == state.SelectedCountry);
        }

        Find<LegacyCaption>("factionCurrent").Text = "当前：" + (state.SelectedCountry.Length > 10 ? state.SelectedCountry[..10] + "…" : state.SelectedCountry);
        Find<LegacyCaption>("factionPage").Text = $"{page + 1} / {pages} · {countries.Length} 势力";
        Find<Button>("factionPrevious").Enabled = page > 0;
        Find<Button>("factionNext").Enabled = page + 1 < pages;
        Find<Button>("factionEdit").Enabled = state.Document.Country(state.SelectedCountry) != null;
        Find<Button>("factionDelete").Enabled = state.Document.Country(state.SelectedCountry) != null;
        Find<Button>("factionFork").Enabled = state.Document.Country(state.SelectedCountry) != null;
        int selected = Array.FindIndex(countries, c => (string)c.Attribute("id") == state.SelectedCountry);
        Find<Button>("factionUp").Enabled = selected > 0;
        Find<Button>("factionDown").Enabled = selected >= 0 && selected < countries.Length - 1;
    }

    private void Move(int direction)
    {
        state.MoveFaction(direction);
        int selected = state.Document.Countries.Select(c => (string)c.Attribute("id")).ToList().IndexOf(state.SelectedCountry);
        if (selected >= 0)
            page = selected / listSize;
        Refresh();
    }

    private void Select(int row)
    {
        var country = state.Document.Countries.ElementAtOrDefault(page * listSize + row);
        if (country == null)
            return;
        state.SelectFaction((string)country.Attribute("id"));
        Refresh();
    }

    private void Begin(string id)
    {
        EnsureCatalog();
        var country = id == null ? null : state.Document.Country(id);
        if (id != null && country == null)
            return;
        originalId = id;
        fields.Clear();
        string flag = country == null ? (state.Document.Country(state.SelectedCountry)?.Attribute("name")?.Value ?? "de") : "de";
        if (!catalog.Flags.Contains(flag))
            flag = catalog.Flags.First();
        string nextId = flag + "1";
        int suffix = 1;
        while (state.Document.Country(nextId) != null)
            nextId = flag + (++suffix);
        var defaults = new Dictionary<string, string>
        {
            ["id"] = nextId,
            ["name"] = flag,
            ["commander"] = catalog.Commanders.FirstOrDefault(c => c.Country == flag)?.Name ?? "",
            ["ai"] = "1",
            ["defeated"] = "land",
            ["taxfactor"] = "1.000000",
            ["money"] = "300",
            ["industry"] = "100",
            ["techlevel"] = "3",
            ["alliance"] = "a",
            ["r"] = "71",
            ["g"] = "87",
            ["b"] = "99",
            ["a"] = "90"
        };
        foreach (var pair in defaults)
            fields[pair.Key] = country?.Attribute(pair.Key)?.Value ?? pair.Value;
        fields["hex"] = FactionColor.Hex(ReadColor());
        Editing = true;
        pickerKind = "";
        formPage = 0;
        Error("");
        Refresh();
    }

    private void SetPage(int selected)
    {
        formPage = selected;
        RefreshForm();
    }

    private void SetField(string key, string value)
    {
        fields[key] = value;
        Error("");
        if (key == "hex")
        {
            try
            {
                SetColorFields(FactionColor.ParseHex(value, ReadColor().A));
            }
            catch (InvalidDataException)
            {
            }
        }
        else if (key is "r" or "g" or "b" or "a")
        {
            if (new[]
            {
                "r",
                "g",
                "b",
                "a"
            }.All(k => byte.TryParse(fields[k], out _)))
                fields["hex"] = FactionColor.Hex(ReadColor());
        }

        RefreshForm();
    }

    private Color ReadColor()
    {
        byte C(string key) => byte.TryParse(fields.GetValueOrDefault(key), out byte value) ? value : (byte)0;
        return new Color(C("r"), C("g"), C("b"), C("a"));
    }

    private void SetColorFields(Color c)
    {
        fields["r"] = c.R.ToString();
        fields["g"] = c.G.ToString();
        fields["b"] = c.B.ToString();
        fields["a"] = c.A.ToString();
        fields["hex"] = FactionColor.Hex(c);
    }

    private void RefreshForm(bool updatePicker = true)
    {
        if (!Editing)
            return;
        foreach (var pair in inputs)
            Caption(pair.Key, fields.GetValueOrDefault(pair.Value, ""));
        Caption("factionName", fields["name"]);
        Caption("factionCommander", fields["commander"] == "" ? "无将领" : fields["commander"]);
        Active("factionAI", fields["ai"] == "1");
        Active("factionPlayer", fields["ai"] == "0");
        foreach (var (id, key) in new[]
        {
            ("defeatArmy", "army"),
            ("defeatCore", "core"),
            ("defeatLand", "land")
        }

        )
            Active(id, fields["defeated"] == key);
        for (int i = 0; i < 3; i++)
            Active(new[] { "factionBasicTab", "factionEconomyTab", "factionColorTab" }[i], formPage == i);
        Find<Panel>("factionBasicPage").Visible = formPage == 0;
        Find<Panel>("factionEconomyPage").Visible = formPage == 1;
        Find<Panel>("factionColorPage").Visible = formPage == 2;
        Find<LegacyFactionPreview>("factionFlag").Source = fields["name"];
        Find<LegacyFactionPreview>("factionPortrait").Source = fields["commander"];
        Find<LegacyFactionSwatch>("factionSwatch").Color = ReadColor();
        if (updatePicker)
            Find<LegacyFactionColorPicker>("factionColorPicker").SetColor(ReadColor());
        Find<Button>("techMinus").Enabled = !int.TryParse(fields["techlevel"], out int tech) || tech > 1;
        Find<Button>("techPlus").Enabled = !int.TryParse(fields["techlevel"], out tech) || tech < 5;
        Find<Button>("allianceMinus").Enabled = fields["alliance"] != "a";
        Find<Button>("alliancePlus").Enabled = fields["alliance"] != "z";
    }

    private void Step(string key, int step, int min, int max)
    {
        int.TryParse(fields[key], out int value);
        SetField(key, Math.Clamp(value + step, min, max).ToString(CultureInfo.InvariantCulture));
    }

    private void StepAlliance(int step)
    {
        char c = fields["alliance"].Length == 1 ? fields["alliance"][0] : 'a';
        SetField("alliance", ((char)Math.Clamp(c + step, 'a', 'z')).ToString());
    }

    private void OpenPicker(string kind)
    {
        pickerKind = kind;
        pickerQuery = "";
        pickerPage = 0;
        Refresh();
    }

    private void RefreshPicker()
    {
        if (!Picking)
            return;
        options = (pickerKind == "name" ? catalog.Flags : new[]
        {
            ""
        }
            .Concat(catalog.Commanders
            .Select(c => c.Name)))
            .Where(n => (n + " " + (catalog.Commanders.FirstOrDefault(c => c.Name == n)?.Country ?? "")).Contains(pickerQuery.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToArray();
        int pages = Math.Max(1, (options.Length + pickerSize - 1) / pickerSize);
        pickerPage = Math.Clamp(pickerPage, 0, pages - 1);
        Caption("factionSearch", pickerQuery == "" ? "搜索名称或 ID…" : pickerQuery);
        for (int i = 0; i < ScenarioConfigurationLayout.Slots; i++)
        {
            int index = pickerPage * pickerSize + i;
            Find<Button>("factionPickRow" + i).Visible = i < pickerSize && index < options.Length;
            var preview = Find<LegacyFactionPreview>("factionPickImage" + i);
            preview.Visible = i < pickerSize && index < options.Length;
            if (i >= pickerSize || index >= options.Length)
                continue;
            var name = options[index];
            preview.Kind = pickerKind == "name" ? "flag" : "portrait";
            preview.Source = name;
            Caption("factionPickRow" + i, name == "" ? "无将领" : name);
        }

        Find<LegacyCaption>("factionPickPage").Text = $"{pickerPage + 1} / {pages} · {options.Length} 项";
        Find<Button>("factionPickPrevious").Enabled = pickerPage > 0;
        Find<Button>("factionPickNext").Enabled = pickerPage + 1 < pages;
    }

    private void Pick(int row)
    {
        int index = pickerPage * pickerSize + row;
        if (index >= options.Length)
            return;
        fields[pickerKind] = options[index];
        pickerKind = "";
        Refresh();
    }

    private void Error(string text)
    {
        Find<LegacyCaption>("factionError").Text = text == "" ? "" : "输入无效，请看提示";
        if (text != "")
            state.UI.ShowStatus(text);
    }

    public bool Apply()
    {
        if (!Editing)
            return true;
        try
        {
            _ = FactionColor.ParseHex(fields["hex"], ReadColor().A);
            var settings = FactionSettings.Parse(fields);
            state.PutFaction(originalId, settings, catalog);
            Editing = false;
            pickerKind = "";
            Error("");
            Refresh();
            return true;
        }
        catch (Exception ex)
        {
            Error(ex.Message);
            return false;
        }
    }

    public void Cancel()
    {
        Editing = false;
        pickerKind = "";
        Refresh();
    }

    public bool Back()
    {
        if (Picking)
        {
            pickerKind = "";
            Refresh();
            return true;
        }

        if (Editing)
        {
            Cancel();
            return true;
        }

        return false;
    }

    public bool InputText(string id, string value)
    {
        if (id == "factionSearch" && Picking)
        {
            pickerQuery = value;
            pickerPage = 0;
            RefreshPicker();
            return true;
        }

        if (!Editing)
            return false;
        if (inputs.TryGetValue(id, out var key))
        {
            SetField(key, value);
            return true;
        }

        if (id is "factionName" or "factionCommander")
        {
            SetField(id == "factionName" ? "name" : "commander", value);
            return true;
        }

        return false;
    }

    internal void Layout(int width, int height)
    {
        // The faction list's original stack is a grid container now.
        var rowParent = Find<Button>("factionRow0").Parent;
        bool compact = width < 620;
        int header = compact ? 57 : 31;
        int buttonWidth = Math.Min(82, (width - 18) / 4);
        string[] toolbar = ["factionAdd", "factionEdit", "factionFork", "factionDelete"];
        for (int i = 0; i < toolbar.Length; i++)
            ScenarioConfigurationLayout.Place(root, toolbar[i], i * (buttonWidth + 6), 0, buttonWidth, 22);
        rowParent.Left = 0;
        rowParent.Top = header * ScenarioConfigurationLayout.Unit;
        rowParent.Width = width * ScenarioConfigurationLayout.Unit;
        rowParent.Height = (height - header - 30) * ScenarioConfigurationLayout.Unit;
        int size = ScenarioConfigurationLayout.Grid(root, "factionRow", width, height - header, 0, 28);
        int picker = ScenarioConfigurationLayout.Grid(root, "factionPickRow", width, height, 28, 28, "factionPickImage");
        ScenarioConfigurationLayout.Pager(root, "factionPrevious", "factionPage", "factionNext", width, height);
        ScenarioConfigurationLayout.Place(root, "factionUp", width - 190, height - 25, 66, 22);
        ScenarioConfigurationLayout.Place(root, "factionDown", width - 116, height - 25, 66, 22);
        ScenarioConfigurationLayout.Place(root, "factionPage", 38, height - 21, Math.Max(80, width - 236), 18);
        ScenarioConfigurationLayout.Pager(root, "factionPickPrevious", "factionPickPage", "factionPickNext", width, height);
        ScenarioConfigurationLayout.Place(root, "factionSearch", 0, 0, width - 90, 22);
        ScenarioConfigurationLayout.Place(root, "factionPickBack", width - 80, 0, 80, 22);
        ScenarioConfigurationLayout.Place(root, "factionCompose", width - 110, compact ? 28 : 0, 110, 22);
        ScenarioConfigurationLayout.Place(root, "factionCurrent", compact ? 0 : 352, compact ? 32 : 4,
            Math.Max(50, compact ? width - 120 : width - 472), 18);
        LayoutForm(width, height);
        if (size != listSize || picker != pickerSize || width != layoutWidth)
        {
            listSize = size;
            pickerSize = picker;
            layoutWidth = width;
            Refresh();
        }
    }

    private void LayoutForm(int width, int height)
    {
        void P(string id, int x, int y, int w, int h) => ScenarioConfigurationLayout.Place(root, id, x, y, w, h);
        int columns = width >= 590 ? 4 : 3, cell = width / columns;
        for (int i = 0; i < 3; i++)
            P(new[] { "factionBasicTab", "factionEconomyTab", "factionColorTab" }[i], i * width / 3, 0, width / 3 - 6, 22);
        foreach (string id in new[]
        {
            "factionBasicPage",
            "factionEconomyPage"
        }

        )
            P(id, 0, 32, width, height - 62);
        P("factionColorPage", Math.Max(0, (width - 392) / 2), 32, 392, height - 62);
        for (int i = 0; i < 3; i++)
        {
            P("factionBasicPageLabel" + i, i * cell, 0, cell - 6, 16);
            P(new[] { "factionId", "factionName", "factionCommander" }[i], i * cell, 20, cell - 8, 24);
        }

        P("factionBasicPageLabel3", 0, 62, cell - 6, 16);
        P("factionAI", 0, 82, cell / 2 - 6, 24);
        P("factionPlayer", cell / 2, 82, cell / 2 - 6, 24);
        P("factionBasicPageLabel4", cell, 62, cell - 6, 16);
        for (int i = 0; i < 3; i++)
            P(new[] { "defeatArmy", "defeatCore", "defeatLand" }[i], cell + i * cell / 3, 82, cell / 3 - 4, 24);
        P("factionFlag", 2 * cell, 60, 44, 40);
        P("factionPortrait", 2 * cell + 54, 55, 52, 58);
        for (int i = 0; i < 5; i++)
        {
            int x = i % columns * cell, y = i / columns * 70;
            P("factionEconomyPageLabel" + i, x, y, cell - 8, 16);
            if (i < 3)
                P(new[] { "factionMoney", "factionIndustry", "factionTax" }[i], x, y + 22, cell - 8, 24);
            else
            {
                string prefix = i == 3 ? "tech" : "alliance", value = i == 3 ? "factionTech" : "factionAlliance";
                P(prefix + "Minus", x, y + 22, 26, 24);
                P(value, x + 30, y + 22, cell - 68, 24);
                P(prefix + "Plus", x + cell - 34, y + 22, 26, 24);
                P("factionEconomyPageLabel" + (i + 2), x, y + 49, cell - 8, 14);
            }
        }

        P("factionError", 0, height - 24, Math.Max(80, width - 240), 20);
        P("factionApply", width - 230, height - 26, 110, 24);
        P("factionCancel", width - 110, height - 26, 110, 24);
    }

    public void InputEnabled(bool enabled) => Find<LegacyFactionColorPicker>("factionColorPicker").InputEnabled = enabled;
    public void CancelDrag() => Find<LegacyFactionColorPicker>("factionColorPicker").CancelDrag();
    public void Dispose()
    {
        foreach (var preview in root.GetChildren(true, null).OfType<LegacyFactionPreview>())
            preview.Dispose();
        Find<LegacyFactionColorPicker>("factionColorPicker").Dispose();
    }
}
