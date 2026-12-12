using Myra.Graphics2D.UI;
using WC2.MyraXml;
using Button = Myra.Graphics2D.UI.Button;
using Microsoft.Xna.Framework;

namespace WC2.ScenarioEditor;

// 驻军侧边栏
// 支持添加buff、修改等级、拖动改变单位顺序等
internal sealed class ScenarioArmySidebarUI
{
    private readonly CEditState state;
    private readonly Widget root;
    private bool expanded = true;
    private int pressedSlot = -1;
    private Point dragStart;
    private bool dragging;
    private CArmy draggedArmy;
    private string buffQuery = "";
    private int buffPage;
    private EditorBuffEntry[] buffs = [];
    internal int BuffCount => buffs.Length;

    private T Find<T>(string id)
        where T : Widget => ScenarioWidgets.Find<T>(root, id);
    public ScenarioArmySidebarUI(CEditState state, Widget root, Action<Action> enqueue, Action<string, string, string, Action<string>> beginInput)
    {
        this.state = state;
        this.root = root;
        void Bind(string id, Action action) => Find<Button>(id).Click += (_, _) => enqueue(() =>
        {
            GUIButton.PlayClickSound?.Invoke();
            action();
        });
        for (int i = 0; i < 4; i++)
        {
            int slot = i;
            Bind("sideUnit" + i, () => state.SelectSidebarUnit(slot));
            var button = Find<Button>("sideUnit" + i);
            button.Background = button.OverBackground = button.FocusedBackground = button.DisabledBackground = button.PressedBackground = null;
            button.Padding = new Myra.Graphics2D.Thickness(0);
            button.BorderThickness = new Myra.Graphics2D.Thickness(0);
        }

        Bind("sideHide", () =>
        {
            expanded = false;
            Refresh();
        });
        Bind("sideShow", () =>
        {
            expanded = true;
            Refresh();
        });
        Bind("sideLevelUp", () => state.EditSidebarUnit(EditorTool.LevelUp));
        Bind("sideLevelDown", () => state.EditSidebarUnit(EditorTool.LevelDown));
        Bind("sideBuffSearch", () => beginInput("sideBuffSearch", "搜索 buff（清空显示全部）", buffQuery, value =>
        {
            buffQuery = value;
            buffPage = 0;
            Refresh();
        }));
        Bind("sideBuffPrevious", () =>
        {
            buffPage--;
            Refresh();
        });
        Bind("sideBuffNext", () =>
        {
            buffPage++;
            Refresh();
        });
        for (int i = 0; i < 4; i++)
        {
            int row = i;
            Bind("sideBuff" + i, () =>
            {
                int index = buffPage * 4 + row;
                if (index < buffs.Length)
                    state.ToggleSidebarBuff(buffs[index].Kind);
            });
        }

        Bind("sideUp", () => state.ReorderSidebarUnit(-1));
        Bind("sideDown", () => state.ReorderSidebarUnit(1));
        Bind("sideFork", () => state.BeginGarrisonFork());
        Bind("sideDelete", () => state.EditSidebarUnit(EditorTool.RemoveUnit));
        Bind("sideFreeMove", () => state.SetFreeMove(!state.FreeMoveEnabled));
    }

    // Selection refreshes the selected garrison but preserves the user's collapsed state.
    public void Show()
    {
        Refresh();
    }

    // 设置单位等级的按钮
    private void SetLevel(int id, CArmy army, string value)
    {
        if (!int.TryParse(value, out int level) || level < 0 || level > MAX_ARMY_LEVEL)
        {
            state.UI.ShowStatus("单位等级请输入 0 - 4");
            return;
        }

        state.Change(() =>
        {
            if (!state.Document.Runtime.Areas[id].Armies.Contains(army))
                throw new InvalidDataException("原单位已变化，请重新选择。");
            state.Document.EditRuntime(() =>
            {
                army.level = level;
                army.ResetMaxStrength(false);
                army.hp = army.GetMaxStrength();
            });
        }, "已调整单位等级。");
    }

    // 属于等级的值/或者搜索buff名称
    public bool InputText(string id, string value)
    {
        if (id == "sideLevelValue")
        {
            SetLevel(state.SelectedAreaId, state.Document.GetArmy(state.SelectedAreaId, state.TargetArmySlot), value);
            return true;
        }

        if (id != "sideBuffSearch")
            return false;
        buffQuery = value;
        buffPage = 0;
        Refresh();
        return true;
    }

    // 触点解析
    public bool Pointer(Point point, bool down)
    {
        if (pressedSlot < 0)
        {
            if (!down || !Find<Panel>("armySidebar").Visible)
                return false;
            for (int i = 0; i < 4; i++)
                if (Find<Button>("sideUnit" + i).Visible && Find<Button>("sideUnit" + i).ContainsGlobalPoint(point))
                {
                    pressedSlot = i;
                    dragStart = point;
                    draggedArmy = i == state.TargetArmySlot && state.Document.Enabled[state.SelectedAreaId] ? state.Document.Runtime.Areas[state.SelectedAreaId].Armies[i] : null;
                    return true;
                }

            return false;
        }

        if (down && draggedArmy != null)
        {
            int threshold = 8 * (ecGraphics.Instance().widthMode == 3 ? 2 : 1);
            if (!dragging && Vector2.Distance(point.ToVector2(), dragStart.ToVector2()) > threshold)
            {
                state.Document.BeginEditGroup();
                dragging = true;
            }

            if (dragging)
            {
                var area = state.Document.Runtime.Areas[state.SelectedAreaId];
                int target = Enumerable.Range(0, area.Armies.Count).MinBy(i => Vector2.DistanceSquared(
                    Find<Button>("sideUnit" + i).ToGlobal(new Vector2(Find<Button>("sideUnit" + i).Bounds.Width / 2, Find<Button>("sideUnit" + i).Bounds.Height / 2)),
                    point.ToVector2()
                ));
                int current = area.Armies.IndexOf(draggedArmy);
                if (current >= 0 && target != current)
                {
                    state.TargetArmySlot = current;
                    state.ReorderSidebarUnit(target - current);
                }
            }
        }

        if (!down)
        {
            int slot = pressedSlot;
            bool moved = dragging;
            pressedSlot = -1;
            draggedArmy = null;
            dragging = false;
            if (moved)
            {
                state.Document.EndEditGroup();
                state.SyncPreview();
                state.UI.Refresh();
            }
            else if (Find<Button>("sideUnit" + slot).ContainsGlobalPoint(point))
                state.SelectSidebarUnit(slot);
        }

        return true;
    }

    // 取消拖动
    public void CancelDrag()
    {
        pressedSlot = -1;
        draggedArmy = null;
        if (dragging)
        {
            dragging = false;
            state.Document.EndEditGroup(true);
            state.SyncPreview();
            state.UI.Refresh();
        }
    }

    public void Refresh()
    {
        bool visible = state.Ready && state.SelectedAreaId >= 0 && !state.UI.ConfigurationOpen && !state.UI.IsLoading && !state.UI.Saving && !state.UI.LoadingLibrary
            && !state.UI.Confirming;
        Find<Panel>("armySidebar").Visible = visible && expanded;
        Find<Button>("sideShow").Visible = visible && !expanded;
        state.UI?.ApplyCameraPadding();
        if (!state.Ready || state.SelectedAreaId < 0)
            return;
        var area = state.Document.Runtime.Areas[state.SelectedAreaId];
        var army = area.Armies.ElementAtOrDefault(state.TargetArmySlot);
        int unit = ecGraphics.Instance().widthMode == 3 ? 2 : 1, count = Math.Max(1, area.Armies.Count);
        Find<Panel>("armySidebar").Height = 230 * unit;
        Find<LegacyArmySidebarBoard>("sideBoard").Height = count * 40 * unit;
        Find<Panel>("sideInfoPlate").MaxWidth = 84 * unit;
        Find<LegacyCaption>("sideInfo").MaxWidth = 70 * unit;
        Find<LegacyCaption>("sideInfo").Text = $"#{area.Id} · {area.Armies.Count} 驻军";
        for (int i = 0; i < 4; i++)
        {
            Find<Button>("sideUnit" + i).Visible = i < area.Armies.Count;
            var model = Find<LegacyArmySlotVisual>("sideModel" + i);
            model.Army = area.Armies.ElementAtOrDefault(i);
            model.Selected = i == state.TargetArmySlot;
        }

        bool enabled = army != null && state.Document.Enabled[area.Id];
        Find<Button>("sideLevelValue").Enabled = enabled;
        Find<RoutedLegacyButton>("sideLevelValue").Original.SetText((army?.level ?? 0).ToString());
        Find<RoutedLegacyButton>("sideLevelValue").Original.imageNotPresed = null;
        Find<RoutedLegacyButton>("sideLevelValue").Original.imagePressed = null;
        Find<LegacyEditorBadge>("sideLevelIcon").Level = army?.level ?? 0;
        foreach (string id in new[]
        {
            "sideLevelUp",
            "sideLevelDown",
            "sideDelete"
        }

        )
            Find<Button>(id).Enabled = enabled;
        Find<Button>("sideUp").Enabled = enabled && state.TargetArmySlot > 0;
        Find<Button>("sideDown").Enabled = enabled && state.TargetArmySlot < area.Armies.Count - 1;
        Find<Button>("sideFork").Enabled = area.Armies.Count > 0;
        buffs = EditorBuffCatalog.Search(buffQuery).ToArray();
        int pages = Math.Max(1, (buffs.Length + 3) / 4);
        buffPage = Math.Clamp(buffPage, 0, pages - 1);
        Find<RoutedLegacyButton>("sideBuffSearch").Original.SetText(buffQuery == "" ? "搜索buff" : buffQuery.Length > 8 ? buffQuery[..8] : buffQuery);
        Find<Button>("sideBuffPrevious").Enabled = buffPage > 0;
        Find<Button>("sideBuffNext").Enabled = buffPage + 1 < pages;
        Find<LegacyCaption>("sideBuffPage").Text = $"{buffPage + 1}/{pages}";
        for (int i = 0; i < 4; i++)
        {
            int index = buffPage * 4 + i;
            var button = Find<RoutedLegacyButton>("sideBuff" + i);
            button.Visible = index < buffs.Length;
            button.Enabled = enabled;
            if (!button.Visible)
                continue;
            var buff = buffs[index];
            bool active = army?.HasCard(buff.Kind) == true;
            button.Original.SetText("");
            button.Original.greyValue = active ? 1 : .5f;
            var icon = Find<LegacyEditorBadge>("sideBuffIcon" + i);
            icon.Buff = buff.Kind;
            icon.Country = area.Country;
            icon.Active = active;
            button.Original.TextSize = 12 * (ecGraphics.Instance().widthMode == 3 ? 2 : 1);
        }

        Find<RoutedLegacyButton>("sideFreeMove").Original.SetText(state.FreeMoveEnabled ? "移动：开" : "移动：关");
        foreach (string id in new[]
        {
            "sideUp",
            "sideDown",
            "sideFork",
            "sideDelete",
            "sideFreeMove",
            "sideBuffSearch",
            "sideLevelValue"
        }

        )
            Find<RoutedLegacyButton>(id).Original.TextSize = 10 * (ecGraphics.Instance().widthMode == 3 ? 2 : 1);
        Find<RoutedLegacyButton>("sideFork").Original.SetText("复制驻军");
    }

    public void Dispose()
    {
        foreach (var item in root.GetChildren(true, null).OfType<LegacyArmySlotVisual>())
            item.Dispose();
        Find<LegacyArmySidebarBoard>("sideBoard").Dispose();
    }
}
