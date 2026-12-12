using System.Globalization;
using System.Xml.Linq;
using FontStashSharp;
using Microsoft.Xna.Framework;
using Myra;
using Myra.Graphics2D;
using Myra.Graphics2D.TextureAtlases;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.File;
using ListView = Myra.Graphics2D.UI.ListView;
using Button = Myra.Graphics2D.UI.Button;
using Image = Myra.Graphics2D.UI.Image;

namespace WC2.ScenarioEditor;

/// <summary>Myra is only the view. Commands and scenario serialization live elsewhere;
/// the external .xmmp file can be edited with MyraPad and reloaded with F5.</summary>
public sealed class ScenarioEditorUI : IDisposable
{
    private readonly CEditState state;
    private readonly ScenarioEditorSkin skin;
    public Desktop Desktop
    {
        get;
    }

    private readonly Widget root;
    private readonly FontSystem fonts = new();
    private readonly SpriteFontBase font;
    private readonly Func<MouseInfo> previousMouse;
    private MouseInfo mouse;
    private MouseInfo pendingMouse;
    private readonly List<MouseInfo> pointerEvents = new();
    private bool refreshing;
    private int width, height;
    private float scale = 1;
    private Action confirmed;
    private readonly ComboView countries, unitTypes, armyTypes, teams, flag;
    private readonly ListView armies;
    private readonly ScrollViewer catalog;
    private readonly Dictionary<string, Button> unitCards = new();
    private readonly CheckButton enabled, ai;
    private T Find<T>(string id)
        where T : Widget => root.FindChildById<T>(id) ?? throw new InvalidDataException("界面缺少 " + id);
    private TextBox Text(string id) => Find<TextBox>(id);
    private Label Label(string id) => Find<Label>(id);
    private Label Caption(string text, object tag = null) => new()
    {
        Text = text,
        Font = font,
        TextColor = new Color(59, 39, 22),
        Tag = tag,
        VerticalAlignment = VerticalAlignment.Center
    };
    public ScenarioEditorUI(CEditState state)
    {
        this.state = state;
        skin = new();
        fonts.AddFont(File.ReadAllBytes(GetPath("fonts/editor-ui.ttf")));
        font = fonts.GetFont(18);
        var project = Project.LoadFromXml(File.ReadAllText(GetPath("ui/scenario-editor.xmmp")), null, skin.Styles);
        root = project.Root;
        SetFonts(root);
        Desktop = new Desktop
        {
            Root = root,
            TransformOrigin = Vector2.Zero,
            BoundsFetcher = () =>
            {
                var clip = ecGraphics.Instance().screenClip;
                return new Rectangle((int)(clip.X / scale), (int)(clip.Y / scale), (int)(clip.Width / scale), (int)(clip.Height / scale));
            }
        };
        Find<Panel>("leftPanel").Background = skin.Paper;
        Find<Panel>("rightPanel").Background = skin.Paper;
        Find<HorizontalStackPanel>("toolbar").Background = skin.Leather;
        Find<Panel>("confirm").Background = skin.Paper;
        Label("status").Background = skin.Leather;
        Label("status").TextColor = new Color(247, 225, 180);
        previousMouse = MyraEnvironment.MouseInfoGetter;
        MyraEnvironment.MouseInfoGetter = () => mouse;
        countries = Find<ComboView>("countries");
        unitTypes = Find<ComboView>("unitTypes");
        armyTypes = Find<ComboView>("armyTypes");
        teams = Find<ComboView>("teams");
        flag = Find<ComboView>("flag");
        catalog = Find<ScrollViewer>("catalog");
        armies = Find<ListView>("armies");
        enabled = Find<CheckButton>("enabled");
        ai = Find<CheckButton>("ai");
        Text("openPath").Text = CEditState.PendingFile;
        foreach (char team in "abcdefghijklmnopqrstuvwxyz")
            teams.Widgets.Add(Caption(team == 'd' ? "d · 中立" : team + " · 派系", team.ToString()));
        teams.SelectedIndex = 0;
        flag.Widgets.Add(Caption("使用势力 ID", ""));
        foreach (string name in g_GameRes.imageFlag.Keys.Order())
            flag.Widgets.Add(Caption(name, name));
        flag.SelectedIndex = 0;
        countries.SelectedIndexChanged += (_, _) =>
        {
            if (refreshing)
                return;
            state.SelectedCountry = countries.SelectedItem?.Tag as string ?? "";
            RefreshCountry();
        };
        unitTypes.SelectedIndexChanged += (_, _) =>
        {
            if (!refreshing)
                RefreshArmyTypes();
        };
        armyTypes.SelectedIndexChanged += (_, _) =>
        {
            if (!refreshing)
                RefreshCatalog();
        };
        Text("prefix").TextChanged += (_, _) => RefreshCatalog();
        Click("selectCard", () => state.UseTool(EditorTool.Select));
        Click("enableCard", () => state.UseTool(EditorTool.Enable));
        Click("disableCard", () => state.UseTool(EditorTool.Disable));
        Click("ownerCard", () => state.UseTool(EditorTool.Owner));
        enabled.IsCheckedChanged += (_, _) =>
        {
            if (!refreshing && state.SelectedAreaId >= 0)
                state.Change(() => state.Document.SetEnabled(state.SelectedAreaId, enabled.IsChecked), "已更新地块开关");
        };
        Click("load", () => ConfirmDiscard(() => Try(() => state.Open(Text("openPath").Text.Trim()))));
        Click("browse", Browse);
        Click("new", () => ConfirmDiscard(state.NewScenario));
        Click("save", Save);
        Click("undo", () => state.Change(() => state.Document?.Undo(), "已撤销"));
        Click("redo", () => state.Change(() => state.Document?.Redo(), "已重做"));
        Click("exit", () => state.BackPressed());
        Click("fit", state.FitMap);
        Click("zoomIn", () => state.Zoom(1.25f));
        Click("zoomOut", () => state.Zoom(.8f));
        Click("addCountry", () => state.Change(() =>
        {
            state.Document.AddCountry(Text("countryId").Text, (string)teams.SelectedItem?.Tag ?? "a", flag.SelectedItem?.Tag as string);
            state.SelectedCountry = Text("countryId").Text.Trim();
        }, "已添加势力；可选择地块并设置归属"));
        Click("applyCountry", () => state.Change(() =>
        {
            var rgba = Text("color").Text.Split(',').Select(v => byte.Parse(v.Trim(), CultureInfo.InvariantCulture)).ToArray();
            if (rgba.Length != 4)
                throw new InvalidDataException("颜色使用 R,G,B,A 四个 0–255 的数字");
            state.Document.SetCountryData(
                state.SelectedCountry,
                int.Parse(Text("tech").Text),
                int.Parse(Text("money").Text),
                int.Parse(Text("industry").Text),
                float.Parse(Text("tax").Text, CultureInfo.InvariantCulture),
                rgba[0],
                rgba[1],
                rgba[2],
                rgba[3],
                ai.IsChecked
            );
        }, "已更新势力初始数据"));
        Click("assign", () => state.Change(() => state.Document.SetOwner(state.SelectedAreaId, state.SelectedCountry), "已设置地块归属"));
        Click("fill", () => state.UseTool(EditorTool.Unit));
        Click(
            "removeArmy",
            () => state.Change(() => state.Document.RemoveArmy(state.SelectedAreaId, armies.SelectedIndex ?? -1), "已移除驻军")
        );
        Click("armyUp", () => MoveArmy(-1));
        Click("armyDown", () => MoveArmy(1));
        Click("confirmYes", () =>
        {
            Find<Panel>("confirm").Visible = false;
            var action = confirmed;
            confirmed = null;
            action?.Invoke();
        });
        Click("confirmNo", () =>
        {
            Find<Panel>("confirm").Visible = false;
            confirmed = null;
        });
        unitTypes.Widgets.Add(Caption("全部一级分类", ""));
        foreach (var value in CObjectDef.Instance().unitTypes.Order())
            unitTypes.Widgets.Add(Caption(value, value));
        unitTypes.SelectedIndex = 0;
        RefreshArmyTypes();
        Resize();
    }

    private void Click(string id, Action action) => Find<Button>(id).Click += (_, _) => Try(action);
    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message);
            Log("Editor action failed: " + ex.Message);
        }
    }

    private void SetFonts(Widget widget)
    {
        skin.ApplyText(widget);
        if (widget is Label l)
            l.Font = font;
        if (widget is TextBox t)
            t.Font = font;
        foreach (var child in widget.GetChildren(false, null))
            SetFonts(child);
    }

    private void MoveArmy(int delta)
    {
        int index = armies.SelectedIndex ?? -1;
        state.Change(() => state.Document.MoveArmy(state.SelectedAreaId, index, delta), "已调整单位顺序");
        armies.SelectedIndex = Math.Clamp(index + delta, 0, Math.Max(0, armies.Widgets.Count - 1));
    }

    private void Browse()
    {
        var dialog = new FileDialog(FileDialogMode.OpenFile)
        {
            Title = "打开关卡或地图 XML"
        };
        dialog.Closed += (_, _) =>
        {
            if (dialog.Result == true && !string.IsNullOrEmpty(dialog.FilePath))
            {
                Text("openPath").Text = dialog.FilePath;
                ConfirmDiscard(() => Try(() => state.Open(dialog.FilePath)));
            }
        };
        dialog.ShowModal(Desktop);
        SetFonts(dialog);
    }

    public void ConfirmDiscard(Action action)
    {
        if (state.Document?.Dirty != true)
        {
            action();
            return;
        }

        confirmed = action;
        Find<Panel>("confirm").Visible = true;
    }

    public void Save() => state.Save(Text("saveName").Text.Trim());
    public void ShowStatus(string text)
    {
        Label("status").Text = text;
    }

    public void Refresh()
    {
        refreshing = true;
        countries.Widgets.Clear();
        if (state.Document != null)
            foreach (var c in state.Document.Countries)
            {
                string id = (string)c.Attribute("id");
                countries.Widgets.Add(Caption(id + " · " + (string)c.Attribute("alliance"), id));
            }

        countries.SelectedIndex = countries.Widgets
            .Select((w, i) => (w, i))
            .Where(p => (string)p.w.Tag == state.SelectedCountry)
            .Select(p => (int?)p.i).FirstOrDefault();
        refreshing = false;
        RefreshCountry();
        RefreshSelection();
    }

    private void RefreshCountry()
    {
        var c = state.Document?.Country(state.SelectedCountry);
        foreach (var (field, key, fallback) in new[]
        {
            ("tech", "techlevel", "1"),
            ("money", "money", "300"),
            ("industry", "industry", "200"),
            ("tax", "taxfactor", "1")
        }

        )
            Text(field).Text = (string)c?.Attribute(key) ?? fallback;
        Text("color").Text = string.Join(",", new[] { "r", "g", "b", "a" }.Select(k => (string)c?.Attribute(k) ?? (k == "a" ? "100" : "150")));
        ai.IsChecked = (string)c?.Attribute("ai") != "0";
    }

    public void RefreshSelection()
    {
        refreshing = true;
        int id = state.SelectedAreaId;
        var area = state.Document?.Area(id);
        Label("selection").Text = id < 0 ? "点击地图选取地块" : $"地块 #{id} · 归属：{(string)area?.Attribute("country") ?? "未分配"}";
        enabled.Enabled = id >= 0;
        enabled.IsChecked = id >= 0 && state.Document.Enabled[id];
        armies.Widgets.Clear();
        if (area != null)
            foreach (var a in area.Elements("army"))
            {
                string type = (string)a.Attribute("type") ?? "";
                var def = CObjectDef.Instance().armyDefsById.Values.FirstOrDefault(d => d.name == type);
                armies.Widgets.Add(UnitRow(def, type + " · Lv" + ((string)a.Attribute("level") ?? "0"), type));
            }

        refreshing = false;
    }

    private void RefreshArmyTypes()
    {
        refreshing = true;
        armyTypes.Widgets.Clear();
        armyTypes.Widgets.Add(Caption("全部二级分类", ""));
        string first = unitTypes.SelectedItem?.Tag as string ?? "";
        foreach (var pair in CObjectDef.Instance().armyTypeUnitTypes.Where(p => first.Length == 0 || p.Value == first).OrderBy(p => p.Key))
            armyTypes.Widgets.Add(Caption(pair.Key, pair.Key));
        armyTypes.SelectedIndex = 0;
        refreshing = false;
        RefreshCatalog();
    }

    private Widget UnitRow(ArmyDef def, string text, string tag)
    {
        var row = new HorizontalStackPanel
        {
            Spacing = 8,
            Height = 48,
            Tag = tag
        };
        ecImage sprite = def != null ? g_GameRes.GetArmyImage(def.id, false) : null;
        if (sprite?.texture?.handle != null)
        {
            var r = sprite.textureRect;
            float fx = sprite.texture.handle.Width / sprite.textureW, fy = sprite.texture.handle.Height / sprite.textureH;
            row.Widgets.Add(new Image
            {
                Width = 62,
                Height = 43,
                ResizeMode = ImageResizeMode.KeepAspectRatio,
                Renderable = new TextureRegion(sprite.texture.handle, new Rectangle((int)(r.x * fx), (int)(r.y * fy), (int)(r.w * fx), (int)(r.h * fy)))
            });
        }

        row.Widgets.Add(Caption(text));
        return row;
    }

    private void RefreshCatalog()
    {
        if (refreshing)
            return;
        var column = new VerticalStackPanel
        {
            Spacing = 8
        };
        catalog.Content = column;
        unitCards.Clear();
        var definitions = ScenarioDocument.SearchUnits(unitTypes.SelectedItem?.Tag as string, armyTypes.SelectedItem?.Tag as string, Text("prefix").Text)
            .ToArray();
        HorizontalStackPanel row = null;
        for (int i = 0; i < definitions.Length; i++)
        {
            var def = definitions[i];
            if (i % 2 == 0)
            {
                row = new HorizontalStackPanel
                {
                    Spacing = 8
                };
                column.Widgets.Add(row);
            }

            var content = new VerticalStackPanel
            {
                Spacing = 3
            };
            var sprite = g_GameRes.GetArmyImage(def.id, false);
            if (def.id == 0 && sprite?.texture?.handle != null)
                Log($"Editor infantry preview: rect={sprite.textureRect.x},{sprite.textureRect.y},{sprite.textureRect.w},{sprite.textureRect.h}; logical={sprite.textureW},{sprite.textureH}; pixels={sprite.texture.handle.Width},{sprite.texture.handle.Height}; source={sprite.texture.fileName}");
            if (sprite?.texture?.handle != null)
            {
                var r = sprite.textureRect;
                float fx = sprite.texture.handle.Width / sprite.textureW, fy = sprite.texture.handle.Height / sprite.textureH;
                content.Widgets.Add(new Image
                {
                    Width = 96,
                    Height = 66,
                    ResizeMode = ImageResizeMode.KeepAspectRatio,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Renderable = new TextureRegion(sprite.texture.handle, new Rectangle((int)(r.x * fx), (int)(r.y * fy), (int)(r.w * fx), (int)(r.h * fy)))
                });
            }

            var caption = Caption(def.name);
            caption.Wrap = true;
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            content.Widgets.Add(caption);
            var card = new Button(skin.Styles)
            {
                Id = "unitCard-" + def.id,
                Tag = def.name,
                Width = 118,
                Height = 126,
                Padding = new Thickness(8),
                Content = content,
                Background = skin.Button,
                OverBackground = skin.Button,
                PressedBackground = skin.Button
            };
            card.Click += (_, _) =>
            {
                state.SelectedUnit = def.name;
                state.UseTool(EditorTool.Unit);
            };
            unitCards[def.name] = card;
            row.Widgets.Add(card);
        }

        Label("catalogCount").Text = $"{definitions.Length} 个兵种 · 选中后可连续部署";
        RefreshActiveCard();
    }

    public void RefreshActiveCard()
    {
        string caption = state.ActiveTool switch
        {
            EditorTool.Enable => "启用地块",
            EditorTool.Disable => "禁用地块",
            EditorTool.Owner => "领土归属",
            EditorTool.Unit => state.SelectedUnit,
            _ => "选择／查看"
        };
        Label("selectedUnit").Text = (state.ActiveTool == EditorTool.Unit ? "部署兵种：" : "当前工具：") + caption;
        foreach (var pair in unitCards)
        {
            pair.Value.Border = pair.Key == state.SelectedUnit && state.ActiveTool == EditorTool.Unit ? new Myra.Graphics2D.Brushes.SolidBrush(new Color(148, 91, 28)) : null;
            pair.Value.BorderThickness = new Thickness(2);
        }
    }

    private void Resize()
    {
        var graphics = ecGraphics.Instance();
        var clip = graphics.screenClip;
        if (width == clip.Width && height == clip.Height)
            return;
        width = clip.Width;
        height = clip.Height;
        scale = Math.Clamp(Math.Min(width / 1280f, height / 720f), .75f, 2.5f);
        Desktop.Scale = new Vector2(scale);
        // Layout is in UI units. Both sidebars scroll; only the central map
        // receives camera gestures. Safe cutout insets come from screenClip.
        catalog.Height = Math.Max(130, (int)(height / scale) - 410);
        Desktop.InvalidateLayout();
        Desktop.UpdateLayout();
        ApplyCameraPadding();
    }

    public void ApplyCameraPadding()
    {
        var graphics = ecGraphics.Instance();
        float ratio = scale / Math.Max(.001f, graphics.layoutToScreenMultiplier[0]);
        g_Scene.camera.SetViewPadding(284 * ratio, 56 * ratio, 304 * ratio, 36 * ratio);
    }

    private Point Physical(float x, float y)
    {
        var g = ecGraphics.Instance();
        return new((int)(g.screenClip.X + x * g.layoutToScreenMultiplier[0]), (int)(g.screenClip.Y + y * g.layoutToScreenMultiplier[1]));
    }

    public bool IsOverUI(float x, float y)
    {
        var p = Physical(x, y);
        var clip = ecGraphics.Instance().screenClip;
        return Desktop.HasModalWidget || Find<Panel>("confirm").Visible || countries.IsExpanded || teams.IsExpanded || flag.IsExpanded || unitTypes.IsExpanded
            || armyTypes.IsExpanded
            || p.X < clip.Left + 280 * scale
            || p.X >= clip.Right - 300 * scale
            || p.Y < clip.Top + 52 * scale
            || p.Y >= clip.Bottom - 34 * scale;
    }

    private void QueuePointer()
    {
        // Preserve quick down/up pairs even when both arrive in one host update;
        // coalesce moves so dragging never builds a backlog behind the finger.
        if (pointerEvents.Count > 0 && pointerEvents[^1].IsLeftButtonDown == pendingMouse.IsLeftButtonDown)
            pointerEvents[^1] = pendingMouse;
        else
            pointerEvents.Add(pendingMouse);
    }

    public void Pointer(float x, float y, bool down)
    {
        pendingMouse.Position = Physical(x, y);
        pendingMouse.IsLeftButtonDown = down;
        QueuePointer();
    }

    public void Wheel(float x, float y, float delta)
    {
        pendingMouse.Position = Physical(x, y);
        pendingMouse.Wheel += (int)(delta * 120);
        QueuePointer();
    }

    public void Update()
    {
        Resize();
    }

    public void Render()
    {
        if (pointerEvents.Count > 0)
        {
            mouse = pointerEvents[0];
            pointerEvents.RemoveAt(0);
        }

        // Myra dispatches widget events in Render(), not UpdateInput().
        Desktop.Render();
    }

    internal Vector2 ControlCenter(string id)
    {
        Desktop.UpdateLayout();
        var widget = Find<Widget>(id);
        var bounds = widget.ActualBounds;
        Log($"Editor control {id}: bounds={widget.Bounds}, content={bounds}, minimum={widget.MinHeight}, height={widget.Height}");
        var p = widget.ToGlobal(new Vector2(bounds.Center.X, bounds.Center.Y));
        ecGraphics.Instance().WindowToLogical(p.X, p.Y, out float x, out float y);
        return new(x, y);
    }

    internal void InputText(string id, string value)
    {
        var box = Text(id);
        Desktop.FocusedKeyboardWidget = box;
        box.Text = "";
        foreach (char c in value)
            Desktop.OnChar(c);
    }

    public void Dispose()
    {
        MyraEnvironment.MouseInfoGetter = previousMouse;
        Desktop.Dispose();
        fonts.Dispose();
        skin.Dispose();
    }
}
