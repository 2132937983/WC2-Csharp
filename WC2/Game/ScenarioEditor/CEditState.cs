using System.Globalization;
using System.Xml.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using WC2.ScenarioEditor;

namespace WC2;

// 这里定义若干个editor工具，用来和xml对接
public enum EditorTool
{
    Select,
    Enable,
    Disable,
    Owner,
    Unit,
    Abandon,
    RemoveUnit,
    LevelUp,
    LevelDown,
    BuffAdd,
    BuffRemove,
    City,
    Industry,
    Airport,
    Fort,
    Entrenchment,
    Antiaircraft,
    Radar,
    ClearConstruction,
    ClearInstallation,
    ForkGarrison
}

/// <summary>Scenario editor. Original lifecycle, inertial map dragging and click selection
/// restored from CEditState in the shipped x86_64 SO (0x64150–0x64886).
/// Scenario edits use an independent XML document; no battle turn/AI is run.</summary>
public sealed class CEditState : CBaseState
{
    public static string PendingFile = "conquest_11.xml";
    public static bool StartRequested;
    private static EditorMapEntry pendingMap;
    private static ScenarioDocument playgroundDraft;
    private bool playgroundTransition;
    public void StartPlayground(string file = null, bool saved = false)
    {
        FinishBrush();
        if (saved)
        {
            var header = new SaveHeader();
            if (!g_GameManager.GetSaveHeader(file, header) || !File.Exists(GetPath(header.battleFileName)))
                throw new InvalidDataException("试运行存档损坏或缺少关卡快照");
            g_GameManager.LoadGame(file);
        }
        else
            g_GameManager.NewPlayground(file == null ? PlaygroundSession.Create(Document) : PlaygroundSession.Create(file));
        playgroundDraft = Document;
        playgroundTransition = true;
    }

    public readonly CTouchInertia touchInertia = new();
    public int renderMode, mapId = 1;
    public ScenarioDocument Document
    {
        get; private set;
    }
    public int SelectedAreaId { get; private set; } = -1;
    public string SelectedCountry { get; set; } = "";
    public string SelectedUnit { get; set; } = "";
    public EditorTool ActiveTool
    {
        get; private set;
    }
    public int TargetArmySlot
    {
        get; set;
    }
    public int PlacementLevel
    {
        get; set;
    }
    public int PlacementBuffs
    {
        get; set;
    }
    public ARMY_CARD SelectedBuff { get; set; } = ARMY_CARD.ASSAULT;
    public bool BrushEnabled
    {
        get; set;
    }
    public bool UnitPlacementPaused
    {
        get; private set;
    }

    public void SetUnitPlacementPaused(bool paused)
    {
        FinishBrush();
        UnitPlacementPaused = paused;
        ui.Refresh();
        ui.ShowStatus(paused ? "已暂停放置单位，点击“继续放置”恢复。" : "已恢复放置单位。");
    }

    public float BrushRadius { get; set; } = 18;
    public bool FreeMoveEnabled
    {
        get; private set;
    }
    public bool UnitMovePending => movingArmy != null;

    private CArmy movingArmy;
    private ScenarioDocument.GarrisonCopy garrisonCopy;
    private int movingFrom = -1;
    private readonly ScenarioBrushStroke brush = new();
    private Func<Vector2, bool> brushBlocker;
    public bool Ready => Document != null;

    private ScenarioEditorShellUI ui;
    internal ScenarioEditorShellUI UI => ui;

    private Vector2 start, last;
    private int? pointer;
    private readonly Dictionary<int, Vector2> mapPointers = new();
    private bool uiGesture, dragged, reloadUI;
    private bool resourcesLoaded;
    public CEditState()
    {
        stateId = EDIT;
        exist = true;
    }

    public override void OnEnter()
    {
        g_GameManager.LeavePlayground();
        GUIManager.Instance().currentState = this;
        GUIMotionManager.Instance().currentState = this;
        // The native OnEnter registers receivers, fades in and initializes the
        // map/resources. Heavy Hex generation is deliberately absent here.
        ui = new(this);
        ui.ShowStatus("正在载入关卡…");
        ui.BeginLoading(InitGame, "正在打开编辑器…");
        GUIManager.Instance().FadeIn(-1);
    }

    public void InitGame()
    {
        g_GameRes.Load();
        resourcesLoaded = true;
        touchInertia.Init();
        if (playgroundDraft is { } draft)
        {
            playgroundDraft = null;
            Document = draft;
            InitScene(draft.Xml.Root, draft.SourcePath);
            FinishOpen();
            return;
        }

        try
        {
            if (pendingMap != null)
                OpenMap(pendingMap);
            else
                Open(PendingFile);
        }
        catch (Exception ex)
        {
            ui.ShowStatus("载入失败：" + ex.Message);
            Log("Editor load failed: " + ex);
        }
    }

    private static string ResolveDefinition(XElement root, string source)
    {
        string value = (string)root.Attribute("map-definition") ?? "";
        if (string.IsNullOrEmpty(value))
            return value;
        if (value.StartsWith("user://") || value.StartsWith("asset://") || Path.IsPathRooted(value))
            return value;
        string local = Path.Combine(Path.GetDirectoryName(GetPath(source))!, value);
        return File.Exists(local) ? local : value;
    }

    // 解析使用新旧版渲染
    private void InitScene(XElement root, string source)
    {
        mapId = (int?)root.Attribute("map") ?? 1;
        g_Scene.Init(
            null,
            mapId,
            BattleScenario.ParseMapRenderMode((string)root.Attribute("map-render-mode"), source),
            ResolveDefinition(root, source),
            (string)root.Attribute("map-wrap-x") == "true"
        );
    }

    // 打开一个文件（关卡文件或者地图套件文件）
    public void Open(string file)
    {
        var input = ScenarioDocument.Read(file);
        var old = Document;
        try
        {
            g_Scene.Release();
            if (input.Root?.Name == "battle")
            {
                InitScene(input.Root, file);
                Document = ScenarioDocument.Load(file, g_Scene.areaCount);
                if (string.IsNullOrWhiteSpace((string)input.Root.Attribute("areasenable")))
                    Document.InheritSwitches(g_Scene.areaList.Select(a => a.info.enable));
            }
            else if (input.Root?.Name == "board-package" || input.Root?.Name == "map")
            {
                g_Scene.Init(null, 1, MAP_RENDER_MODE.LAYERED, file, false);
                Document = ScenarioDocument.New(file, g_Scene.areaCount);
                Document.InheritSwitches(g_Scene.areaList.Select(a => a.info.enable));
            }
            else
                throw new InvalidDataException("请选择关卡 XML 或已有地图套件 XML");
        }
        catch
        {
            Document = old;
            if (old != null)
            {
                g_Scene.Release();
                InitScene(old.Xml.Root, old.SourcePath);
                SyncPreview();
            }

            throw;
        }

        pendingMap = null;
        PendingFile = file;
        FinishOpen();
    }

    // 打开指定地图
    public void ImportScenarioOnCurrentMap(string file)
    {
        if (!Ready)
            throw new InvalidDataException("请先选择地图，再导入关卡。");
        var imported = ScenarioDocument.LoadOnCurrentMap(file, Document);
        if (g_Scene.LegacyResources != null)
            foreach (int id in g_Scene.LegacyResources.InactiveAreaIds)
                imported.Enabled[id] = false;
        Document = imported;
        PendingFile = file;
        // No Release/Init: keep the current geometry, picking, attributes and links.
        FinishOpen();
        Log("Scenario imported onto current map: " + file);
    }

    public void OpenMap(EditorMapEntry map)
    {
        var old = Document;
        try
        {
            g_Scene.Release();
            var mode = map.Legacy ? MAP_RENDER_MODE.LEGACY : MAP_RENDER_MODE.LAYERED;
            g_Scene.Init(map.Switches, map.MapId, mode, map.Definition, false);
            Document = ScenarioDocument.New(map.Definition, g_Scene.areaCount, map.MapId, mode);
            Document.InheritSwitches(g_Scene.areaList.Select(a => a.info.enable));
        }
        catch
        {
            Document = old;
            if (old != null)
            {
                g_Scene.Release();
                InitScene(old.Xml.Root, old.SourcePath);
                SyncPreview();
                FitMap();
            }

            throw;
        }

        pendingMap = map;
        FinishOpen();
        Log("Editor map selected: " + map.Id);
    }

    private void FinishOpen()
    {
        UnitPlacementPaused = false;
        garrisonCopy = null;
        SelectedAreaId = -1;
        ActiveTool = EditorTool.Select;
        SelectedCountry = (string)Document.Countries.FirstOrDefault()?.Attribute("id") ?? "";
        touchInertia.Stop();
        SyncPreview();
        ui.Refresh();
        FitMap();
        ui.ShowStatus($"{g_Scene.areaCount} 个地块 · 拖动平移，滚轮或双指缩放");
        Log($"Scenario editor ready: {g_Scene.areaCount} areas, {Document.Countries.Count()} countries");
    }

    // 在选图界面，应用选择好的地图集合
    public void ApplyMapAssembly(EditorMapAssembly assembly)
    {
        var (map, geometry) = assembly.Validate();
        bool preserve = g_Scene.DocumentMap is { } previous && previous.Document.TopologyId == map.TopologyId && previous.Geometry.Regions
            .Select(r => r.SourceId).SequenceEqual(geometry.Regions
            .Select(r => r.SourceId));
        string definition = assembly.SaveDescriptor(map);
        var old = Document;
        try
        {
            g_Scene.Release();
            g_Scene.Init(preserve ? null : assembly.DefaultSwitches, 1, MAP_RENDER_MODE.LAYERED, definition, false);
            Document = preserve ? old : ScenarioDocument.New(assembly[MapPart.Geometry].Uri, g_Scene.areaCount);
            if (!preserve)
                Document.InheritSwitches(g_Scene.areaList.Select(a => a.info.enable));
            Document.UseMapDefinition(definition);
        }
        catch
        {
            Document = old;
            if (old != null)
            {
                g_Scene.Release();
                InitScene(old.Xml.Root, old.SourcePath);
                SyncPreview();
                FitMap();
            }

            string path = GetPath(definition);
            File.Delete(path);
            File.Delete(Path.ChangeExtension(path, ".json"));
            throw;
        }

        pendingMap = new("composition", "地图组合", false, 1, definition, g_Scene.areaCount, "");
        FinishOpen();
        Log("Editor map assembly applied; scenario retained=" + preserve);
    }

    // 建立新关卡的编辑
    public void NewScenario()
    {
        if (Document == null)
            return;
        garrisonCopy = null;
        var previous = Document;
        Document = ScenarioDocument.New(previous.MapDefinition, g_Scene.areaCount, previous.MapId, previous.RenderMode);
        Document.InheritSwitches(previous.Enabled);
        SelectedAreaId = -1;
        ActiveTool = EditorTool.Select;
        SelectedCountry = "";
        SyncPreview();
        ui.Refresh();
        ui.ShowStatus("已保留地图，清空关卡势力与布兵；请添加势力。");
    }

    // 选中一个地区
    public void SelectArea(int id)
    {
        if (Document == null || id < 0 || id >= Document.Enabled.Length)
            return;
        SelectedAreaId = id;
        TargetArmySlot = Math.Clamp(TargetArmySlot, 0, Math.Max(0, Document.Runtime.Areas[id].Armies.Count - 1));
        g_Scene.areaSelected = g_Scene.GetArea(id);
        ui.RefreshSelection();
        g_SoundRes.PlayCharSE(SELECT_WAV);
        ui.ShowArmySidebar();
        if (ui.Workspace == EditorWorkspace.Countries && (string)Document.Area(id)?.Attribute("country") is { } owner)
            SelectFaction(owner);
        Log($"Editor selected area {id}, enabled={Document.Enabled[id]}");
    }

    // 选中一个势力
    public void SelectFaction(string id)
    {
        if (Document?.Country(id) == null)
            throw new InvalidDataException("所选势力不存在");
        SelectedCountry = id;
        ui.Refresh();
        ui.ShowStatus("当前势力：" + id + "；后续布置将使用此势力。");
        Log("Editor faction selected: " + id);
    }

    // 在国家列表中调整国家顺序
    public void MoveFaction(int direction)
    {
        if (Document?.Country(SelectedCountry) == null)
            return;
        Change(() => Document.MoveFaction(SelectedCountry, direction), "已调整势力顺序；当前势力保持不变。");
        Log("Editor faction reordered: " + string.Join(",", Document.Countries.Select(c => (string)c.Attribute("id"))));
    }

    public void PutFaction(string originalId, FactionSettings settings, FactionCatalog catalog)
    {
        Document.PutFaction(originalId, settings, catalog, SelectedCountry);
        SelectedCountry = settings.Id;
        SyncPreview();
        ui.Refresh();
        ui.ShowStatus("势力 " + settings.Id + " 已应用到内存；尚未写入文件。");
        Log("Editor faction applied: " + settings.Id);
    }

    public void DeleteFaction(string id)
    {
        Change(() => Document.DeleteFaction(id), "已删除势力及其驻军；原地块改为无主，建筑和开关保留，可撤销。");
        Log("Editor faction deleted: " + id);
    }

    public void UseTool(EditorTool tool)
    {
        if (tool == EditorTool.Unit && string.IsNullOrEmpty(SelectedUnit))
        {
            ui.ShowStatus("请先在兵种库选择兵种");
            return;
        }

        if (tool == EditorTool.Owner && Document?.Country(SelectedCountry) == null)
        {
            ui.ShowStatus("请先添加并选择势力");
            return;
        }

        if (tool != EditorTool.Select)
            FreeMoveEnabled = false;
        ActiveTool = tool;
        movingArmy = null;
        movingFrom = -1;
        touchInertia.Stop();
        ui.RefreshActiveCard();
        ui.ShowStatus(tool == EditorTool
            .Select ? "选择模式：点击查看地块；拖动平移。" : ScenarioDeployment.Title(tool) + (BrushEnabled ? " · 单指涂抹，双指缩放；同一笔每块只处理一次。" : " · 连续点击地块应用；拖动平移，返回可取消。"));
    }

    private static bool UnitTargetTool(EditorTool tool) => tool is EditorTool.LevelUp or EditorTool.LevelDown or EditorTool.BuffAdd or EditorTool.BuffRemove or EditorTool.RemoveUnit;
    public void SetFreeMove(bool enabled)
    {
        FreeMoveEnabled = enabled;
        if (enabled)
            BrushEnabled = false;
        UseTool(EditorTool.Select);
        ui.Refresh();
        ui.ShowStatus(enabled ? "自由移动已开启：选中地块中的单位，再点击任意目标；忽略链接、距离和海陆限制。" : "已关闭自由移动。");
    }

    public void SelectSidebarUnit(int slot)
    {
        var area = Document?.Runtime.Area(SelectedAreaId);
        if (area == null || slot < 0 || slot >= area.Armies.Count)
            return;
        TargetArmySlot = slot;
        ui.Refresh();
        g_SoundRes.PlayCharSE(SELECT_WAV);
        if (FreeMoveEnabled)
        {
            movingArmy = area.Armies[slot];
            movingFrom = area.Id;
            ui.ShowStatus($"已选中 {movingArmy.basicAbilities.name}；点击目标地块自由移动。");
        }
        else if (UnitTargetTool(ActiveTool))
            ApplyDeployment(area.Id);
        else
            ui.ShowStatus($"地块 #{area.Id} · {area.Armies[slot].basicAbilities.name} 已选中。");
    }

    public void ReorderSidebarUnit(int delta)
    {
        var area = Document?.Runtime.Area(SelectedAreaId);
        if (area == null || !Document.Enabled[area.Id])
            return;
        int next = TargetArmySlot + delta;
        if (next < 0 || next >= area.Armies.Count)
            return;
        Change(() =>
        {
            Document.MoveArmy(area.Id, TargetArmySlot, delta);
            TargetArmySlot = next;
        }, "已调整驻军顺序，保留当前选中单位。");
    }

    public void ForkFaction() => Change(() => SelectedCountry = Document.ForkFaction(SelectedCountry), "已复制势力配置，插入原势力之后；未复制领土或驻军。");
    public void BeginGarrisonFork()
    {
        try
        {
            garrisonCopy = Document.CopyGarrison(SelectedAreaId);
            UseTool(EditorTool.ForkGarrison);
            ui.Refresh();
            ui.ShowStatus("已复制整组驻军（保留等级和buff）；点击其他地块补入，可连续放置。");
        }
        catch (InvalidDataException ex)
        {
            ui.ShowStatus(ex.Message);
        }
    }

    // 和侧边栏的单位进行交互
    public void EditSidebarUnit(EditorTool tool)
    {
        if (Document?.Runtime.Area(SelectedAreaId)?.Armies.ElementAtOrDefault(TargetArmySlot) == null)
            return;
        bool applied = false;
        Change(() =>
        {
            ScenarioDeployment.Apply(
                Document,
                SelectedAreaId,
                tool,
                SelectedCountry,
                SelectedUnit,
                TargetArmySlot,
                SelectedBuff,
                PlacementLevel,
                g_Scene.GetArea(SelectedAreaId).info.sea
            );
            TargetArmySlot = Math.Clamp(TargetArmySlot, 0, Math.Max(0, Document.Runtime.Areas[SelectedAreaId].Armies.Count - 1));
            applied = true;
        }, ScenarioDeployment.Title(tool) + " · 已修改所选单位。");
        if (applied)
            g_SoundRes.PlayCharSE(tool is EditorTool.LevelUp or EditorTool.LevelDown ? LV_UP_WAV : tool == EditorTool.RemoveUnit ? CANCEL_WAV : BUFF_WAV);
    }

    public void ToggleSidebarBuff(ARMY_CARD buff)
    {
        var army = Document?.Runtime.Area(SelectedAreaId)?.Armies.ElementAtOrDefault(TargetArmySlot);
        if (army == null)
            return;
        SelectedBuff = buff;
        EditSidebarUnit(army.HasCard(buff) ? EditorTool.BuffRemove : EditorTool.BuffAdd);
    }

    // 和地块交互：包括移动和地块已有单位处理、单位放置、占地等（applyDeployment）
    public void InteractArea(int id)
    {
        // 开启单位自由移动模式的情况下
        if (FreeMoveEnabled && movingArmy != null)
        {
            if (id == movingFrom)
            {
                movingArmy = null;
                SelectArea(id);
                return;
            }

            try
            {
                int slot = Document.Runtime.Areas[movingFrom].Armies.IndexOf(movingArmy);
                if (slot < 0)
                    throw new InvalidDataException("原单位已变化，请重新选择");
                Document.TransferArmy(movingFrom, slot, id);
                movingArmy = null;
                movingFrom = -1;
                SelectedAreaId = id;
                TargetArmySlot = Document.Runtime.Areas[id].Armies.Count - 1;
                SyncPreview();
                ui.Refresh();
                ui.ShowArmySidebar();
                g_SoundRes.PlayCharSE(MOVE_WAV);
                ui.ShowStatus("已自由移动单位；未消耗行动力。");
            }
            catch (InvalidDataException ex)
            {
                ui.ShowStatus(ex.Message);
            }

            return;
        }

        SelectArea(id);
        // 处理建设事务
        if (FreeMoveEnabled && Document.Runtime.Areas[id].Armies.Count > 0)
        {
            SelectSidebarUnit(Math.Min(TargetArmySlot, Document.Runtime.Areas[id].Armies.Count - 1));
            return;
        }

        if (!UnitTargetTool(ActiveTool))
            ApplyDeployment(id);
        else
            ui.ShowStatus("请在右侧栏点击要处理的具体单位。");
    }

    // 将当前编辑工具（放置单位、占地等）应用到一个地块。
    public void ApplyDeployment(int id) => ApplyDeploymentIds(new[] { id });
    // 批量应用当前编辑工具（可以是放置单位等）；逐块处理失败，完成后统一刷新预览、界面与操作反馈。
    private void ApplyDeploymentIds(IEnumerable<int> ids)
    {
        if (ActiveTool == EditorTool.Select)
            return;
        if (ActiveTool == EditorTool.Unit && UnitPlacementPaused)
        {
            ui.ShowStatus("单位放置已暂停，点击底部“继续放置”恢复。");
            return;
        }

        int[] changed = ids.ToArray();
        int applied = 0, skipped = 0;
        string error = "";
        foreach (int id in changed)
        {
            try
            {
                if (ActiveTool == EditorTool.ForkGarrison)
                    Document.PasteGarrison(id, garrisonCopy);
                else
                    ScenarioDeployment.Apply(
                        Document,
                        id,
                        ActiveTool,
                        SelectedCountry,
                        SelectedUnit,
                        TargetArmySlot,
                        SelectedBuff,
                        PlacementLevel,
                        g_Scene.GetArea(id).info.sea,
                        PlacementBuffs
                    );
                applied++;
            }
            catch (InvalidDataException ex)
            {
                skipped++;
                if (error == "")
                    error = ex.Message;
            }
        }

        if (applied > 0)
        {
            if (brush.Active)
                SyncPreviewAreas(changed);
            else
            {
                SyncPreview();
                ui.Refresh();
            }

            // Map clicks already play the selection cue; switch painting needs
            // only one light selection cue per stroke, never a construction sound.
            SND_EFFECT? feedback = ActiveTool switch
            {
                EditorTool.Enable or EditorTool.Disable => brush.Active ? SELECT_WAV : null,
                EditorTool.Unit or EditorTool.ForkGarrison => DRAFT_WAV,
                EditorTool.Owner or EditorTool.Abandon => OCCUPY_WAV,
                EditorTool.LevelUp or EditorTool.LevelDown => LV_UP_WAV,
                EditorTool.BuffAdd or EditorTool.BuffRemove => BUFF_WAV,
                EditorTool.RemoveUnit or EditorTool.ClearConstruction or EditorTool.ClearInstallation => CANCEL_WAV,
                _ => BUILD_WAV
            };
            if ((!brush.Active || !brush.FeedbackPlayed) && feedback.HasValue)
                g_SoundRes.PlayCharSE(feedback.Value);
            if (brush.Active)
                brush.FeedbackPlayed = true;
        }

        ui.ShowStatus(applied == 0 ? error : $"{ScenarioDeployment.Title(ActiveTool)} · 已处理 {applied} 块" + (skipped == 0 ? "；可继续操作。" : $"，跳过 {skipped} 块：{error}"));
        if (!brush.Active)
            Log($"Editor deployment: {ActiveTool}, applied={applied}, skipped={skipped}");
    }

    public void Change(Action action, string message)
    {
        if (Document == null)
            return;
        try
        {
            string definition = Document.MapDefinition;
            action();
            if (definition != Document.MapDefinition)
            {
                g_Scene.Release();
                InitScene(Document.Xml.Root, Document.SourcePath);
                FitMap();
            }

            SyncPreview();
            ui.Refresh();
            ui.ShowStatus(message);
        }
        catch (Exception ex)
        {
            ui.ShowStatus(ex.Message);
        }
    }

    public bool Save(string name)
    {
        if (Document == null)
            return false;
        try
        {
            string path = Document.Save(name);
            ui.Refresh();
            ui.ShowStatus("已保存 XML + BIN：" + path);
            Log("Scenario editor saved: " + path);
            return true;
        }
        catch (Exception ex)
        {
            ui.ShowStatus("保存失败：" + ex.Message);
            return false;
        }
    }

    // 同步预览
    public void SyncPreview()
    {
        if (Document == null)
            return;
        if (Document.Runtime.Country(SelectedCountry) == null)
            SelectedCountry = Document.Runtime.Countries.FirstOrDefault()?.id ?? "";
        Document.Runtime.RefreshRelations();
        if (movingArmy != null && (movingFrom < 0 || !Document.Runtime.Areas[movingFrom].Armies.Contains(movingArmy)))
        {
            movingArmy = null;
            movingFrom = -1;
        }

        for (int id = 0; id < g_Scene.areaCount; id++)
        {
            var area = g_Scene.GetArea(id);
            var source = Document.Runtime.Areas[id];
            area.info.enable = Document.Enabled[id];
            area.country = source.Country;
            area.ClearAllArmy();
            area.info.constructionType = source.Construction;
            area.info.constructionLevel = source.ConstructionLevel;
            area.installationType = source.Installation;
            if (source.Country == null)
                continue;
            foreach (var army in source.Armies.Take(AREA_RENDER_ARMY_LIMIT))
            {
                if (army.instanceId == 0) army.instanceId = ArmyInstanceIds.Allocate();
                area.army[area.armyCount++] = army;
            }
        }

        g_Scene.areaSelected = SelectedAreaId >= 0 ? g_Scene.GetArea(SelectedAreaId) : null;
        g_Scene.newRoundFlashing = false;
        g_Scene.RefreshDocumentAdjacency();
        g_Scene.visibleRenderAreaListValid = false;
    }

    private void SyncPreviewAreas(IEnumerable<int> ids)
    {
        foreach (int id in ids)
        {
            var area = g_Scene.GetArea(id);
            var source = Document.Runtime.Areas[id];
            area.info.enable = Document.Enabled[id];
            area.country = source.Country;
            area.ClearAllArmy();
            area.info.constructionType = source.Construction;
            area.info.constructionLevel = source.ConstructionLevel;
            area.installationType = source.Installation;
            if (source.Country != null)
                foreach (var army in source.Armies.Take(AREA_RENDER_ARMY_LIMIT))
                {
                    if (army.instanceId == 0) army.instanceId = ArmyInstanceIds.Allocate();
                    area.army[area.armyCount++] = army;
                }
        }

        if (ActiveTool is EditorTool.Enable or EditorTool.Disable)
            g_Scene.RefreshDocumentAdjacency(ids);
        g_Scene.visibleRenderAreaListValid = false;
    }

    public void FitMap()
    {
        if (!Ready)
            return;
        ui.ApplyCameraPadding();
        g_Scene.camera.SetPosAndScale(g_Scene.size[0] / 2, g_Scene.size[1] / 2, g_Scene.camera.MinimumScale);
    }

    public void Zoom(float factor)
    {
        if (!Ready)
            return;
        var c = g_Scene.camera;
        c.SetPosAndScale(c.centerPos[0], c.centerPos[1], Math.Clamp(c.scale * factor, c.MinimumScale, c.MaximumScale));
    }

    public override void Update(float delta)
    {
        if (reloadUI)
        {
            reloadUI = false;
            ui.Dispose();
            ui = new(this);
            ui.Refresh();
            ui.ShowStatus("已重新载入界面布局");
        }

        ui.Update();
        if (playgroundTransition)
        {
            playgroundTransition = false;
            CStateManager.Instance().SetCurState(LOAD);
            return;
        }

        if (!Ready || ui.IsLoading)
            return;
        touchInertia.Update(delta);
        if (touchInertia.GetSpeed(out float x, out float y))
            g_Scene.Move(-x * delta, -y * delta);
        g_Scene.Update(delta);
    }

    public override void Render()
    {
        if (Ready && !ui.IsLoading)
            g_Scene.RenderPreview(
                ui.Workspace == EditorWorkspace.Countries ? SelectedCountry : null,
                showUnits: true,
                showAreaSelection: true,
                showOwnerFlags: true
            );
        ecGraphics.Instance().SetViewPoint(0, 0, 1);
        if (brush.Active && !ui.ConfigurationOpen)
        {
            for (int i = 0; i < 48; i++)
            {
                float a = i * MathF.Tau / 48, b = (i + 1) * MathF.Tau / 48;
                ecGraphics.Instance().RenderLine(
                    brush.Position.X + MathF.Cos(a) * BrushRadius,
                    brush.Position.Y + MathF.Sin(a) * BrushRadius,
                    brush.Position.X + MathF.Cos(b) * BrushRadius,
                    brush.Position.Y + MathF.Sin(b) * BrushRadius,
                    0xffd8eaff,
                    1
                );
            }
        }

        ecGraphics.Instance().Flush();
        ui.Render();
    }

    // 开始触摸
    public override void TouchBegin(float x, float y, int index)
    {
        if (ui.IsLoading)
            return;
        if (!Ready && !ui.IsOverUI(x, y))
            return;
        // pointer是触点，鼠标和触碰都行
        if (pointer.HasValue && uiGesture)
            return;
        if (!pointer.HasValue)
        {
            pointer = index;
            uiGesture = ui.IsOverUI(x, y);
            start = last = new(x, y);
            dragged = false;
            if (uiGesture)
            {
                ui.Pointer(x, y, true);
                return;
            }

            ui.CancelPointer();
        }
        else if (ui.IsOverUI(x, y) || mapPointers.Count >= 2)
            return;
        if (!Ready)
            return;
        mapPointers[index] = new(x, y);
        g_Scene.camera.SetAutoFixPos(false);
        if (mapPointers.Count == 1)
        {
            if (BrushEnabled && ActiveTool != EditorTool.Select && !(ActiveTool == EditorTool.Unit && UnitPlacementPaused))
            {
                brushBlocker = ui.CaptureBrushBlocker();
                brush.Begin(Document, new(x, y));
                MoveBrush(new(x, y));
            }
            else
                touchInertia.TouchBegin(x, y, index);
        }
        else
        {
            FinishBrush(true);
            dragged = true;
            touchInertia.Stop();
        }
    }

    public override void TouchMove(float x, float y, int index)
    {
        if (uiGesture)
        {
            if (pointer == index)
                ui.Pointer(x, y, true);
            return;
        }

        if (!Ready || !mapPointers.TryGetValue(index, out var previous))
            return;
        // 笔刷模式
        if (brush.Active && mapPointers.Count == 1)
        {
            MoveBrush(new(x, y));
            mapPointers[index] = brush.Position;
            dragged = true;
            return;
        }

        if (mapPointers.Count == 2)
        {
            var other = mapPointers.First(p => p.Key != index).Value;
            var current = new Vector2(x, y);
            var oldMid = (previous + other) / 2;
            var newMid = (current + other) / 2;
            float oldDistance = Vector2.Distance(previous, other), newDistance = Vector2.Distance(current, other);
            if (oldDistance > 1 && newDistance > 1)
            {
                var camera = g_Scene.camera;
                var graphics = ecGraphics.Instance();
                float oldScale = camera.scale;
                float nextScale = Math.Clamp(oldScale * newDistance / oldDistance, camera.MinimumScale, camera.MaximumScale);
                var half = new Vector2(graphics.screenW / 2f, graphics.screenH / 2f);
                var world = new Vector2(camera.centerPos[0], camera.centerPos[1]) + (oldMid - half) / oldScale;
                var center = world - (newMid - half) / nextScale;
                camera.SetPosAndScale(center.X, center.Y, nextScale);
            }

            mapPointers[index] = current;
            dragged = true;
            return;
        }

        if (Vector2.Distance(start, new(x, y)) > 4)
            dragged = true;
        touchInertia.TouchMove(x, y, index);
        g_Scene.Move(previous.X - x, previous.Y - y);
        last = new(x, y);
        mapPointers[index] = last;
    }

    // 结束触碰
    public override void TouchEnd(float x, float y, int index)
    {
        if (uiGesture)
        {
            if (pointer == index)
            {
                ui.Pointer(x, y, false);
                pointer = null;
            }

            return;
        }

        if (!Ready || !mapPointers.Remove(index))
            return;
        if (brush.Active)
        {
            MoveBrush(new(x, y));
            FinishBrush();
            pointer = null;
            g_Scene.camera.SetAutoFixPos(true);
            return;
        }

        if (mapPointers.Count > 0)
        {
            var other = mapPointers.First();
            pointer = other.Key;
            start = last = other.Value;
            dragged = true;
            touchInertia.Init();
            touchInertia.TouchBegin(last.X, last.Y, other.Key);
            return;
        }

        pointer = null;
        touchInertia.TouchEnd(x, y, index);
        g_Scene.camera.SetAutoFixPos(true);
        if (dragged)
            return;
        touchInertia.Stop();
        g_Scene.ScreenToScene(ref x, ref y);
        // Editor picking includes disabled regions so they can be enabled again.
        int id = g_Scene.DocumentMap?.HitTest(x, y) ?? (ushort)g_Scene.areaMark.GetMark((int)x, (int)y);
        if (id >= 0 && id < g_Scene.areaCount)
            InteractArea(id);
    }

    private void MoveBrush(Vector2 position) => brush.Move(
        position,
        BrushRadius,
        point => brushBlocker?.Invoke(point) ?? true,
        (point, radius) => ScenarioBrush.HitScene(g_Scene, point, radius),
        ApplyDeploymentIds
    );
    private void FinishBrush(bool cancel = false)
    {
        if (!brush.End(cancel))
            return;
        brushBlocker = null;
        SyncPreview();
        ui.Refresh();
    }

    public override void TouchCancel(float x, float y, int index)
    {
        if (pointer != index && !mapPointers.ContainsKey(index))
            return;
        FinishBrush(true);
        ui.CancelPointer();
        pointer = null;
        mapPointers.Clear();
        touchInertia.Stop();
        g_Scene.camera.SetAutoFixPos(true);
    }

    public override void ScrollWheel(float x, float delta, float y)
    {
        if (Ready && !ui.IsOverUI(x, y))
            g_Scene.ZoomPreviewAt(x, y, MathF.Pow(1.15f, delta));
    }

    // 电脑兼容
    public override void KeyDown(int key)
    {
        if (ui.KeyDown(key))
            return;
        if (key == (int)Keys.F5)
            reloadUI = true;
        bool ctrl = Keyboard.GetState().IsKeyDown(Keys.LeftControl) || Keyboard.GetState().IsKeyDown(Keys.RightControl);
        if (ctrl && key == (int)Keys.S)
            ui.Save();
        if (ctrl && key == (int)Keys.Z)
            Change(() => Document.Undo(), "已撤销");
        if (ctrl && key == (int)Keys.Y)
            Change(() => Document.Redo(), "已重做");
    }

    public override bool BackPressed()
    {
        if (ui.IsLoading || ui.HandleNestedBack() || ui.CloseConfiguration())
            return true;
        if (movingArmy != null)
        {
            movingArmy = null;
            movingFrom = -1;
            ui.ShowStatus("已取消当前单位的移动选择。");
            return true;
        }

        if (ActiveTool != EditorTool.Select)
        {
            FinishBrush();
            UseTool(EditorTool.Select);
            return true;
        }

        if (FreeMoveEnabled)
        {
            SetFreeMove(false);
            return true;
        }

        ui.ConfirmDiscard(() => CStateManager.Instance().SetCurState(MENU));
        return true;
    }

    public override bool OnEvent(Event evt) => false;
    public void ReleaseGame()
    {
        g_Scene.Release();
        if (resourcesLoaded)
            g_GameRes.Release();
        resourcesLoaded = false;
    }

    public override void OnExit()
    {
        brush.End(true);
        pointer = null;
        mapPointers.Clear();
        ui?.Dispose();
        ui = null;
        ReleaseGame();
        Document = null;
        GUIManager.Instance().FreeAllChild();
    }
}
