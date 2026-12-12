using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System.Collections.Concurrent;
using System.Xml.Linq;
using Myra.Graphics2D;
using Myra.Graphics2D.TextureAtlases;
using Myra.Graphics2D.Brushes;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.File;
using WC2.MyraXml;
using Button = Myra.Graphics2D.UI.Button;

namespace WC2.ScenarioEditor;

public enum EditorWorkspace
{
    Map,
    Countries,
    Units
}

/// <summary>Preview-first editor shell. Native XML lays out category ribbons and
/// the original back button. The existing ScenarioEditorUI preserves the tool panels.</summary>
/// 整个editor的工作空间
public sealed partial class ScenarioEditorShellUI : IDisposable
{
    private readonly CEditState state;
    private readonly ScenarioEditorSkin skin = new();
    private readonly List<Texture2D> textures = new();
    private readonly List<ecTexture> glyphTextures = new();
    private readonly Queue<Action> actions = new();
    private readonly Queue<MouseInfo> input = new();
    private readonly HostPointerInput hostInput = new();
    private readonly EditorMapCatalog catalog = new();
    private readonly ScenarioFactionUI factions;
    private readonly ScenarioOrderedSelectionUI roster;
    internal string RosterSelection => roster.Selection;
    internal string RosterFilter => roster.Filter;
    internal bool RosterOpen => roster.Open;

    internal bool StatusPlateAligned
    {
        get
        {
            var caption = Find<LegacyCaption>("status");
            var ink = caption.LastInkBounds;
            var plate = Find<Panel>("statusPlate");
            var p = plate.ToGlobal(Vector2.Zero);
            ecGraphics.Instance().WindowToLogical(p.X, p.Y, out float x, out float y);
            return plate.Background == skin.HintPlate && ReferenceEquals(caption.Parent, plate) && ink.w > 0 && ink.x >= x + 5 && ink.y >= y + 2
                && ink.x + ink.w <= x + plate.Bounds.Width - 5
                && ink.y + ink.h <= y + plate.Bounds.Height - 2;
        }
    }

    private readonly ScenarioDeploymentUI deployment;
    private readonly ScenarioArmySidebarUI sidebar;
    internal int SidebarBuffCount => sidebar.BuffCount;

    private bool trayFolded, trayDragging, trayMoved;
    private Vector2 trayGrab, trayOrigin;
    internal bool TrayFolded => trayFolded;
    internal bool ArmySidebarVisible => Find<Panel>("armySidebar").Visible;
    internal bool UnitDockFullWidth => Find<LegacyOptionsPanel>("deploymentTray").Width == ecGraphics.Instance().screenW && Find<LegacyOptionsPanel>("deploymentTray").Left == 0;
    internal bool ArmySlotsVertical => Find<Button>("sideUnit0").Left == Find<Button>("sideUnit1").Left && Find<Button>("sideUnit1").Top > Find<Button>("sideUnit0").Top;
    internal string FirstPaletteUnit => deployment.FirstUnit;
    internal int OrderVisibleCount => deployment.OrderVisibleCount;

    internal bool ConfigurationClear
    {
        get
        {
            if (!ConfigurationOpen)
                return false;
            Desktop.UpdateLayout();
            if (new[]
            {
                "saveScenario",
                "loadScenario",
                "playground",
                "exit",
                "configurationToggle"
            }.Any(id => Find<Widget>(id).Visible))
                return false;
            Rectangle Bounds(Widget w)
            {
                var p = w.ToGlobal(Vector2.Zero);
                return new((int)p.X, (int)p.Y, w.Bounds.Width, w.Bounds.Height);
            }

            var confirm = Bounds(Find<Widget>("closeConfiguration"));
            return root.GetChildren(true, null).OfType<Button>()
                .Where(b => b.Visible
                    && (b.Id?.StartsWith("rosterRow") == true || b.Id?.StartsWith("depOrderRow") == true || b.Id?.StartsWith("factionPickRow") == true
                    || b.Id?.StartsWith("factionRow") == true
                    || b.Id?.StartsWith("mapRow") == true
                    || b.Id?.StartsWith("depRow") == true))
                .Where(b =>
            {
                for (var p = b.Parent; p != null; p = p.Parent)
                    if (!p.Visible)
                        return false;
                return true;
            }).All(b => !Bounds(b).Intersects(confirm));
        }
    }

    internal bool OrderListLabelled => deployment.OrderListLabelled;

    private string inputField, inputBuffer = "";
    private bool replaceInput;
    private Action<string> inputChanged;
    private Task<string> fieldRequest;
    private Task<string> exportRequest;
    private ScenarioDocument saveDocument;
    private string saveName = "";
    private Task<string> folderRequest, sharedSaveRequest;
    private Task<ScenarioInputFile[]> openFilesRequest;
    private string sharedSaveName;
    private ScenarioLibraryEntry[] library = [];
    private bool libraryAssets, playgroundLibrary, playgroundSaves;
    private string libraryQuery = "";
    private int libraryPage;
    internal bool LoadingLibrary => Find<Panel>("loadDialog").Visible;
    internal int LibraryCount => library.Length;
    internal bool Saving => Find<Panel>("saveDialog").Visible;

    private readonly List<RoutedLegacyButton> nativeButtons = new();
    private readonly ConcurrentQueue<char> textInput = new();
    private EditorMapEntry[] filteredMaps = [];
    private EditorMapAssembly assembly;
    private MapPart? browsingPart;
    private MapPart[] partRows = [];
    private MapPartSource[] sourceRows = [];
    private bool offerNone;
    private int resultCount;
    private EditorMapEntry selectedLegacy;
    private Action pendingLoad;
    private GUILoading loading;
    private bool loadingPresented;
    public bool IsLoading => loading != null;
    internal bool LoadingWasPresented
    {
        get; private set;
    }

    public void BeginLoading(Action action, string message)
    {
        if (IsLoading)
            return;
        CancelPointer();
        actions.Clear();
        searchFocused = false;
        loadingPresented = false;
        pendingLoad = action;
        var g = ecGraphics.Instance();
        loading = new GUILoading
        {
            Standalone = true
        };
        loading.Init(new GUIRect(0, 0, g.screenW, g.screenH));
        loading.SetMessage(message);
        Log("Editor loading screen: " + message);
    }

    private int mapPage;
    private bool legacyMaps, searchFocused;
    private string query = "";
    private Task<string> searchRequest;
    private int MapsPerPage = 15, mapGridWidth = -1;
    private const int MapSlots = ScenarioConfigurationLayout.Slots;
    private readonly Widget root;
    private readonly Button[] buttons;
    private bool layoutDirty = true;
    private LayoutInputs? previousLayout;
    private readonly record struct LayoutInputs(
        int Width,
        int Height,
        int Mode,
        float ScaleX,
        float ScaleY,
        float OffsetX,
        float OffsetY,
        EditorWorkspace Workspace,
        EditorTool Tool,
        int Area,
        int Slot,
        bool Ready,
        bool Configuration,
        bool Save,
        bool Library,
        bool Confirm,
        bool Loading,
        bool Folded,
        bool FolderRequest,
        bool SharedSave,
        bool FilePicker
    );
    private readonly RoutedLegacyButton back;
    private MouseInfo mouse = new()
    {
        Position = new Point(-10000, -10000)
    };
    private Action confirmed;
    private bool disposed;
    public Desktop Desktop
    {
        get;
    }
    public EditorWorkspace Workspace
    {
        get; private set;
    }
    public bool ConfigurationOpen => Find<Panel>("configuration").Visible;
    internal bool Confirming => Find<Panel>("confirm").Visible;
    internal int FilteredMapCount => resultCount;
    internal int VisibleMapCount => Enumerable.Range(0, MapSlots).Count(i => Find<Button>("mapRow" + i).Visible);
    internal string BrowsingPart => legacyMaps ? "Legacy" : browsingPart?.ToString() ?? "Components";
    internal string FactionMode => factions.Mode;
    internal int FactionOptions => factions.OptionCount;

    internal string FactionField(string key) => factions.Fields.GetValueOrDefault(key, "");
    internal string DeploymentMode => deployment.Mode;
    internal int DeploymentOptions => deployment.OptionCount;

    private T Find<T>(string id)
        where T : Widget => ScenarioWidgets.Find<T>(root, id) ?? throw new InvalidDataException("界面缺少 " + id);
    public ScenarioEditorShellUI(CEditState state)
    {
        this.state = state;
        var assembly = typeof(RoutedLegacyButton).Assembly;
        Project.ExtraWidgetAssembliesAndNamespaces.TryGetValue(assembly, out var spaces);
        Project.ExtraWidgetAssembliesAndNamespaces[assembly] = (spaces ?? Array.Empty<string>()).Append(typeof(RoutedLegacyButton).Namespace).Distinct()
            .ToArray();
        var layout = XDocument.Load(GetPath("ui/scenario-editor-shell.xmmp"));
        layout.Descendants().First(e => (string)e.Attribute("Id") == "configurationBoard").Add(XDocument.Load(GetPath("ui/scenario-factions.xmmp")).Root.Element("Panel"));
        var deploymentLayout = XDocument.Load(GetPath("ui/scenario-deployment.xmmp"));
        layout.Descendants().First(e => (string)e.Attribute("Id") == "configurationBoard").Add(deploymentLayout.Root.Element("Panel"));
        layout.Root.Element("Panel").Add(deploymentLayout.Root.Element("LegacyOptionsPanel"));
        layout.Descendants().First(e => (string)e.Attribute("Id") == "deploymentTray").Add(XDocument.Load(GetPath("ui/scenario-deployment-palette.xmmp")).Root.Elements());
        foreach (var element in XDocument.Load(GetPath("ui/scenario-armies.xmmp")).Root.Elements().ToArray())
            layout.Root.Element("Panel").Add(element);
        layout.Descendants().First(e => (string)e.Attribute("Id") == "configurationBoard").Add(XDocument.Load(GetPath("ui/scenario-ordered-roster.xmmp")).Root.Element("Panel"));
        if (ecGraphics.Instance().widthMode == 3)
            foreach (var element in layout.Descendants())
                foreach (var attr in element.Attributes()
                    .Where(a => new[] { "Left", "Top", "Width", "Height", "Spacing", "Margin", "Padding" }.Contains(a.Name.LocalName)))
                    attr.Value = string.Join(",", attr.Value.Split(',').Select(v => int.Parse(v) * 2));
        root = Project.LoadFromXml(layout.ToString(), null, skin.Styles).Root;
        buttons = root.GetChildren(true, null).OfType<Button>().ToArray();
        foreach (string id in new[]
        {
            "contextPlate",
            "statusPlate",
            "sideInfoPlate"
        }

        )
            Find<Panel>(id).Background = skin.HintPlate;
        roster = new(root, action => actions.Enqueue(() =>
        {
            EndFieldInput();
            searchFocused = false;
            action();
        }), BeginFieldInput);
        factions = new ScenarioFactionUI(state, root, action => actions.Enqueue(() =>
        {
            EndFieldInput();
            searchFocused = false;
            action();
        }), BeginFieldInput);
        deployment = new ScenarioDeploymentUI(state, root, action => actions.Enqueue(() =>
        {
            EndFieldInput();
            searchFocused = false;
            action();
        }), BeginFieldInput, () => CloseConfiguration());
        sidebar = new ScenarioArmySidebarUI(state, root, action => actions.Enqueue(() =>
        {
            EndFieldInput();
            searchFocused = false;
            action();
        }), BeginFieldInput);
        foreach (var widget in root.GetChildren(true, null))
            if (widget is LegacyCaption label)
            {
                label.TextColor = new Color(250, 239, 207);
                int size = label.Id is "context" or "status" ? 13 : label.Id is "confirmTitle" or "configurationTitle" ? 16 : 14;
                label.FontSize = (label.FontSize > 0 ? label.FontSize : size) * (ecGraphics.Instance().widthMode == 3 ? 2 : 1);
            }

        Desktop = new Desktop
        {
            Root = root,
            TransformOrigin = Vector2.Zero,
            BoundsFetcher = () =>
            {
                var g = ecGraphics.Instance();
                return new Rectangle((int)g.offsetX, (int)g.offsetY, g.screenW, g.screenH);
            }
        };
        foreach (var (id, mode, icon) in new[]
        {
            ("mapTab", EditorWorkspace.Map, "map"),
            ("countryTab", EditorWorkspace.Countries, "country"),
            ("unitTab", EditorWorkspace.Units, "unit")
        }

        )
        {
            var button = Find<Button>(id);
            var texture = Load("ribbon-" + icon + ".png");
            var ribbon = new NinePatchRegion(texture, new Rectangle(0, 0, texture.Width, texture.Height), new Thickness(0));
            button.Padding = new Thickness(0);
            button.BorderThickness = new Thickness(0);
            button.Background = button.OverBackground = button.FocusedBackground = button.DisabledBackground = ribbon;
            var pixels = new Color[texture.Width * texture.Height];
            texture.GetData(pixels);
            for (int i = 0; i < pixels.Length; i++)
            {
                var c = pixels[i];
                pixels[i] = new Color(c.R * 210 / 255, c.G * 210 / 255, c.B * 210 / 255, c.A);
            }

            var pressed = new Texture2D(texture.GraphicsDevice, texture.Width, texture.Height);
            pressed.SetData(pixels);
            textures.Add(pressed);
            button.PressedBackground = new TextureRegion(pressed);
            var glyph = Load(icon + "-icon.png");
            Find<Image>(icon + "Icon").Renderable = new TextureRegion(glyph);
            button.Click += (_, _) => actions.Enqueue(() => SwitchWorkspace(mode));
        }

        foreach (var control in root.GetChildren(true, null).OfType<RoutedLegacyButton>())
        {
            ((INativeControl)control).Initialize(null);
            nativeButtons.Add(control);
            control.MinHeight = 0;
            control.Padding = new Thickness(0);
            control.BorderThickness = new Thickness(0);
            control.Original.TextSize = 14 * (ecGraphics.Instance().widthMode == 3 ? 2 : 1);
            control.Original.SetTextOffset(0, ecGraphics.Instance().widthMode == 3 ? -2 : -1);
        }

        foreach (var field in root.GetChildren(true, null).OfType<RoutedLegacyButton>().Where(c => c.NormalImage == "options_slider_track.png"))
            foreach (var image in new[]
            {
                field.Original.imageNotPresed,
                field.Original.imagePressed
            }

            )
            {
                if (image == null)
                    continue;
                var track = image.textureRect;
                track.x += track.w * .025f;
                track.w *= .95f;
                track.y += track.h * .25f;
                track.h *= .50f;
                image.SetTextureRect(track);
            }

        back = Find<RoutedLegacyButton>("exit");
        back.Original.imageBackground.SetFlip(true, true, false);
        back.Original.imageBackground.SetHotSpot(0, 0);
        foreach (var glyph in new[]
        {
            back.Original.imageNotPresed,
            back.Original.imagePressed
        }

        )
            glyph?.SetHotSpot(glyph.textureRect.refx - 8, glyph.textureRect.refy + 3);
        if (ecGraphics.Instance().widthMode == 3)
            foreach (var id in new[]
            {
                "exit",
                "configurationToggle",
                "closeConfiguration"
            }

            )
            {
                Find<Button>(id).Width = 40;
                Find<Button>(id).Height = 38;
            }

        var toggle = Find<RoutedLegacyButton>("configurationToggle");
        var corner = toggle.Original.imageBackground;
        corner.SetFlip(false, true, false);
        corner.SetHotSpot(corner.textureRect.refx, 0);
        ecImage EditorGlyph(string name)
        {
            var texture = ecGraphics.Instance().LoadTexture("ui/scenario-editor/" + name);
            texture.SetHd(true);
            glyphTextures.Add(texture);
            float x = ((toggle.Width ?? 32) - texture.w) / 2f;
            float y = ((toggle.Height ?? 30) - texture.h) / 2f;
            return new ecImage(texture, new ecTextureRect(0, 0, texture.w, texture.h, -x, -y));
        }

        toggle.Original.imageNotPresed = EditorGlyph("editor-toggle.png");
        toggle.Original.imagePressed = EditorGlyph("editor-toggle-pressed.png");
        Click("exit", () => state.BackPressed());
        Click("saveScenario", Save);
        Click("saveName", () => BeginFieldInput("saveName", "关卡文件名", saveName, SetSaveName));
        Click("saveCancel", CloseSave);
        Click("saveApply", ApplySave);
        Click("saveExport", Export);
        Click("saveFolder", () => folderRequest = ScenarioStorage.ChooseFolder?.Invoke());
        Click("loadScenario", () => OpenLibrary());
        Click("playground", () => OpenLibrary(true));
        Click("loadCurrent", () => LaunchPlayground());
        Click("loadPlaygroundSaves", () =>
        {
            playgroundSaves = true;
            libraryPage = 0;
            RefreshLibrary();
        });
        Click("loadLocal", () =>
        {
            libraryAssets = false;
            playgroundSaves = false;
            libraryPage = 0;
            RefreshLibrary();
        });
        Click("loadAssets", () =>
        {
            libraryAssets = true;
            playgroundSaves = false;
            libraryPage = 0;
            RefreshLibrary();
        });
        Click("loadExternal", ChooseExternal);
        Click("loadSearch", () => BeginFieldInput("loadSearch", "搜索关卡文件名", libraryQuery, value =>
        {
            libraryQuery = value;
            libraryPage = 0;
            RefreshLibrary();
        }));
        Click("loadPrevious", () =>
        {
            libraryPage--;
            RefreshLibrary();
        });
        Click("loadNext", () =>
        {
            libraryPage++;
            RefreshLibrary();
        });
        Click("loadCancel", CloseLibrary);
        for (int i = 0; i < 5; i++)
        {
            int row = i;
            Click("loadRow" + i, () =>
            {
                int index = libraryPage * 5 + row;
                if (index < library.Length)
                    RequestOpen(library[index].Path);
            });
        }

        Click("configurationToggle", () =>
        {
            if (!CloseConfiguration())
            {
                state.touchInertia.Stop();
                assembly = null;
                selectedLegacy = null;
                browsingPart = null;
                query = "";
                mapPage = 0;
                legacyMaps = state.Document?.RenderMode == MAP_RENDER_MODE.LEGACY;
                Find<Panel>("configuration").Visible = true;
                RefreshMaps();
            }
        });
        Click("closeConfiguration", ApplyConfiguration);
        Click("newScenario", () => ConfirmDiscard(() =>
        {
            state.NewScenario();
            CloseConfiguration();
        }, "基于当前已载入地图新建关卡，清空现有势力与布兵。确定继续吗？", true));
        Click("depTrayFold", () =>
        {
            trayFolded = !trayFolded;
            UpdateLayout();
        });
        Click("resourceBack", () =>
        {
            browsingPart = null;
            query = "";
            mapPage = 0;
            RefreshMaps();
        });
        Click("legacyMaps", () => SetMapKind(true));
        Click("layeredMaps", () => SetMapKind(false));
        ConfigureMapImport();
        Click("mapSearch", BeginSearch, false);
        Click("clearSearch", () => SetQuery(""));
        Click("mapPrevious", () =>
        {
            mapPage--;
            RefreshMaps();
        });
        Click("mapNext", () =>
        {
            mapPage++;
            RefreshMaps();
        });
        for (int i = 0; i < MapSlots; i++)
        {
            int row = i;
            Click("mapRow" + i, () => ChooseMap(row));
        }

        Find<Panel>("shade").Background = new SolidBrush(new Color(0, 0, 0, 145));
        foreach (var label in Find<LegacyOptionsPanel>("configurationBoard").GetChildren(true, null).OfType<LegacyCaption>())
        {
            bool ribbon = false;
            for (var p = label.Parent; p != null; p = p.Parent)
                if (p.Id == "tabs")
                    ribbon = true;
            if (!ribbon)
                label.TextColor = skin.Ink;
        }

        Find<Panel>("confirmShade").Background = new SolidBrush(new Color(0, 0, 0, 65));
        Find<Panel>("saveShade").Background = new SolidBrush(new Color(0, 0, 0, 145));
        foreach (var label in Find<Panel>("saveDialog").GetChildren(true, null).OfType<LegacyCaption>())
            label.TextColor = skin.Ink;
        Find<Panel>("loadShade").Background = new SolidBrush(new Color(0, 0, 0, 145));
        foreach (var label in Find<Panel>("loadDialog").GetChildren(true, null).OfType<LegacyCaption>())
            label.TextColor = skin.Ink;
        Find<Button>("saveFolder").Visible = ScenarioStorage.ChooseFolder != null;
        foreach (var label in Find<Panel>("confirm").GetChildren(true, null).OfType<LegacyCaption>())
            label.TextColor = skin.Ink;
        foreach (var label in Find<LegacyOptionsPanel>("deploymentTray").GetChildren(true, null).OfType<LegacyCaption>())
            label.TextColor = skin.Ink;
        Find<Button>("confirmYes").Click += (_, _) => actions.Enqueue(() =>
        {
            Find<Panel>("confirm").Visible = false;
            var action = confirmed;
            confirmed = null;
            action?.Invoke();
        });
        Find<Button>("confirmNo").Click += (_, _) => actions.Enqueue(() =>
        {
            Find<Panel>("confirm").Visible = false;
            confirmed = null;
        });
        Refresh();
        UpdateLayout();
    }

    private void Click(string id, Action action, bool blur = true) => Find<Button>(id).Click += (_, _) => actions.Enqueue(() =>
    {
        if (blur)
        {
            searchFocused = false;
            EndFieldInput();
        }

        GUIButton.PlayClickSound?.Invoke();
        action();
    });
    public bool CloseConfiguration()
    {
        if (roster.Open)
        {
            EndFieldInput();
            roster.Cancel();
            Refresh();
            return true;
        }

        if (Find<Panel>("confirm").Visible)
        {
            Find<Panel>("confirm").Visible = false;
            confirmed = null;
            return true;
        }

        if (!ConfigurationOpen)
            return false;
        EndFieldInput();
        factions.Cancel();
        Find<Panel>("configuration").Visible = false;
        searchFocused = false;
        CancelPointer();
        deployment.ResetView();
        UpdateLayout();
        return true;
    }

    private void SetMapKind(bool legacy)
    {
        legacyMaps = legacy;
        browsingPart = null;
        query = "";
        mapPage = 0;
        RefreshMaps();
    }

    private void SetQuery(string value)
    {
        query = value.Length > 80 ? value[..80] : value;
        mapPage = 0;
        RefreshMaps();
    }

    private void RefreshMaps()
    {
        layoutDirty = true;
        if (legacyMaps)
        {
            filteredMaps = catalog.Search(true, query);
            resultCount = filteredMaps.Length;
        }
        else
        {
            assembly ??= new EditorMapAssembly(catalog, g_Scene.DocumentMap?.Document);
            if (browsingPart is { } part)
            {
                sourceRows = assembly.Options(part, query);
                offerNone = part is not (MapPart.Geometry or MapPart.Background) && (query.Length == 0 || "不使用 none".Contains(query, StringComparison.OrdinalIgnoreCase));
                resultCount = sourceRows.Length + (offerNone ? 1 : 0);
            }
            else
            {
                partRows = EditorMapAssembly.Parts
                    .Where(p => (EditorMapAssembly.Title(p) + " " + p).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                resultCount = partRows.Length;
            }
        }

        int pages = Math.Max(1, (resultCount + MapsPerPage - 1) / MapsPerPage);
        mapPage = Math.Clamp(mapPage, 0, pages - 1);
        for (int i = 0; i < MapSlots; i++)
        {
            var button = Find<RoutedLegacyButton>("mapRow" + i);
            int index = mapPage * MapsPerPage + i;
            button.Visible = i < MapsPerPage && index < resultCount;
            if (!button.Visible)
                continue;
            string caption;
            if (legacyMaps)
                caption = (filteredMaps[index] == selectedLegacy ? "已选 · " : "") + filteredMaps[index].Name;
            else if (browsingPart == null)
            {
                var role = partRows[index];
                caption = EditorMapAssembly.Title(role) + "：" + (assembly[role]?.Name ?? "不使用");
            }
            else
                caption = offerNone && index == 0 ? "不使用此分项" : sourceRows[index - (offerNone ? 1 : 0)].Name;
            button.Original.SetText(caption);
            while (caption.Length > 1 && button.Original.text.GetStringWidth(0, true) * button.Original.TextRenderScale > (button.Width ?? 308) - 20)
            {
                caption = caption[..^1];
                button.Original.SetText(caption + "…");
            }
        }

        Find<RoutedLegacyButton>("legacyMaps").Original.greyValue = legacyMaps ? 1 : .65f;
        Find<RoutedLegacyButton>("layeredMaps").Original.greyValue = legacyMaps ? .65f : 1;
        var search = Find<RoutedLegacyButton>("mapSearch").Original;
        string placeholder = legacyMaps ? "搜索地图…" : browsingPart.HasValue ? "搜索资源…" : "搜索分项…";
        string display = query.Length == 0 ? (searchFocused ? "输入名称或 ID…" : placeholder) : query;
        var measured = new ecText(g_FontHt);
        measured.SetText(display);
        while (display.Length > 1 && measured.GetStringWidth(0, true) * search.TextRenderScale > (Find<Button>("mapSearch").Width ?? 270) - 24)
        {
            display = display[1..];
            measured.SetText(display);
        }

        search.SetText(display + (searchFocused ? "|" : ""));
        search.SetTextColor(new Color(250, 239, 207).PackedValue);
        Find<LegacyCaption>("mapPage").Text = $"{mapPage + 1} / {pages} · {resultCount} 项";
        Find<LegacyCaption>("mapEmpty").Visible = resultCount == 0;
        Find<Button>("resourceBack").Visible = !legacyMaps && browsingPart.HasValue;
        Find<LegacyCaption>("compositionHint").Visible = Workspace == EditorWorkspace.Map && !legacyMaps;
        Find<LegacyCaption>("compositionHint").Text = browsingPart is { } selectedPart ? EditorMapAssembly.Title(selectedPart) : "右下勾应用组合";
        Find<Button>("mapPrevious").Enabled = mapPage > 0;
        Find<Button>("mapNext").Enabled = mapPage + 1 < pages;
    }

    private void ChooseMap(int row)
    {
        int index = mapPage * MapsPerPage + row;
        if (index >= resultCount)
            return;
        if (!legacyMaps)
        {
            if (browsingPart == null)
                browsingPart = partRows[index];
            else
            {
                if (offerNone && index == 0)
                    assembly.Clear(browsingPart.Value);
                else
                    assembly.Select(sourceRows[index - (offerNone ? 1 : 0)]);
                browsingPart = null;
            }

            query = "";
            mapPage = 0;
            RefreshMaps();
            return;
        }

        selectedLegacy = filteredMaps[index];
        RefreshMaps();
        ShowStatus("已选择地图；点击右下勾后加载。");
    }

    private void ApplyConfiguration()
    {
        if (Workspace == EditorWorkspace.Countries)
        {
            if (factions.Apply())
                CloseConfiguration();
            return;
        }

        if (Workspace == EditorWorkspace.Units)
        {
            CloseConfiguration();
            return;
        }

        if (legacyMaps)
        {
            if (selectedLegacy == null || state.Document?.RenderMode == MAP_RENDER_MODE.LEGACY
                && state.Document.MapId == selectedLegacy.MapId && state.Document.MapDefinition == selectedLegacy.Definition)
            {
                CloseConfiguration();
                return;
            }

            var entry = selectedLegacy;
            ConfirmDiscard(() => BeginLoading(() =>
            {
                state.OpenMap(entry);
                CloseConfiguration();
            }, "正在载入地图…"), "切换地图将重置地块开关、势力和布兵。\n确定继续吗？", true);
            return;
        }

        if (assembly?.Changed != true)
        {
            CloseConfiguration();
            return;
        }

        void Apply()
        {
            BeginLoading(() =>
            {
                state.ApplyMapAssembly(assembly);
                CloseConfiguration();
            }, "正在应用地图组合…");
        }

        bool geometryChanges = g_Scene.DocumentMap?.Document.TopologyId != assembly[MapPart.Geometry].Topology;
        if (geometryChanges)
            ConfirmDiscard(Apply, "切换地图将重置地块开关、势力和布兵。\n确定继续吗？", true);
        else
            Apply();
    }

    private void BeginSearch()
    {
        searchFocused = true;
        RefreshMaps();
#if ANDROID
        searchRequest = KeyboardInput.Show("搜索地图", "输入地图名称或 ID", query);
#endif
    }

    public void TextEntered(char value) => textInput.Enqueue(value);
    private void BeginFieldInput(string id, string title, string value, Action<string> changed)
    {
        EndFieldInput();
        searchFocused = false;
        inputField = id;
        inputBuffer = value;
        inputChanged = changed;
        replaceInput = true;
#if ANDROID
        fieldRequest = KeyboardInput.Show(title, "请输入内容", value);
#endif
        ShowStatus(title + " · 可输入；回车结束编辑");
    }

    private void EndFieldInput()
    {
        layoutDirty = true;
        inputField = null;
        inputChanged = null;
        replaceInput = false;
    }

    public bool HandleNestedBack()
    {
        if (sharedSaveRequest != null || folderRequest != null || openFilesRequest != null)
            return true;
        if (Confirming)
            return false;
        if (inputChanged != null)
        {
            EndFieldInput();
            return true;
        }

        if (Saving)
        {
            CloseSave();
            return true;
        }

        if (LoadingLibrary)
        {
            CloseLibrary();
            return true;
        }

        if (roster.Open)
        {
            roster.Back();
            Refresh();
            return true;
        }

        return ConfigurationOpen && (Workspace == EditorWorkspace.Countries && factions.Back() || Workspace == EditorWorkspace.Units && deployment.Back());
    }

    public bool KeyDown(int key)
    {
        layoutDirty = true;
        if (IsLoading || Confirming)
            return true;
        if (inputChanged != null)
        {
            bool ctrl = Keyboard.GetState().IsKeyDown(Keys.LeftControl) || Keyboard.GetState().IsKeyDown(Keys.RightControl);
            if (ctrl && key == (int)Keys.A)
                replaceInput = true;
            else if (key == (int)Keys.Back)
            {
                if (replaceInput)
                    inputBuffer = "";
                else if (inputBuffer.Length > 0)
                    inputBuffer = inputBuffer[..^(inputBuffer.Length > 1 && char.IsSurrogatePair(inputBuffer, inputBuffer.Length - 2) ? 2 : 1)];
                replaceInput = false;
                inputChanged(inputBuffer);
            }
            else if (key == (int)Keys.Enter || key == (int)Keys.Tab)
                EndFieldInput();
            return true;
        }

        if (Saving || LoadingLibrary)
            return true;
        if (!searchFocused || !ConfigurationOpen)
            return false;
        if (key == (int)Keys.Back && query.Length > 0)
        {
            int size = query.Length > 1 && char.IsSurrogatePair(query, query.Length - 2) ? 2 : 1;
            SetQuery(query[..^size]);
        }

        if (key == (int)Keys.Enter)
        {
            searchFocused = false;
            RefreshMaps();
        }

        return true;
    }

    private Texture2D Load(string name)
    {
        using var stream = File.OpenRead(GetPath("ui/scenario-editor/" + name));
        var texture = Texture2D.FromStream(ecGraphics.Instance().device, stream);
        textures.Add(texture);
        return texture;
    }

    private void SwitchWorkspace(EditorWorkspace mode)
    {
        EndFieldInput();
        roster.Cancel();
        searchFocused = false;
        Workspace = mode;
        state.UseTool(EditorTool.Select);
        Refresh();
        ShowStatus(mode switch
        {
            EditorWorkspace.Countries => "势力 · 添加、编辑或选择当前势力",
            EditorWorkspace.Units => "布置 · 放兵沿用目标地块归属",
            _ => "选图 · 拖动平移，滚轮或双指缩放"
        });
        Log("Editor workspace: " + mode);
    }

    public void Refresh()
    {
        layoutDirty = true;
        foreach (var (id, mode) in new[]
        {
            ("mapTab", EditorWorkspace.Map),
            ("countryTab", EditorWorkspace.Countries),
            ("unitTab", EditorWorkspace.Units)
        }

        )
        {
            var button = Find<Button>(id);
            button.Top = mode == Workspace ? 0 : ecGraphics.Instance().widthMode == 3 ? -8 : -4;
            button.Opacity = mode == Workspace ? 1 : .78f;
        }

        string name = Workspace switch
        {
            EditorWorkspace.Countries => "势力",
            EditorWorkspace.Units => "布置",
            _ => "选图"
        };
        Find<Panel>("mapSettings").Visible = Workspace == EditorWorkspace.Map;
        Find<Button>("newScenario").Visible = Workspace == EditorWorkspace.Map;
        Find<Panel>("factionSettings").Visible = Workspace == EditorWorkspace.Countries;
        Find<Panel>("deploymentSettings").Visible = Workspace == EditorWorkspace.Units;
        deployment.Refresh();
        sidebar.Refresh();
        factions.Refresh();
        Find<LegacyCaption>("compositionHint").Visible = Workspace == EditorWorkspace.Map && !legacyMaps;
        Find<Button>("resourceBack").Visible = Workspace == EditorWorkspace.Map && !legacyMaps && browsingPart.HasValue;
        Find<LegacyCaption>("context").Text = state.Document == null
            ? "关卡编辑器"
            : $"{name} · {state.Document.Enabled.Length} 地块 · {state.Document.Countries.Count()} 势力"
            + (state.SelectedCountry == "" || Workspace != EditorWorkspace.Countries && state.ActiveTool != EditorTool.Owner ? "" : " · 当前 " + state.SelectedCountry)
            + (state.Document.Dirty ? " · 未保存" : "");
    }

    public void RefreshSelection()
    {
        layoutDirty = true;
        int id = state.SelectedAreaId;
        var area = state.Document?.Area(id);
        if (id >= 0)
            ShowStatus($"地块 #{id} · {(string)area?.Attribute("country") ?? "未分配"}");
        deployment.Refresh();
    }

    public void RefreshActiveCard() => Refresh();
    public void ShowArmySidebar() => sidebar.Show();
    public void OpenDeploymentCatalog()
    {
        Find<Panel>("configuration").Visible = true;
        SwitchWorkspace(EditorWorkspace.Units);
        deployment.OpenUnitCatalog();
    }

    internal void OpenRoster(string title, IEnumerable<OrderedRosterDraft.Entry> entries, IEnumerable<string> selected, Action<string[]> apply)
    {
        EndFieldInput();
        CancelPointer();
        roster.Begin(title, entries, selected, apply);
        UpdateLayout();
    }

    public void OpenDeploymentAdvanced()
    {
        Find<Panel>("configuration").Visible = true;
        SwitchWorkspace(EditorWorkspace.Units);
        deployment.OpenAdvanced();
    }

    public void CloseDeploymentAdvanced() => deployment.CloseAdvanced();
    public void OpenUnitBuffCatalog()
    {
        if (state.Document?.Runtime.Area(state.SelectedAreaId)?.Armies.ElementAtOrDefault(state.TargetArmySlot) == null)
            return;
        EndFieldInput();
        searchFocused = false;
        state.touchInertia.Stop();
        Workspace = EditorWorkspace.Units;
        Find<Panel>("configuration").Visible = true;
        deployment.OpenUnitBuffCatalog();
        Refresh();
        UpdateLayout();
    }

    public void ShowStatus(string text)
    {
        var label = Find<LegacyCaption>("status");
        if (label.Text == text)
            return;
        label.Text = text;
        layoutDirty = true;
    }

    public void Save()
    {
        if (state.Document == null || IsLoading || Confirming || exportRequest != null)
            return;
        EndFieldInput();
        searchFocused = false;
        CancelPointer();
        state.touchInertia.Stop();
        if (saveDocument != state.Document)
        {
            saveDocument = state.Document;
            saveName = "scenario-" + DateTime.Now.ToString("MMdd-HHmm");
        }

        Find<Panel>("saveDialog").Visible = true;
        SetSaveName(saveName);
        RefreshSaveDestination();
        UpdateLayout();
    }

    private void RefreshSaveDestination() => Find<LegacyCaption>("saveDestination").Text = ScenarioStorage.FolderLabel is { } folder
        ? "保存目录：" + folder + "（同时保留应用内副本）"
        : ScenarioStorage.ChooseFolder != null ? "首次保存会请求选择可见文件夹并授权；也可用下方按钮提前设置。" : "应用内保存；可从“加载 / 本地保存”打开。目录：" + DocumentFilePath;
    private void SetSaveName(string value)
    {
        saveName = value;
        Find<RoutedLegacyButton>("saveName").Original.SetText(value);
    }

    private void CloseSave()
    {
        EndFieldInput();
        Find<Panel>("saveDialog").Visible = false;
        UpdateLayout();
    }

    private bool ValidSaveName()
    {
        try
        {
            ScenarioDocument.ValidateSaveName(saveName);
            return true;
        }
        catch (InvalidDataException ex)
        {
            ShowStatus(ex.Message);
            return false;
        }
    }

    private void ApplySave()
    {
        if (!ValidSaveName())
            return;
        string name = saveName;
        if (ScenarioStorage.WriteFolder != null)
        {
            void WriteShared()
            {
                try
                {
                    sharedSaveName = name;
                    sharedSaveRequest = ScenarioStorage.WriteFolder(ScenarioStorage.SaveFiles(state.Document, name));
                }
                catch (Exception ex)
                {
                    ShowStatus("保存失败：" + ex.Message);
                }
            }

            ConfirmDiscard(WriteShared, "保存到所选文件夹，同时保留应用内副本；外部同名文件会覆盖。确定保存吗？", true);
            return;
        }

        void Write()
        {
            if (state.Save(name))
                CloseSave();
        }

        if (File.Exists(GetDocumentPath(name + ".xml")) || File.Exists(GetDocumentPath(name + ".bin")))
            ConfirmDiscard(Write, "同名关卡 XML / BIN 已存在，确定覆盖吗？", true);
        else
            Write();
    }

    private void Export()
    {
        if (!ValidSaveName() || exportRequest != null)
            return;
        try
        {
            string name = saveName;
            byte[] bytes = ScenarioExport.Build(state.Document, name);
#if ANDROID
            exportRequest = ScenarioExport.PickDestination?.Invoke(name + ".zip", bytes)
                ?? throw new InvalidOperationException("系统文件选择器尚未就绪");
#else
            var dialog = new FileDialog(FileDialogMode.SaveFile)
            {
                Title = "导出关卡 ZIP",
                FilePath = Path.Combine(DocumentFilePath, name + ".zip")
            };
            dialog.Closed += (_, _) => actions.Enqueue(() =>
            {
                if (dialog.Result != true)
                    return;
                string path = dialog.FilePath;
                void Write()
                {
                    try
                    {
                        File.WriteAllBytes(path, bytes);
                        CloseSave();
                        ShowStatus("已导出：" + path);
                        Log("Scenario editor exported: " + path);
                    }
                    catch (Exception ex)
                    {
                        ShowStatus("导出失败：" + ex.Message);
                    }
                }

                if (File.Exists(path))
                    ConfirmDiscard(Write, "目标文件已存在，确定覆盖吗？", true);
                else
                    Write();
            });
            dialog.ShowModal(Desktop);
#endif
        }
        catch (Exception ex)
        {
            ShowStatus("导出失败：" + ex.Message);
        }
    }

    private void OpenLibrary(bool playground = false, bool mapEntrances = false)
    {
        if (IsLoading)
            return;
        EndFieldInput();
        CancelPointer();
        state.touchInertia.Stop();
        libraryPage = 0;
        libraryQuery = "";
        choosingMapEntrance = mapEntrances;
        playgroundLibrary = playground;
        playgroundSaves = false;
        if (!mapEntrances)
            libraryAssets = true;
        Find<LegacyCaption>("loadTitle").Text = mapEntrances ? "选择地图入口文件" : playground ? "Playground · 独立试运行" : "导入关卡 · 选择来源";
        foreach (string control in new[] { "loadLocal", "loadAssets", "loadExternal" })
            Find<Button>(control).Visible = !mapEntrances;
        Find<Button>("loadCurrent").Visible = Find<Button>("loadPlaygroundSaves").Visible = playground;
        Find<Button>("loadCurrent").Enabled = state.Ready;
        Find<LegacyCaption>("loadHint").Text = mapEntrances ? "选择一个入口；配套资源相对此文件所在目录。" : playground ? "独立存档，无勋章奖励，不记录通关。AI 全开时由首个势力试玩。" : "内置关卡可直接编辑；外部选择 XML 和配套 BIN，或 ZIP。";
        Find<Panel>("loadDialog").Visible = true;
        RefreshLibrary();
        UpdateLayout();
    }

    private void CloseLibrary()
    {
        EndFieldInput();
        Find<Panel>("loadDialog").Visible = false;
        if (choosingMapEntrance)
        {
            choosingMapEntrance = false;
            EditorMapImport.ReleaseFiles(pendingMapFiles);
            pendingMapFiles = null;
            mapEntrances = [];
        }
        UpdateLayout();
    }

    private void RefreshLibrary()
    {
        try
        {
            library = choosingMapEntrance ? mapEntrances
                .Where(name => name.Contains(libraryQuery, StringComparison.OrdinalIgnoreCase))
                .Select(name => new ScenarioLibraryEntry(name, name)).ToArray()
                : playgroundSaves ? Enumerable.Range(0, 7)
                .Select(i => new ScenarioLibraryEntry("playground/game" + i + ".sav", i == 6 ? "Playground · 自动存档" : "Playground · 存档 " + (i + 1)))
                .Where(e => File.Exists(GetDocumentPath(e.Path)) && e.Title.Contains(libraryQuery, StringComparison.OrdinalIgnoreCase))
                .ToArray() : ScenarioStorage.List(libraryAssets, libraryQuery);
        }
        catch (Exception ex)
        {
            library = [];
            ShowStatus("读取关卡列表失败：" + ex.Message);
        }

        int pages = Math.Max(1, (library.Length + 4) / 5);
        libraryPage = Math.Clamp(libraryPage, 0, pages - 1);
        Find<LegacyCaption>("loadPage").Text = $"{libraryPage + 1} / {pages} · {library.Length} 个" + (choosingMapEntrance ? "入口" : "关卡");
        Find<Button>("loadPrevious").Enabled = libraryPage > 0;
        Find<Button>("loadNext").Enabled = libraryPage + 1 < pages;
        Find<RoutedLegacyButton>("loadSearch").Original.SetText(libraryQuery == "" ? "搜索文件名…" : libraryQuery);
        foreach (var (id, active) in new[]
        {
            ("loadLocal", !libraryAssets),
            ("loadAssets", libraryAssets)
        }

        )
            Find<RoutedLegacyButton>(id).Original.greyValue = active ? 1 : .55f;
        for (int i = 0; i < 5; i++)
        {
            var row = Find<RoutedLegacyButton>("loadRow" + i);
            int index = libraryPage * 5 + i;
            row.Visible = index < library.Length;
            if (row.Visible)
            {
                string title = library[index].Title;
                row.Original.SetText(title.Length > 40 ? "…" + title[^39..] : title);
            }
        }
    }

    private void RequestOpen(string path, bool useCurrentMap = false)
    {
        if (choosingMapEntrance)
        {
            ImportChosenEntrance(path);
            return;
        }
        if (playgroundLibrary)
        {
            LaunchPlayground(path, playgroundSaves);
            return;
        }

        ConfirmDiscard(() =>
        {
            CloseLibrary();
            CloseConfiguration();
            BeginLoading(() =>
            {
                if (useCurrentMap)
                    state.ImportScenarioOnCurrentMap(path);
                else
                    state.Open(path);
            }, useCurrentMap ? "正在将关卡导入当前地图…" : "正在载入关卡…");
        }, "加载关卡将丢弃当前未保存的修改，确定继续吗？");
    }

    private void LaunchPlayground(string path = null, bool saved = false)
    {
        CloseLibrary();
        CloseConfiguration();
        BeginLoading(() => state.StartPlayground(path, saved), "正在准备 Playground…");
    }

    private void ChooseExternal()
    {
#if ANDROID
        openFilesRequest = ScenarioStorage.ChooseFiles?.Invoke();
#else
        var dialog = new FileDialog(FileDialogMode.OpenFile)
        {
            Title = "Import scenario XML / BIN / ZIP",
            FilePath = DocumentFilePath
        };
        dialog.Closed += (_, _) => actions.Enqueue(() =>
        {
            if (dialog.Result != true)
                return;
            try
            {
                string path = dialog.FilePath;
                if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    path = ScenarioStorage.Import([new(Path.GetFileName(path), File.ReadAllBytes(path))]);
                else
                    path = ScenarioStorage.ResolveExternalScenario(path);
                RequestOpen(path, useCurrentMap: true);
            }
            catch (Exception ex)
            {
                ShowStatus("导入失败：" + ex.Message);
            }
        });
        dialog.ShowModal(Desktop);
#endif
    }

    public void ConfirmDiscard(Action action, string message = "有未保存的修改，确定丢弃并返回吗？", bool force = false)
    {
        if (!force && state.Document?.Dirty != true)
        {
            action();
            return;
        }

        CancelPointer();
        confirmed = action;
        Find<LegacyCaption>("confirmMessage").Text = message;
        Find<Panel>("confirm").Visible = true;
    }

    internal int LayoutPasses
    {
        get; private set;
    }

    private void UpdateLayout()
    {
        var g = ecGraphics.Instance();
        var current = new LayoutInputs(
            g.screenW,
            g.screenH,
            g.widthMode,
            g.layoutToScreenMultiplier[0],
            g.layoutToScreenMultiplier[1],
            g.offsetX,
            g.offsetY,
            Workspace,
            state.ActiveTool,
            state.SelectedAreaId,
            state.TargetArmySlot,
            state.Ready,
            ConfigurationOpen,
            Saving,
            LoadingLibrary,
            Confirming,
            IsLoading,
            trayFolded,
            folderRequest != null,
            sharedSaveRequest != null,
            openFilesRequest != null
        );
        if (!layoutDirty && previousLayout == current)
            return;
        // Consume before updating: nested refreshes may invalidate the next pass.
        layoutDirty = false;
        previousLayout = current;
        LayoutPasses++;
        Desktop.Scale = new Vector2(g.layoutToScreenMultiplier[0], g.layoutToScreenMultiplier[1]);
        int layoutUnit = g.widthMode == 3 ? 2 : 1;
        var configurationBoard = Find<LegacyOptionsPanel>("configurationBoard");
        configurationBoard.Width = g.screenW;
        configurationBoard.Height = g.screenH;
        configurationBoard.FullBleed = true;
        int width = g.screenW / layoutUnit - 40, height = g.screenH / layoutUnit - 92;
        foreach (string id in new[]
        {
            "mapSettings",
            "factionSettings",
            "deploymentSettings"
        }

        )
            ScenarioConfigurationLayout.Place(root, id, 20, 52, width, height);
        ScenarioConfigurationLayout.Place(root, "tabs", 20, 0, 180, 48);
        foreach (string tab in new[]
        {
            "mapTab",
            "countryTab",
            "unitTab"
        }

        )
        {
            Find<Widget>(tab).Height = 46 * layoutUnit;
        }

        var title = Find<LegacyCaption>("configurationTitle");
        title.HorizontalAlignment = HorizontalAlignment.Left;
        title.Centered = true;
        ScenarioConfigurationLayout.Place(root, "configurationTitle", g.screenW / layoutUnit / 2 - 100, 10, 200, 24);
        ScenarioConfigurationLayout.Place(root, "compositionHint", g.screenW / layoutUnit / 2 - 100, 34, 200, 14);
        Find<LegacyCaption>("compositionHint").Centered = true;
        Find<LegacyCaption>("compositionHint").FontSize = 10 * layoutUnit;
        // Header and footer belong to the configuration screen; map-side HUD is hidden.
        foreach (string id in new[]
        {
            "configurationToggle",
            "saveScenario",
            "loadScenario",
            "playground",
            "exit",
            "contextFrame",
            "statusFrame"
        }

        )
            Find<Widget>(id).Visible = !ConfigurationOpen;
        ScenarioConfigurationLayout.Place(root, "newScenario", g.screenW / layoutUnit - 124, 10, 100, 22);
        ScenarioConfigurationLayout.Place(root, "resourceBack", g.screenW / layoutUnit - 124, 36, 100, 22);
        ScenarioConfigurationLayout.Place(root, "closeConfiguration", 0, 0, 32, 30);
        Find<Widget>("closeConfiguration").Left = 0;
        Find<Widget>("closeConfiguration").Top = 0;
        ScenarioConfigurationLayout.Place(root, "mapRows", 0, 54, width, height - 54);
        int mapSize = ScenarioConfigurationLayout.Grid(root, "mapRow", width, height - 54, 0, 28);
        ScenarioConfigurationLayout.Pager(root, "mapPrevious", "mapPage", "mapNext", width, height);
        ScenarioConfigurationLayout.Place(root, "mapSearch", 0, 26, width - 36, 22);
        ScenarioConfigurationLayout.Place(root, "clearSearch", width - 30, 26, 30, 22);
        ScenarioConfigurationLayout.Place(root, "legacyMaps", 0, 0, width / 4 - 6, 22);
        ScenarioConfigurationLayout.Place(root, "layeredMaps", width / 4, 0, width / 4 - 6, 22);
        ScenarioConfigurationLayout.Place(root, "importMap", width / 2, 0, width / 4 - 6, 22);
        ScenarioConfigurationLayout.Place(root, "mapTemplates", width * 3 / 4, 0, width / 4 - 6, 22);
        if (mapSize != MapsPerPage || mapGridWidth != width)
        {
            MapsPerPage = mapSize;
            mapGridWidth = width;
            if (ConfigurationOpen && Workspace == EditorWorkspace.Map)
                RefreshMaps();
        }

        factions.Layout(width, height);
        deployment.LayoutConfiguration(width, height);
        roster.Layout(width, height);
        if (roster.Open)
            foreach (string id in new[]
            {
                "mapSettings",
                "factionSettings",
                "deploymentSettings"
            }

            )
                Find<Widget>(id).Visible = false;
        else
        {
            Find<Widget>("mapSettings").Visible = Workspace == EditorWorkspace.Map;
            Find<Widget>("factionSettings").Visible = Workspace == EditorWorkspace.Countries;
            Find<Widget>("deploymentSettings").Visible = Workspace == EditorWorkspace.Units;
        }

        int sideInset = Find<Panel>("armySidebar").Visible ? (Find<Panel>("armySidebar").Width ?? 150) + 16 : 8;
        int frameUnit = g.widthMode == 3 ? 2 : 1;
        // HUD anchors depend only on the viewport, never on the dock/sidebar visibility.
        var contextFrame = Find<Panel>("contextFrame");
        contextFrame.HorizontalAlignment = HorizontalAlignment.Left;
        contextFrame.VerticalAlignment = VerticalAlignment.Top;
        contextFrame.Margin = new Thickness(0);
        contextFrame.Left = 164 * frameUnit;
        contextFrame.Top = 26 * frameUnit;
        contextFrame.Width = Math.Max(80 * frameUnit, g.screenW - 204 * frameUnit);
        var statusFrame = Find<Panel>("statusFrame");
        statusFrame.VerticalAlignment = VerticalAlignment.Top;
        statusFrame.HorizontalAlignment = HorizontalAlignment.Left;
        statusFrame.Margin = new Thickness(0);
        statusFrame.Left = 268 * frameUnit;
        statusFrame.Top = 2 * frameUnit;
        statusFrame.Width = Math.Max(80 * frameUnit, Math.Min(240 * frameUnit, g.screenW - 312 * frameUnit));
        Find<LegacyCaption>("status").FontSize = 9 * frameUnit;
        Find<LegacyCaption>("status").Centered = false;
        Find<LegacyCaption>("status").Width = null;
        Find<Panel>("statusPlate").MaxWidth = statusFrame.Width;
        Find<LegacyCaption>("status").MaxWidth = statusFrame.Width - 14 * frameUnit;
        Find<LegacyCaption>("status").Wrap = true;
        Find<LegacyCaption>("context").FontSize = 9 * frameUnit;
        Find<LegacyCaption>("context").MaxWidth = contextFrame.Width - 14 * frameUnit;
        Find<LegacyCaption>("context").Wrap = false;
        bool confirming = Find<Panel>("confirm").Visible;
        Find<LegacyOptionsPanel>("deploymentTray").Visible = !ConfigurationOpen && !Saving && !LoadingLibrary && !confirming && !IsLoading && state.ActiveTool != EditorTool
            .Select;
        var tray = Find<LegacyOptionsPanel>("deploymentTray");
        int unit = g.widthMode == 3 ? 2 : 1;
        deployment.LayoutPalette(trayFolded);
        Find<Panel>("depTrayBody").Visible = !trayFolded;
        Find<RoutedLegacyButton>("depTrayFold").Original.SetText(trayFolded ? "+" : "-");
        if (trayMoved)
        {
            tray.Left = Math.Clamp(tray.Left, 0, Math.Max(0, g.screenW - (tray.Width ?? 0)));
            tray.Top = Math.Clamp(tray.Top, 0, Math.Max(0, g.screenH - (tray.Height ?? 0)));
        }

        sidebar.Refresh();
        var armyPanel = Find<Panel>("armySidebar");
        bool dockVisible = tray.Visible && state.ActiveTool == EditorTool.Unit;
        armyPanel.VerticalAlignment = dockVisible ? VerticalAlignment.Top : VerticalAlignment.Center;
        armyPanel.Top = dockVisible ? Math.Max(8 * unit, (g.screenH - (tray.Height ?? 0) - (armyPanel.Height ?? 0)) / 2) : 0;
        factions.InputEnabled(!confirming && !Saving && !LoadingLibrary && !IsLoading && ConfigurationOpen && Workspace == EditorWorkspace.Countries);
        foreach (var button in buttons)
        {
            bool belongsToConfirm = false, belongsToSave = false, belongsToLoad = false, belongsToRoster = false;
            for (var parent = button.Parent; parent != null; parent = parent.Parent)
            {
                if (parent.Id == "confirm")
                    belongsToConfirm = true;
                if (parent.Id == "saveDialog")
                    belongsToSave = true;
                if (parent.Id == "loadDialog")
                    belongsToLoad = true;
                if (parent.Id == "orderedRoster")
                    belongsToRoster = true;
            }

            bool category = button.Id is "mapTab" or "countryTab" or "unitTab";
            button.ReadOnly = sharedSaveRequest != null || folderRequest != null || openFilesRequest != null
                || (confirming ? !belongsToConfirm : LoadingLibrary ? !belongsToLoad : Saving ? !belongsToSave : roster.Open && !belongsToRoster && !category);
        }

        Desktop.UpdateLayout();
    }

    public void ApplyCameraPadding()
    {
        if (!state.Ready)
            return;
        var camera = g_Scene.camera;
        int unit = ecGraphics.Instance().widthMode == 3 ? 2 : 1;
        float right = Find<Panel>("armySidebar").Visible ? (Find<Panel>("armySidebar").Width ?? 150) + 24 * unit : 12;
        float top = 44 * unit, bottom = (Find<LegacyOptionsPanel>("deploymentTray").Visible && !trayFolded ? 74 : 40) * unit;
        if (camera.viewPadding[0] == 12 && camera.viewPadding[1] == top && camera.viewPadding[2] == right && camera.viewPadding[3] == bottom)
            return;
        bool overview = camera.centerAtMinimumScale && camera.scale <= camera.MinimumScale * 1.001f;
        camera.SetViewPadding(12, top, right, bottom);
        // Keep the fitted overview inside the unobscured viewport; preserve zoom when editing close up.
        camera.SetPosAndScale(camera.centerPos[0], camera.centerPos[1], overview ? camera.MinimumScale : camera.scale);
    }

    private static Point Physical(float x, float y)
    {
        var g = ecGraphics.Instance();
        return new(
            (int)MathF.Round(g.offsetX + x * g.layoutToScreenMultiplier[0]),
            (int)MathF.Round(g.offsetY + y * g.layoutToScreenMultiplier[1])
        );
    }

    public bool IsOverUI(float x, float y)
    {
        if (IsLoading || Saving || LoadingLibrary || Find<Panel>("confirm").Visible || ConfigurationOpen)
            return true;
        UpdateLayout();
        for (var hit = root.HitTest(Physical(x, y)); hit != null; hit = hit.Parent)
            if (hit is Button || hit.Id is "deploymentTray" or "armySidebar")
                return true;
        return false;
    }

    /// <summary>One immutable UI mask for a stroke; sampling must never rebuild the layout.</summary>
    public Func<Vector2, bool> CaptureBrushBlocker()
    {
        UpdateLayout();
        if (IsLoading || Saving || LoadingLibrary || Confirming || ConfigurationOpen)
            return _ => true;
        var rectangles = new List<Rectangle>();
        foreach (var widget in root.GetChildren(true, null).Where(w => w is Button || w.Id is "deploymentTray" or "armySidebar"))
        {
            bool visible = true;
            for (var parent = widget; parent != null; parent = parent.Parent)
                visible &= parent.Visible;
            if (!visible)
                continue;
            var a = widget.ToGlobal(Vector2.Zero);
            var b = widget.ToGlobal(new Vector2(widget.Bounds.Width, widget.Bounds.Height));
            rectangles.Add(new((int)MathF.Floor(a.X), (int)MathF.Floor(a.Y), (int)MathF.Ceiling(b.X - a.X), (int)MathF.Ceiling(b.Y - a.Y)));
        }

        int width = ecGraphics.Instance().screenW, height = ecGraphics.Instance().screenH;
        return point => point.X < 0 || point.Y < 0 || point.X >= width || point.Y >= height || rectangles.Any(r => r.Contains(Physical(point.X, point.Y)));
    }

    public void Pointer(float x, float y, bool down)
    {
        if (IsLoading)
            return;
        if (sidebar.Pointer(Physical(x, y), down))
            return;
        var tray = Find<LegacyOptionsPanel>("deploymentTray");
        var drag = Find<Button>("depTrayDrag");
        if (state.ActiveTool != EditorTool.Unit && !Saving && !LoadingLibrary && !Confirming && !trayDragging && down && tray.Visible
            && drag.ContainsGlobalPoint(Physical(x, y)))
        {
            var p = tray.ToGlobal(Vector2.Zero);
            ecGraphics.Instance().WindowToLogical(p.X, p.Y, out float left, out float top);
            tray.Left = (int)left;
            tray.Top = (int)top;
            tray.HorizontalAlignment = HorizontalAlignment.Left;
            tray.VerticalAlignment = VerticalAlignment.Top;
            trayGrab = new(x, y);
            trayOrigin = new(left, top);
            trayMoved = trayDragging = true;
            return;
        }

        if (trayDragging)
        {
            layoutDirty = true;
            tray.Left = (int)(trayOrigin.X + x - trayGrab.X);
            tray.Top = (int)(trayOrigin.Y + y - trayGrab.Y);
            if (!down)
                trayDragging = false;
            UpdateLayout();
            return;
        }

        input.Enqueue(new MouseInfo { Position = Physical(x, y), IsLeftButtonDown = down });
    }

    public void Wheel(float x, float y, float delta)
    {
    }

    public void CancelPointer()
    {
        trayDragging = false;
        input.Clear();
        mouse = new()
        {
            Position = new Point(-10000, -10000)
        };
        foreach (var button in buttons)
            button.IsPressed = false;
        back.CancelGesture();
        factions.CancelDrag();
        sidebar.CancelDrag();
    }

    public void Update()
    {
        while (!disposed && actions.Count > 0)
        {
            layoutDirty = true;
            actions.Dequeue()();
        }

        if (disposed)
            return;
        UpdateMapImport();
        if (IsLoading)
        {
            if (!loadingPresented)
                return;
            if (pendingLoad is { } work)
            {
                pendingLoad = null;
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    ShowStatus("载入未完成：" + ex.Message);
                    Log("Editor load rejected: " + ex.Message);
                }
            }

            if (g_Scene.DocumentMap is { } map && !map.PrepareInitialView(g_Scene.camera))
                return;
            loading.Dispose();
            loading = null;
            Log("Editor loading complete");
        }

        while (textInput.TryDequeue(out char value))
            if ((ConfigurationOpen || Saving || LoadingLibrary || inputField is "sideBuffSearch" or "sideLevelValue") && !Confirming && !char.IsControl(value))
            {
                layoutDirty = true;
                if (inputChanged != null)
                {
                    if (replaceInput)
                        inputBuffer = "";
                    replaceInput = false;
                    if (inputBuffer.Length < 80)
                    {
                        inputBuffer += value;
                        inputChanged(inputBuffer);
                    }
                }
                else if (searchFocused)
                    SetQuery(query + value);
            }

        if (fieldRequest?.IsCompleted == true)
        {
            var result = fieldRequest;
            fieldRequest = null;
            if (result.IsCompletedSuccessfully && result.Result != null
                && (ConfigurationOpen || Saving || LoadingLibrary || inputField is "sideBuffSearch" or "sideLevelValue"))
                inputChanged?.Invoke(result.Result);
            EndFieldInput();
        }

        if (searchRequest?.IsCompleted == true)
        {
            var result = searchRequest;
            searchRequest = null;
            if (result.IsCompletedSuccessfully && result.Result != null && ConfigurationOpen)
                SetQuery(result.Result);
            searchFocused = false;
            RefreshMaps();
        }

        if (exportRequest?.IsCompleted == true)
        {
            var result = exportRequest;
            exportRequest = null;
            if (result.IsCompletedSuccessfully && result.Result != null)
            {
                CloseSave();
                ShowStatus("已导出：" + result.Result);
                Log("Scenario editor exported: " + result.Result);
            }
            else if (result.IsFaulted)
                ShowStatus("导出失败：" + result.Exception.GetBaseException().Message);
        }

        if (folderRequest?.IsCompleted == true)
        {
            var result = folderRequest;
            folderRequest = null;
            RefreshSaveDestination();
            if (result.IsFaulted)
                ShowStatus("文件夹授权失败：" + result.Exception.GetBaseException().Message);
            else if (result.Result != null)
                ShowStatus("普通保存目录已设置：" + result.Result);
        }

        if (sharedSaveRequest?.IsCompleted == true)
        {
            var result = sharedSaveRequest;
            sharedSaveRequest = null;
            RefreshSaveDestination();
            if (result.IsFaulted)
                ShowStatus("保存失败：" + result.Exception.GetBaseException().Message);
            else if (result.Result != null)
            {
                if (state.Save(sharedSaveName))
                {
                    CloseSave();
                    ShowStatus("已保存到 " + result.Result + "；应用内副本也已更新。");
                }
            }
        }

        if (openFilesRequest?.IsCompleted == true)
        {
            var result = openFilesRequest;
            openFilesRequest = null;
            if (result.IsFaulted)
                ShowStatus("文件授权或读取失败：" + result.Exception.GetBaseException().Message);
            else if (result.Result != null)
                try
                {
                    string path = ScenarioStorage.Import(result.Result);
                    if (path != null)
                        RequestOpen(path, useCurrentMap: true);
                }
                catch (Exception ex)
                {
                    ShowStatus("导入失败：" + ex.Message);
                }
        }

        if (!disposed)
            UpdateLayout();
    }

    public void Render()
    {
        if (disposed)
            return;
        if (IsLoading)
        {
            loading.Render();
            LoadingWasPresented = true;
            if (!GUIManager.Instance().IsFading)
                loadingPresented = true;
            return;
        }

        if (input.Count == 0)
            hostInput.Render(Desktop, mouse);
        while (input.Count > 0)
        {
            mouse = input.Dequeue();
            hostInput.Render(Desktop, mouse);
        }
    }

    internal Vector2 ControlCenter(string id)
    {
        UpdateLayout();
        var widget = Find<Widget>(id);
        var point = widget.ToGlobal(new Vector2(widget.Bounds.Width / 2f, widget.Bounds.Height / 2f));
        ecGraphics.Instance().WindowToLogical(point.X, point.Y, out float x, out float y);
        return new(x, y);
    }

    internal void InputText(string id, string value)
    {
        actions.Enqueue(() =>
        {
            if (id == "rosterSearch")
                roster.Search(value);
            else if (id == "mapSearch")
                SetQuery(value);
            else if (id == "saveName")
                SetSaveName(value);
            else if (id == "loadSearch")
            {
                libraryQuery = value;
                libraryPage = 0;
                RefreshLibrary();
            }
            else if (!sidebar.InputText(id, value) && !deployment.InputText(id, value) && !factions.InputText(id, value))
                throw new ArgumentException("未知输入框：" + id);
        });
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ReleaseMapImportSelection();
        CancelPointer();
        pendingLoad = null;
        loading?.Dispose();
        loading = null;
        factions.Dispose();
        sidebar.Dispose();
        deployment.Dispose();
        foreach (var button in nativeButtons)
            ((INativeControl)button).ReleaseVisual();
        foreach (var board in root.GetChildren(true, null).OfType<LegacyOptionsPanel>())
            board.Dispose();
        Desktop.Dispose();
        foreach (var texture in textures)
            texture.Dispose();
        skin.Dispose();
        foreach (var texture in glyphTextures)
            ecGraphics.Instance().FreeTexture(texture);
    }
}
