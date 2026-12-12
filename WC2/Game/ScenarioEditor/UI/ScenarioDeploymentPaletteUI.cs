using Myra.Graphics2D.UI;
using WC2.MyraXml;
using Button = Myra.Graphics2D.UI.Button;

namespace WC2.ScenarioEditor;

/// <summary>Map-side faction selector, unit strip and per-unit placement defaults.</summary>
/// 在地图下边的，部署单位的控制面板
internal sealed class ScenarioDeploymentPaletteUI : IDisposable
{
    private readonly CEditState state;
    private readonly Widget root;
    private readonly DeploymentPreferences preferences = DeploymentPreferences.Load();
    private string[] units = [];
    private const int UnitSlots = 12;
    private int orderSize = 15, orderWidth = -1;
    private const int OrderSlots = ScenarioConfigurationLayout.Slots;
    private int page, factionPage, buffPage, orderPage;
    private UnitPaletteLayout.Page[] pages =
    {
        new(0, Array.Empty<float>())
    };
    private float packedWidth = -1;
    private bool pagesDirty = true;
    public string FirstUnit => units.FirstOrDefault() ?? "";
    public int OrderVisibleCount => Enumerable.Range(0, OrderSlots).Count(i => Find<Button>("depOrderRow" + i).Visible);
    public bool OrderListLabelled => !string.IsNullOrWhiteSpace(Find<RoutedLegacyButton>("depOrderRow0").Original.text?.Text);

    private bool factions, wasPlacing;
    public bool Expanded => factions;

    private T Find<T>(string id)
        where T : Widget => ScenarioWidgets.Find<T>(root, id);
    public ScenarioDeploymentPaletteUI(CEditState state, Widget root, Action<Action> enqueue, Action openCatalog)
    {
        this.state = state;
        this.root = root;
        void Bind(string id, Action action) => Find<Button>(id).Click += (_, _) => enqueue(() =>
        {
            GUIButton.PlayClickSound?.Invoke();
            action();
            Refresh();
        });
        Bind("depQuickFaction", () => factions = !factions);
        Bind("depQuickFactionClose", () => factions = false);
        Bind("depQuickFactionPrevious", () => factionPage--);
        Bind("depQuickFactionNext", () => factionPage++);
        for (int i = 0; i < 4; i++)
        {
            int row = i;
            Bind("depQuickFaction" + i, () =>
            {
                var countries = state.Document.Runtime.Countries;
                int index = factionPage * 4 + row;
                if (index < countries.Count)
                {
                    state.SelectFaction(countries[index].id);
                    factions = false;
                }
            });
            Bind("depQuickBuff" + i, () =>
            {
                int index = buffPage * 4 + row;
                if (index < EditorBuffCatalog.All.Count)
                {
                    state.PlacementBuffs ^= 1 << (int)EditorBuffCatalog.All[index].Kind;
                    SaveDefaults();
                }
            });
        }

        for (int i = 0; i < UnitSlots; i++)
        {
            int row = i;
            Bind("depQuickUnit" + i, () =>
            {
                int index = pages[page].Start + row;
                if (index < units.Length)
                {
                    SelectUnit(units[index]);
                    state.UseTool(EditorTool.Unit);
                }
            });
        }

        Bind("depQuickPrevious", () => page--);
        Bind("depQuickNext", () => page++);
        Bind("depQuickCatalog", openCatalog);
        Bind("depPlacementPause", () => state.SetUnitPlacementPaused(!state.UnitPlacementPaused));
        Bind("depQuickAdvanced", () => state.UI.OpenDeploymentAdvanced());
        Bind("depQuickAdvancedClose", () => state.UI.CloseDeploymentAdvanced());
        Bind("depQuickLevelMinus", () =>
        {
            state.PlacementLevel = Math.Max(0, state.PlacementLevel - 1);
            SaveDefaults();
        });
        Bind("depQuickLevelPlus", () =>
        {
            state.PlacementLevel = Math.Min(MAX_ARMY_LEVEL, state.PlacementLevel + 1);
            SaveDefaults();
        });
        Bind("depQuickPromote", () => Move(-1));
        Bind("depQuickDemote", () => Move(1));
        Bind("depQuickFirst", () => Move(-int.MaxValue));
        Bind("depQuickBuffPrevious", () => buffPage--);
        Bind("depQuickBuffNext", () => buffPage++);
        Bind("depOrderCompose", () =>
        {
            var defaults = new DeploymentPreferences().Sort(Available());
            state.UI.OpenRoster("兵种名单", defaults.Select(n =>
            {
                var a = CObjectDef.Instance().armyDefsById.Values.First(a => a.name == n);
                return new OrderedRosterDraft.Entry(
                    n,
                    n,
                    a.id + " " + ScenarioDeploymentUI.Category(a.unitType) + " " + ScenarioDeploymentUI.Category(a.armyType),
                    a.unitType,
                    a.armyType
                );
            }), preferences.Order, selected =>
        {
            preferences.SetPrefix(selected, Available());
            pagesDirty = true;
            SavePreferences();
            BuildPages();
            page = orderPage = 0;
            state.UI.Refresh();
        });
        });
        Bind("depOrderReset", () =>
        {
            preferences.ResetOrder();
            pagesDirty = true;
            SavePreferences();
            BuildPages();
            page = orderPage = 0;
        });
        Bind("depOrderPrevious", () => orderPage--);
        Bind("depOrderNext", () => orderPage++);
        for (int i = 0; i < OrderSlots; i++)
        {
            int row = i;
            Bind("depOrderRow" + i, () =>
            {
                int index = orderPage * orderSize + row;
                if (index < units.Length)
                    SelectUnit(units[index]);
            });
        }
    }

    public void SelectUnit(string unit)
    {
        state.SelectedUnit = unit;
        var defaults = preferences.For(unit);
        state.PlacementLevel = defaults.Level;
        state.PlacementBuffs = defaults.Buffs;
        BuildPages();
        FollowSelection();
        Refresh();
    }

    public void EnsureUnit()
    {
        if (string.IsNullOrEmpty(state.SelectedUnit) && preferences.Sort(Available()).FirstOrDefault() is { } first)
            SelectUnit(first);
    }

    private IEnumerable<string> Available() => ScenarioDocument.SearchUnits("", "", "")
        .Where(a => ScenarioDeployment.IsPlaceableUnitType(a.unitType))
        .Select(a => a.name);
    public string[] SortUnits(IEnumerable<string> available) => preferences.Sort(available);
    public void SaveDefaults()
    {
        if (state.SelectedUnit == "")
            return;
        var value = preferences.For(state.SelectedUnit);
        value.Level = state.PlacementLevel;
        value.Buffs = state.PlacementBuffs;
        SavePreferences();
    }

    private void SavePreferences()
    {
        try
        {
            preferences.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state.UI.ShowStatus("偏好保存失败：" + ex.Message);
        }
    }

    private void Move(int delta)
    {
        preferences.Move(state.SelectedUnit, delta, Available());
        pagesDirty = true;
        SavePreferences();
        BuildPages();
        FollowSelection();
    }

    private void Caption(string id, string value)
    {
        var control = Find<RoutedLegacyButton>(id);
        control.Original.TextSize = 11 * Unit;
        control.Original.SetText(value);
        while (value.Length > 1 && control.Original.text.GetStringWidth(0, true) * control.Original.TextRenderScale > (control.Width ?? 60) - 6 * Unit)
        {
            value = value[..^1];
            control.Original.SetText(value + "…");
        }
    }

    private int Unit => ecGraphics.Instance().widthMode == 3 ? 2 : 1;
    private float AvailableWidth => Math.Max(40, ecGraphics.Instance().screenW / (float)Unit - 224);

    private void BuildPages()
    {
        if (!pagesDirty && Math.Abs(packedWidth - AvailableWidth) < .01f && units.Length > 0)
            return;
        pagesDirty = false;
        units = preferences.Sort(Available());
        packedWidth = AvailableWidth;
        var widths = units.Select(name =>
        {
            var definition = CObjectDef.Instance().armyDefsById.Values.First(a => a.name == name);
            var image = g_GameRes.GetArmyImage(definition.id, false);
            float modelWidth = image == null ? 44 : Math.Clamp(image.width * 24 / Math.Max(1, image.height) + 10, 36, 116);
            var label = new ecText(g_FontHt);
            label.SetText(name);
            float labelWidth = Math.Min(84, label.GetStringWidth(0, true) * 8 / Math.Max(1, g_FontHt.fontHeight) + 8);
            return Math.Max(modelWidth, labelWidth);
        }).ToArray();
        pages = UnitPaletteLayout.Pack(widths, packedWidth, UnitSlots);
        page = Math.Clamp(page, 0, pages.Length - 1);
    }

    private void FollowSelection()
    {
        int index = Array.IndexOf(units, state.SelectedUnit);
        if (index < 0)
            return;
        page = Array.FindIndex(pages, p => index >= p.Start && index < p.Start + p.Widths.Length);
        page = Math.Max(0, page);
        orderPage = index / orderSize;
    }

    public void Refresh()
    {
        if (!state.Ready)
            return;
        bool placing = state.ActiveTool == EditorTool.Unit;
        Caption("depPlacementPause", state.UnitPlacementPaused ? "继续放置" : "暂停放置");
        Find<RoutedLegacyButton>("depPlacementPause").Original.greyValue = state.UnitPlacementPaused ? .65f : 1;
        Find<Panel>("depUnitStrip").Visible = Find<Panel>("depQuickUnitControls").Visible = placing;
        Find<Panel>("depQuickFactions").Visible = factions && state.ActiveTool == EditorTool.Owner;
        var country = state.Document.Runtime.Country(state.SelectedCountry);
        Find<LegacyFactionPreview>("depQuickFlag").Source = country?.name ?? "";
        Find<LegacyFactionPreview>("depQuickCommander").Source = (string)state.Document.Country(state.SelectedCountry)?.Attribute("commander") ?? "";
        Find<LegacyCaption>("depQuickCountry").Text = placing ? "" : country == null ? "未选择势力" : $"{country.id} ({country.name})";
        Find<LegacyCaption>("depQuickGeneral").Text = placing ? "" : (string)state.Document.Country(state.SelectedCountry)?.Attribute("commander") ?? "无指挥官";
        Caption("depQuickFaction", country?.id ?? "势力");
        BuildPages();
        var currentPage = pages[page];
        for (int i = 0; i < UnitSlots; i++)
        {
            int index = currentPage.Start + i;
            bool visible = i < currentPage.Widths.Length && index < units.Length;
            var button = Find<RoutedLegacyButton>("depQuickUnit" + i);
            button.Visible = visible;
            Find<LegacyUnitPreview>("depQuickModel" + i).Visible = Find<LegacyCaption>("depQuickName" + i).Visible = visible;
            if (!visible)
                continue;
            string name = units[index];
            Find<LegacyUnitPreview>("depQuickModel" + i).Unit = name;
            button.Original.imageNotPresed = null;
            button.Original.imagePressed = null;
            button.Original.imageBackground = null;
            Find<LegacyUnitPreview>("depQuickModel" + i).Selected = name == state.SelectedUnit;
            // The model occupies the upper card; the label below is kept separate from its button caption.
            var label = Find<LegacyCaption>("depQuickName" + i);
            string display = name;
            var measured = new ecText();
            measured.Init(g_FontHt);
            measured.SetText(display);
            bool shortened = false;
            while (display.Length > 1 && measured.GetStringWidth(0, true) * 8 / g_FontHt.fontHeight > currentPage.Widths[i] - 8)
            {
                display = display[..^1];
                shortened = true;
                measured.SetText(display + "...");
            }

            label.Text = display + (shortened ? "..." : "");
            label.FontSize = 8 * Unit;
            label.Centered = true;
            label.TextColor = new Microsoft.Xna.Framework.Color(51, 49, 62);
        }

        Find<LegacyCaption>("depQuickPage").Text = $"{page + 1}/{pages.Length}";
        Find<LegacyCaption>("depQuickDefaults").Text = $"等级 {state.PlacementLevel} · buff {System.Numerics.BitOperations.PopCount((uint)state.PlacementBuffs)}";
        Find<Button>("depQuickPrevious").Enabled = page > 0;
        Find<Button>("depQuickNext").Enabled = page + 1 < pages.Length;
        var countries = state.Document.Runtime.Countries;
        int factionPages = Math.Max(1, (countries.Count + 3) / 4);
        factionPage = Math.Clamp(factionPage, 0, factionPages - 1);
        for (int i = 0; i < 4; i++)
        {
            int index = factionPage * 4 + i;
            var button = Find<RoutedLegacyButton>("depQuickFaction" + i);
            button.Visible = index < countries.Count;
            var flag = Find<LegacyFactionPreview>("depQuickFactionFlag" + i);
            flag.Visible = button.Visible;
            if (!button.Visible)
                continue;
            var owner = countries[index];
            flag.Source = owner.name;
            Caption(button.Id, "    " + owner.id + " / " + owner.name);
        }

        Find<LegacyCaption>("depQuickFactionPage").Text = countries.Count == 0 ? "请先添加势力" : $"{factionPage + 1}/{factionPages}";
        Find<Button>("depQuickFactionPrevious").Enabled = factionPage > 0;
        Find<Button>("depQuickFactionNext").Enabled = factionPage + 1 < factionPages;
        Find<LegacyCaption>("depQuickLevel").Text = state.PlacementLevel.ToString();
        Find<LegacyCaption>("depQuickAdvancedTitle").Text = state.SelectedUnit + " · 默认设置（仅影响后续放置）";
        Find<Button>("depQuickLevelMinus").Enabled = state.PlacementLevel > 0;
        Find<Button>("depQuickLevelPlus").Enabled = state.PlacementLevel < MAX_ARMY_LEVEL;
        int buffPages = Math.Max(1, (EditorBuffCatalog.All.Count + 3) / 4);
        buffPage = Math.Clamp(buffPage, 0, buffPages - 1);
        for (int i = 0; i < 4; i++)
        {
            int index = buffPage * 4 + i;
            var button = Find<Button>("depQuickBuff" + i);
            button.Visible = index < EditorBuffCatalog.All.Count;
            if (button.Visible)
            {
                var buff = EditorBuffCatalog.All[index];
                Caption(button.Id, ((state.PlacementBuffs & (1 << (int)buff.Kind)) != 0 ? "+ " : "- ") + buff.Name);
            }
        }

        Find<LegacyCaption>("depQuickBuffPage").Text = buffPages == 1 ? "默认 buff（用于后续放置）" : $"默认 buff · 第 {buffPage + 1}/{buffPages} 页";
        Find<Button>("depQuickBuffPrevious").Visible = Find<Button>("depQuickBuffNext").Visible = buffPages > 1;
        Find<Button>("depQuickBuffPrevious").Enabled = buffPage > 0;
        Find<Button>("depQuickBuffNext").Enabled = buffPage + 1 < buffPages;
        int orderPages = Math.Max(1, (units.Length + orderSize - 1) / orderSize);
        orderPage = Math.Clamp(orderPage, 0, orderPages - 1);
        int selected = Array.IndexOf(units, state.SelectedUnit);
        Find<Button>("depQuickPromote").Enabled = Find<Button>("depQuickFirst").Enabled = selected > 0;
        Find<Button>("depQuickDemote").Enabled = selected >= 0 && selected + 1 < units.Length;
        for (int i = 0; i < OrderSlots; i++)
        {
            int index = orderPage * orderSize + i;
            var row = Find<RoutedLegacyButton>("depOrderRow" + i);
            row.Visible = i < orderSize && index < units.Length;
            if (row.Visible)
            {
                Caption(row.Id, $"{index + 1}. {units[index]}");
                row.Original.greyValue = index == selected ? 1 : .55f;
            }
        }

        Find<LegacyCaption>("depOrderPage").Text = $"兵种顺序 {orderPage + 1}/{orderPages} · 每页{orderSize}项 · 选中后调整";
        Find<Button>("depOrderPrevious").Enabled = orderPage > 0;
        Find<Button>("depOrderNext").Enabled = orderPage + 1 < orderPages;
    }

    // 在这里支持排序界面
    internal void LayoutOrder(int width, int height)
    {
        ScenarioConfigurationLayout.Place(root, "depQuickBuffPage", 38, 86, Math.Max(80, width - 282), 18);
        ScenarioConfigurationLayout.Place(root, "depQuickBuffPrevious", 0, 82, 30, 20);
        ScenarioConfigurationLayout.Place(root, "depQuickBuffNext", width - 152, 82, 30, 20);
        ScenarioConfigurationLayout.Place(root, "depOrderCompose", width - 228, 82, 110, 22);
        ScenarioConfigurationLayout.Place(root, "depOrderReset", width - 110, 82, 110, 22);
        for (int i = 0; i < 4; i++)
            ScenarioConfigurationLayout.Place(root, "depQuickBuff" + i, i * (width / 4), 54, width / 4 - 6, 22);
        int size = ScenarioConfigurationLayout.Grid(root, "depOrderRow", width, height, 112, 20);
        ScenarioConfigurationLayout.Pager(root, "depOrderPrevious", "depOrderPage", "depOrderNext", width, height);
        if (size != orderSize || width != orderWidth)
        {
            orderSize = size;
            orderWidth = width;
            orderPage = 0;
            Refresh();
        }
    }

    /// <summary>Unit placement is a full-width dock; other tools use a compact floating card.</summary>
    public void Layout(bool folded)
    {
        if (state.Ready && Math.Abs(packedWidth - AvailableWidth) > .01f)
            Refresh();
        bool placing = state.ActiveTool == EditorTool.Unit;
        var tray = Find<LegacyOptionsPanel>("deploymentTray");
        int width = placing ? ecGraphics.Instance().screenW : 232 * Unit;
        bool usesFaction = state.ActiveTool == EditorTool.Owner;
        int baseHeight = placing ? 68 : usesFaction ? 70 : 44;
        if (placing || wasPlacing)
        {
            tray.HorizontalAlignment = HorizontalAlignment.Left;
            tray.VerticalAlignment = VerticalAlignment.Bottom;
            tray.Left = placing ? 0 : 4 * Unit;
            tray.Top = 0;
        }

        wasPlacing = placing;
        tray.Width = width;
        tray.FullBleed = placing;
        int factionRows = Math.Max(1, (Math.Min(4, Math.Max(0, state.Document?.Runtime.Countries.Count - factionPage * 4 ?? 0)) + 1) / 2);
        int factionFooter = 22 + factionRows * 25;
        tray.Height = (folded ? 18 : Expanded && usesFaction ? baseHeight + 4 + factionFooter + 22 : baseHeight) * Unit;
        Find<Panel>("depQuickIdentity").Visible = !folded && usesFaction;
        Find<LegacyCaption>("depTrayTitle").Visible = !placing || folded;
        Find<LegacyCaption>("depTrayTitle").Left = (placing ? 54 : 8) * Unit;
        Find<Panel>("depUnitStrip").Visible = Find<Panel>("depQuickUnitControls").Visible = !folded && placing;
        Find<Panel>("depQuickFactions").Visible = !folded && factions && usesFaction;
        void Place(string id, float x, float y, float w, float h)
        {
            var widget = Find<Widget>(id);
            widget.Left = (int)(x * Unit);
            widget.Top = (int)(y * Unit);
            widget.Width = (int)(w * Unit);
            widget.Height = (int)(h * Unit);
        }

        Place("depQuickIdentity", 0, 18, 232, 28);
        Place("depQuickFaction", 4, 0, 48, 20);
        Place("depQuickFlag", 56, 0, 28, 20);
        Place("depQuickCommander", 92, 0, 22, 24);
        Place("depQuickCountry", 120, 1, 104, 12);
        Place("depQuickGeneral", 120, 15, 104, 11);
        Find<LegacyCaption>("depQuickGeneral").FontSize = 9 * Unit;
        Place("depTrayFold", placing ? (folded ? 4 : 108) : width / (float)Unit - 44, placing && !folded ? 46 : 0, 18, 18);
        Place("depTrayCancel", placing ? (folded ? 26 : 132) : width / (float)Unit - 22, placing && !folded ? 46 : 0, 18, 18);
        var cancel = Find<RoutedLegacyButton>("depTrayCancel").Original;
        cancel.stretchImage = true;
        foreach (var glyph in new[]
        {
            cancel.imageNotPresed,
            cancel.imagePressed
        }

        )
            glyph?.SetHotSpot(0, 0);
        foreach (var (id, x, w) in new[]
        {
            ("depTrayMode", 4, placing ? 40 : 48),
            ("depTrayMinus", placing ? 48 : 58, placing ? 16 : 18),
            ("depTrayPlus", placing ? 86 : 102, placing ? 16 : 18)
        }

        )
        {
            Place(id, x, placing ? 26 : usesFaction ? 48 : 24, w, 16);
            Find<RoutedLegacyButton>(id).Original.TextSize = 10 * Unit;
        }

        Place("depTraySize", placing ? 66 : 80, placing ? 30 : usesFaction ? 52 : 28, 20, 12);
        Find<LegacyCaption>("depTraySize").Visible = true;
        Place("depTrayUndo", placing ? 4 : 128, placing ? 46 : usesFaction ? 48 : 24, 44, 16);
        Place("depTrayRedo", placing ? 52 : 176, placing ? 46 : usesFaction ? 48 : 24, 44, 16);
        Find<RoutedLegacyButton>("depTrayUndo").Original.TextSize = Find<RoutedLegacyButton>("depTrayRedo").Original.TextSize = 10 * Unit;
        if (placing)
        {
            Place("depQuickUnitControls", 4, 4, 174, 40);
            Place("depQuickCatalog", 0, 0, 80, 18);
            Place("depQuickAdvanced", 86, 0, 84, 18);
            Place("depPlacementPause", 108, 22, 62, 18);
            Find<RoutedLegacyButton>("depQuickCatalog").Original.TextSize = 9 * Unit;
            Find<RoutedLegacyButton>("depQuickAdvanced").Original.TextSize = 10 * Unit;
            float stripWidth = width / (float)Unit - 182;
            Place("depUnitStrip", 182, 6, stripWidth, 54);
            Place("depQuickPrevious", 0, 2, 18, 32);
            Place("depQuickNext", stripWidth - 20, 2, 18, 50);
            float x = 22;
            for (int i = 0; i < UnitSlots; i++)
            {
                if (i >= pages[page].Widths.Length)
                    break;
                float cell = pages[page].Widths[i];
                Place("depQuickUnit" + i, x, 0, cell, 50);
                Place("depQuickModel" + i, x + 3, 2, cell - 6, 26);
                Place("depQuickName" + i, x + 2, 34, cell - 4, 12);
                x += cell;
            }

            Place("depQuickPage", 182, 46, 20, 12);
            Find<LegacyCaption>("depQuickPage").FontSize = 8 * Unit;
        }

        Find<LegacyCaption>("depQuickDefaults").Visible = false;
        Find<LegacyCaption>("depQuickPage").Visible = placing && !folded;
        Place("depQuickFactions", 4, baseHeight + 4, 224, factionFooter + 20);
        for (int i = 0; i < 4; i++)
        {
            int x = i % 2 * 114, y = 18 + i / 2 * 25;
            Place("depQuickFaction" + i, x, y, 108, 23);
            Place("depQuickFactionFlag" + i, x + 2, y + 2, 20, 18);
        }

        Place("depQuickFactionPrevious", 0, factionFooter, 24, 18);
        Place("depQuickFactionPage", 32, factionFooter + 3, 104, 14);
        Place("depQuickFactionNext", 148, factionFooter, 24, 18);
        Place("depQuickFactionClose", 178, factionFooter, 44, 18);
    }

    public void Dispose()
    {
        foreach (string id in new[]
        {
            "depQuickFlag",
            "depQuickCommander",
            "depQuickFactionFlag0",
            "depQuickFactionFlag1",
            "depQuickFactionFlag2",
            "depQuickFactionFlag3"
        }

        )
            Find<LegacyFactionPreview>(id).Dispose();
    }
}
