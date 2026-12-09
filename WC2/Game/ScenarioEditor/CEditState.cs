using System.Globalization;
using System.Xml.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using WC2.ScenarioEditor;

namespace WC2;

public enum EditorTool { Select, Enable, Disable, Owner, Unit, Abandon, RemoveUnit, LevelUp, LevelDown, BuffAdd, BuffRemove,
    City, Industry, Airport, Fort, Entrenchment, Antiaircraft, Radar, ClearConstruction, ClearInstallation, ForkGarrison }

/// <summary>Scenario editor. Original lifecycle, inertial map dragging and click selection
/// restored from CEditState in the shipped x86_64 SO (0x64150–0x64886).
/// Scenario edits use an independent XML document; no battle turn/AI is run.</summary>
public sealed class CEditState : CBaseState
{
    public static string PendingFile = "conquest_11.xml";
    public static bool StartRequested;
    private static EditorMapEntry pendingMap;
    public readonly CTouchInertia touchInertia = new();
    public int renderMode, mapId=1;
    public ScenarioDocument Document { get; private set; }
    public int SelectedAreaId { get; private set; } = -1;
    public string SelectedCountry { get; set; } = "";
    public string SelectedUnit { get; set; } = "";
    public EditorTool ActiveTool { get; private set; }
    public int TargetArmySlot {get;set;}
    public int PlacementLevel {get;set;}
    public ARMY_CARD SelectedBuff {get;set;}=ARMY_CARD.ASSAULT;
    public bool BrushEnabled {get;set;}
    public float BrushRadius {get;set;}=18;
    public bool FreeMoveEnabled {get;private set;}
    public bool UnitMovePending=>movingArmy!=null;
    private CArmy movingArmy;
    private ScenarioDocument.GarrisonCopy garrisonCopy;
    private int movingFrom=-1;
    private bool brushStroke;
    private bool brushFeedback;
    private readonly HashSet<int> brushedAreas=new();
    private Vector2 brushPosition;
    public bool Ready => Document != null;
    private ScenarioEditorShellUI ui;
    internal ScenarioEditorShellUI UI => ui;
    private Vector2 start,last;
    private int? pointer;
    private readonly Dictionary<int, Vector2> mapPointers = new();
    private bool uiGesture,dragged,reloadUI;
    private bool resourcesLoaded;
    public CEditState(){stateId=EDIT;exist=true;}
    public override void OnEnter()
    {
        GUIManager.Instance().currentState=this;GUIMotionManager.Instance().currentState=this;
        // The native OnEnter registers receivers, fades in and initializes the
        // map/resources. Heavy Hex generation is deliberately absent here.
        ui=new(this);ui.ShowStatus("正在载入关卡…");
        ui.BeginLoading(InitGame,"正在打开编辑器…");GUIManager.Instance().FadeIn(-1);
    }
    public void InitGame()
    {
        g_GameRes.Load();resourcesLoaded=true;touchInertia.Init();
        try{if(pendingMap != null) OpenMap(pendingMap); else Open(PendingFile);}catch(Exception ex){ui.ShowStatus("载入失败："+ex.Message);Log("Editor load failed: "+ex);}
    }
    private static string ResolveDefinition(XElement root,string source)
    {
        string value=(string)root.Attribute("map-definition")??"";
        if(string.IsNullOrEmpty(value))return value;
        if(value.StartsWith("user://")||value.StartsWith("asset://")||Path.IsPathRooted(value))return value;
        string local=Path.Combine(Path.GetDirectoryName(GetPath(source))!,value);
        return File.Exists(local)?local:value;
    }
    private void InitScene(XElement root,string source)
    {
        mapId=(int?)root.Attribute("map")??1;
        g_Scene.Init(null,mapId,BattleScenario.ParseMapRenderMode((string)root.Attribute("map-render-mode"),source),
            ResolveDefinition(root,source),(string)root.Attribute("map-wrap-x")=="true");
    }
    public void Open(string file)
    {
        var input=ScenarioDocument.Read(file);var old=Document;
        try{
            g_Scene.Release();
            if(input.Root?.Name=="battle"){
                InitScene(input.Root,file);Document=ScenarioDocument.Load(file,g_Scene.areaCount);
                if(string.IsNullOrWhiteSpace((string)input.Root.Attribute("areasenable")))Document.InheritSwitches(g_Scene.areaList.Select(a=>a.info.enable));
            }else if(input.Root?.Name=="board-package"||input.Root?.Name=="map"){
                g_Scene.Init(null,1,MAP_RENDER_MODE.LAYERED,file,false);
                Document=ScenarioDocument.New(file,g_Scene.areaCount);
                Document.InheritSwitches(g_Scene.areaList.Select(a=>a.info.enable));
            }else throw new InvalidDataException("请选择关卡 XML 或已有地图套件 XML");
        }catch{
            Document=old;
            if(old!=null){g_Scene.Release();InitScene(old.Xml.Root,old.SourcePath);SyncPreview();}
            throw;
        }
        pendingMap=null;PendingFile=file;FinishOpen();
    }
    public void OpenMap(EditorMapEntry map)
    {
        var old=Document;
        try {
            g_Scene.Release();
            var mode=map.Legacy?MAP_RENDER_MODE.LEGACY:MAP_RENDER_MODE.LAYERED;
            g_Scene.Init(map.Switches,map.MapId,mode,map.Definition,false);
            Document=ScenarioDocument.New(map.Definition,g_Scene.areaCount,map.MapId,mode);
            Document.InheritSwitches(g_Scene.areaList.Select(a=>a.info.enable));
        } catch {
            Document=old;
            if(old!=null){g_Scene.Release();InitScene(old.Xml.Root,old.SourcePath);SyncPreview();FitMap();}
            throw;
        }
        pendingMap=map;FinishOpen();
        Log("Editor map selected: "+map.Id);
    }
    private void FinishOpen()
    {
        garrisonCopy=null;
        SelectedAreaId=-1;ActiveTool=EditorTool.Select;SelectedCountry=(string)Document.Countries.FirstOrDefault()?.Attribute("id")??"";
        touchInertia.Stop();SyncPreview();ui.Refresh();FitMap();
        ui.ShowStatus($"{g_Scene.areaCount} 个地块 · 拖动平移，滚轮或双指缩放");
        Log($"Scenario editor ready: {g_Scene.areaCount} areas, {Document.Countries.Count()} countries");
    }
    public void ApplyMapAssembly(EditorMapAssembly assembly)
    {
        var (map, geometry) = assembly.Validate();
        bool preserve = g_Scene.DocumentMap is {} previous && previous.Document.TopologyId == map.TopologyId &&
            previous.Geometry.Regions.Select(r => r.SourceId).SequenceEqual(geometry.Regions.Select(r => r.SourceId));
        string definition = assembly.SaveDescriptor(map);
        var old = Document;
        try {
            g_Scene.Release(); g_Scene.Init(preserve?null:assembly.DefaultSwitches, 1, MAP_RENDER_MODE.LAYERED, definition, false);
            Document = preserve ? old : ScenarioDocument.New(assembly[MapPart.Geometry].Uri, g_Scene.areaCount);
            if(!preserve)Document.InheritSwitches(g_Scene.areaList.Select(a=>a.info.enable));
            Document.UseMapDefinition(definition);
        } catch {
            Document = old;
            if (old != null) { g_Scene.Release(); InitScene(old.Xml.Root, old.SourcePath); SyncPreview(); FitMap(); }
            string path = GetPath(definition); File.Delete(path); File.Delete(Path.ChangeExtension(path, ".json"));
            throw;
        }
        pendingMap = new("composition", "地图组合", false, 1, definition, g_Scene.areaCount, "");
        FinishOpen(); Log("Editor map assembly applied; scenario retained=" + preserve);
    }
    public void NewScenario()
    {
        if(Document==null)return;
        garrisonCopy=null;
        var previous=Document;Document=ScenarioDocument.New(previous.MapDefinition,g_Scene.areaCount,previous.MapId,previous.RenderMode);
        Document.InheritSwitches(previous.Enabled);
        SelectedAreaId=-1;ActiveTool=EditorTool.Select;SelectedCountry="";SyncPreview();ui.Refresh();ui.ShowStatus("已保留地图，清空关卡势力与布兵；请添加势力。");
    }
    public void SelectArea(int id)
    {
        if(Document==null||id<0||id>=Document.Enabled.Length)return;
        SelectedAreaId=id;TargetArmySlot=Math.Clamp(TargetArmySlot,0,Math.Max(0,Document.Runtime.Areas[id].Armies.Count-1));g_Scene.areaSelected=g_Scene.GetArea(id);ui.RefreshSelection();
        g_SoundRes.PlayCharSE(SELECT_WAV);
        ui.ShowArmySidebar();
        if(ui.Workspace==EditorWorkspace.Countries && (string)Document.Area(id)?.Attribute("country") is { } owner)
            SelectFaction(owner);
        Log($"Editor selected area {id}, enabled={Document.Enabled[id]}");
    }
    public void SelectFaction(string id)
    {
        if(Document?.Country(id)==null)throw new InvalidDataException("所选势力不存在");
        SelectedCountry=id;ui.Refresh();ui.ShowStatus("当前势力："+id+"；后续布置将使用此势力。");Log("Editor faction selected: "+id);
    }
    public void MoveFaction(int direction)
    {
        if(Document?.Country(SelectedCountry)==null)return;
        Change(()=>Document.MoveFaction(SelectedCountry,direction),"已调整势力顺序；当前势力保持不变。");
        Log("Editor faction reordered: "+string.Join(",",Document.Countries.Select(c=>(string)c.Attribute("id"))));
    }
    public void PutFaction(string originalId,FactionSettings settings,FactionCatalog catalog)
    {
        Document.PutFaction(originalId,settings,catalog,SelectedCountry);SelectedCountry=settings.Id;
        SyncPreview();ui.Refresh();ui.ShowStatus("势力 "+settings.Id+" 已应用到内存；尚未写入文件。");
        Log("Editor faction applied: "+settings.Id);
    }
    public void UseTool(EditorTool tool)
    {
        if(tool==EditorTool.Unit&&string.IsNullOrEmpty(SelectedUnit)){ui.ShowStatus("请先在兵种库选择兵种");return;}
        if(tool is EditorTool.Unit or EditorTool.Owner&&Document?.Country(SelectedCountry)==null){ui.ShowStatus("请先添加并选择势力");return;}
        if(tool!=EditorTool.Select)FreeMoveEnabled=false;
        ActiveTool=tool;movingArmy=null;movingFrom=-1;touchInertia.Stop();ui.RefreshActiveCard();
        ui.ShowStatus(tool==EditorTool.Select?"选择模式：点击查看地块；拖动平移。":ScenarioDeployment.Title(tool)+(BrushEnabled?" · 单指涂抹，双指缩放；同一笔每块只处理一次。":" · 连续点击地块应用；拖动平移，返回可取消。"));
    }
    private static bool UnitTargetTool(EditorTool tool)=>tool is EditorTool.LevelUp or EditorTool.LevelDown or EditorTool.BuffAdd or EditorTool.BuffRemove or EditorTool.RemoveUnit;
    public void SetFreeMove(bool enabled)
    {
        FreeMoveEnabled=enabled;if(enabled)BrushEnabled=false;UseTool(EditorTool.Select);ui.Refresh();
        ui.ShowStatus(enabled?"自由移动已开启：选中地块中的单位，再点击任意目标；忽略链接、距离和海陆限制。":"已关闭自由移动。");
    }
    public void SelectSidebarUnit(int slot)
    {
        var area=Document?.Runtime.Area(SelectedAreaId);if(area==null||slot<0||slot>=area.Armies.Count)return;
        TargetArmySlot=slot;ui.Refresh();g_SoundRes.PlayCharSE(SELECT_WAV);
        if(FreeMoveEnabled){movingArmy=area.Armies[slot];movingFrom=area.Id;ui.ShowStatus($"已选中 {movingArmy.basicAbilities.name}；点击目标地块自由移动。");}
        else if(UnitTargetTool(ActiveTool))ApplyDeployment(area.Id);
        else ui.ShowStatus($"地块 #{area.Id} · {area.Armies[slot].basicAbilities.name} 已选中。");
    }
    public void ReorderSidebarUnit(int delta)
    {
        var area=Document?.Runtime.Area(SelectedAreaId);if(area==null||!Document.Enabled[area.Id])return;
        int next=TargetArmySlot+delta;if(next<0||next>=area.Armies.Count)return;
        Change(()=>{Document.MoveArmy(area.Id,TargetArmySlot,delta);TargetArmySlot=next;},"已调整驻军顺序，保留当前选中单位。");
    }
    public void ForkFaction()=>Change(()=>SelectedCountry=Document.ForkFaction(SelectedCountry),"已复制势力配置，插入原势力之后；未复制领土或驻军。");
    public void BeginGarrisonFork()
    {
        try{garrisonCopy=Document.CopyGarrison(SelectedAreaId);UseTool(EditorTool.ForkGarrison);ui.Refresh();ui.ShowStatus("已复制整组驻军（保留等级和buff）；点击其他地块补入，可连续放置。");}
        catch(InvalidDataException ex){ui.ShowStatus(ex.Message);}
    }
    public void EditSidebarUnit(EditorTool tool)
    {
        if(Document?.Runtime.Area(SelectedAreaId)?.Armies.ElementAtOrDefault(TargetArmySlot)==null)return;
        bool applied=false;Change(()=>{
            ScenarioDeployment.Apply(Document,SelectedAreaId,tool,SelectedCountry,SelectedUnit,TargetArmySlot,SelectedBuff,PlacementLevel,g_Scene.GetArea(SelectedAreaId).info.sea);
            TargetArmySlot=Math.Clamp(TargetArmySlot,0,Math.Max(0,Document.Runtime.Areas[SelectedAreaId].Armies.Count-1));applied=true;
        },ScenarioDeployment.Title(tool)+" · 已修改所选单位。");
        if(applied)g_SoundRes.PlayCharSE(tool is EditorTool.LevelUp or EditorTool.LevelDown?LV_UP_WAV:tool==EditorTool.RemoveUnit?CANCEL_WAV:BUFF_WAV);
    }
    public void ToggleSidebarBuff(ARMY_CARD buff)
    {
        var army=Document?.Runtime.Area(SelectedAreaId)?.Armies.ElementAtOrDefault(TargetArmySlot);if(army==null)return;
        SelectedBuff=buff;EditSidebarUnit(army.HasCard(buff)?EditorTool.BuffRemove:EditorTool.BuffAdd);
    }
    public void InteractArea(int id)
    {
        if(FreeMoveEnabled&&movingArmy!=null){
            if(id==movingFrom){movingArmy=null;SelectArea(id);return;}
            try{
                int slot=Document.Runtime.Areas[movingFrom].Armies.IndexOf(movingArmy);if(slot<0)throw new InvalidDataException("原单位已变化，请重新选择");
                Document.TransferArmy(movingFrom,slot,id);movingArmy=null;movingFrom=-1;SelectedAreaId=id;TargetArmySlot=Document.Runtime.Areas[id].Armies.Count-1;
                SyncPreview();ui.Refresh();ui.ShowArmySidebar();g_SoundRes.PlayCharSE(MOVE_WAV);ui.ShowStatus("已自由移动单位；未消耗行动力。" );
            }catch(InvalidDataException ex){ui.ShowStatus(ex.Message);}return;
        }
        SelectArea(id);
        if(FreeMoveEnabled&&Document.Runtime.Areas[id].Armies.Count>0){SelectSidebarUnit(Math.Min(TargetArmySlot,Document.Runtime.Areas[id].Armies.Count-1));return;}
        if(!UnitTargetTool(ActiveTool))ApplyDeployment(id);
        else ui.ShowStatus("请在右侧栏点击要处理的具体单位。");
    }
    public void ApplyDeployment(int id)=>ApplyDeploymentIds(new[]{id});
    private void ApplyDeploymentIds(IEnumerable<int> ids)
    {
        if(ActiveTool==EditorTool.Select)return;
        int applied=0,skipped=0;string error="";
        foreach(int id in ids){
            try{if(ActiveTool==EditorTool.ForkGarrison)Document.PasteGarrison(id,garrisonCopy);else ScenarioDeployment.Apply(Document,id,ActiveTool,SelectedCountry,SelectedUnit,TargetArmySlot,SelectedBuff,PlacementLevel,g_Scene.GetArea(id).info.sea);applied++;}
            catch(InvalidDataException ex){skipped++;if(error=="")error=ex.Message;}
        }
        if(applied>0){
            SyncPreview();ui.Refresh();
            // Map clicks already play the selection cue; switch painting needs
            // only one light selection cue per stroke, never a construction sound.
            SND_EFFECT? feedback=ActiveTool switch {
                EditorTool.Enable or EditorTool.Disable=>brushStroke?SELECT_WAV:null,
                EditorTool.Unit or EditorTool.ForkGarrison=>DRAFT_WAV,
                EditorTool.Owner or EditorTool.Abandon=>OCCUPY_WAV,
                EditorTool.LevelUp or EditorTool.LevelDown=>LV_UP_WAV,
                EditorTool.BuffAdd or EditorTool.BuffRemove=>BUFF_WAV,
                EditorTool.RemoveUnit or EditorTool.ClearConstruction or EditorTool.ClearInstallation=>CANCEL_WAV,
                _=>BUILD_WAV};
            if((!brushStroke||!brushFeedback)&&feedback.HasValue)g_SoundRes.PlayCharSE(feedback.Value);
            if(brushStroke)brushFeedback=true;
        }
        ui.ShowStatus(applied==0?error:$"{ScenarioDeployment.Title(ActiveTool)} · 已处理 {applied} 块"+(skipped==0?"；可继续操作。":$"，跳过 {skipped} 块：{error}"));
        Log($"Editor deployment: {ActiveTool}, applied={applied}, skipped={skipped}");
    }
    public void Change(Action action,string message)
    {
        if(Document==null)return;
        try{
            string definition=Document.MapDefinition;
            action();
            if(definition!=Document.MapDefinition){g_Scene.Release();InitScene(Document.Xml.Root,Document.SourcePath);FitMap();}
            SyncPreview();ui.Refresh();ui.ShowStatus(message);
        }catch(Exception ex){ui.ShowStatus(ex.Message);}
    }
    public bool Save(string name)
    {
        if(Document==null)return false;
        try{string path=Document.Save(name);ui.Refresh();ui.ShowStatus("已保存 XML + BIN："+path);Log("Scenario editor saved: "+path);return true;}
        catch(Exception ex){ui.ShowStatus("保存失败："+ex.Message);return false;}
    }
    public void SyncPreview()
    {
        if(Document==null)return;
        if(Document.Runtime.Country(SelectedCountry)==null)SelectedCountry=Document.Runtime.Countries.FirstOrDefault()?.id??"";
        Document.Runtime.RefreshRelations();
        if(movingArmy!=null&&(movingFrom<0||!Document.Runtime.Areas[movingFrom].Armies.Contains(movingArmy))){movingArmy=null;movingFrom=-1;}
        for(int id=0;id<g_Scene.areaCount;id++){
            var area=g_Scene.GetArea(id);var source=Document.Runtime.Areas[id];area.info.enable=Document.Enabled[id];area.country=source.Country;area.ClearAllArmy();
            area.info.constructionType=source.Construction;area.info.constructionLevel=source.ConstructionLevel;area.installationType=source.Installation;
            if(source.Country==null)continue;
            foreach(var army in source.Armies.Take(AREA_RENDER_ARMY_LIMIT))area.army[area.armyCount++]=army;
        }
        g_Scene.areaSelected=SelectedAreaId>=0?g_Scene.GetArea(SelectedAreaId):null;
        g_Scene.newRoundFlashing=false;g_Scene.RefreshDocumentAdjacency();g_Scene.visibleRenderAreaListValid=false;
    }
    public void FitMap()
    {
        if(!Ready)return;
        ui.ApplyCameraPadding();g_Scene.camera.SetPosAndScale(g_Scene.size[0]/2,g_Scene.size[1]/2,g_Scene.camera.MinimumScale);
    }
    public void Zoom(float factor)
    {
        if(!Ready)return;var c=g_Scene.camera;c.SetPosAndScale(c.centerPos[0],c.centerPos[1],Math.Clamp(c.scale*factor,c.MinimumScale,c.MaximumScale));
    }
    public override void Update(float delta)
    {
        if(reloadUI){reloadUI=false;ui.Dispose();ui=new(this);ui.Refresh();ui.ShowStatus("已重新载入界面布局");}
        ui.Update();if(!Ready||ui.IsLoading)return;
        touchInertia.Update(delta);if(touchInertia.GetSpeed(out float x,out float y))g_Scene.Move(-x*delta,-y*delta);
        g_Scene.Update(delta);
    }
    public override void Render(){if(Ready&&!ui.IsLoading)g_Scene.RenderPreview(ui.Workspace == EditorWorkspace.Countries ? SelectedCountry : null, showUnits:true, showAreaSelection:true,showOwnerFlags:true);ecGraphics.Instance().SetViewPoint(0,0,1);
        if(brushStroke&&!ui.ConfigurationOpen){for(int i=0;i<48;i++){float a=i*MathF.Tau/48,b=(i+1)*MathF.Tau/48;
            ecGraphics.Instance().RenderLine(brushPosition.X+MathF.Cos(a)*BrushRadius,brushPosition.Y+MathF.Sin(a)*BrushRadius,brushPosition.X+MathF.Cos(b)*BrushRadius,brushPosition.Y+MathF.Sin(b)*BrushRadius,0xffd8eaff,1);}}
        ecGraphics.Instance().Flush();ui.Render();}
    public override void TouchBegin(float x,float y,int index)
    {
        if(ui.IsLoading)return;
        if(!Ready&&!ui.IsOverUI(x,y))return;
        if(pointer.HasValue&&uiGesture)return;
        if(!pointer.HasValue){
            pointer=index;uiGesture=ui.IsOverUI(x,y);start=last=new(x,y);dragged=false;
            if(uiGesture){ui.Pointer(x,y,true);return;}
            ui.CancelPointer();
        }else if(ui.IsOverUI(x,y)||mapPointers.Count>=2)return;
        if(!Ready)return;
        mapPointers[index]=new(x,y);g_Scene.camera.SetAutoFixPos(false);
        if(mapPointers.Count==1){
            if(BrushEnabled&&ActiveTool!=EditorTool.Select){brushStroke=true;brushFeedback=false;brushedAreas.Clear();Document.BeginEditGroup();brushPosition=new(x,y);ApplyBrushSegment(brushPosition,brushPosition);}
            else touchInertia.TouchBegin(x,y,index);
        }else{FinishBrush(true);dragged=true;touchInertia.Stop();}
    }
    public override void TouchMove(float x,float y,int index)
    {
        if(uiGesture){if(pointer==index)ui.Pointer(x,y,true);return;}
        if(!Ready||!mapPointers.TryGetValue(index,out var previous))return;
        if(brushStroke&&mapPointers.Count==1){ApplyBrushSegment(previous,new(x,y));brushPosition=new(x,y);mapPointers[index]=brushPosition;dragged=true;return;}
        if(mapPointers.Count==2){
            var other=mapPointers.First(p=>p.Key!=index).Value;var current=new Vector2(x,y);
            var oldMid=(previous+other)/2;var newMid=(current+other)/2;
            float oldDistance=Vector2.Distance(previous,other),newDistance=Vector2.Distance(current,other);
            if(oldDistance>1&&newDistance>1){
                var camera=g_Scene.camera;var graphics=ecGraphics.Instance();float oldScale=camera.scale;
                float nextScale=Math.Clamp(oldScale*newDistance/oldDistance,camera.MinimumScale,camera.MaximumScale);
                var half=new Vector2(graphics.screenW/2f,graphics.screenH/2f);
                var world=new Vector2(camera.centerPos[0],camera.centerPos[1])+(oldMid-half)/oldScale;
                var center=world-(newMid-half)/nextScale;camera.SetPosAndScale(center.X,center.Y,nextScale);
            }
            mapPointers[index]=current;dragged=true;return;
        }
        if(Vector2.Distance(start,new(x,y))>4)dragged=true;
        touchInertia.TouchMove(x,y,index);g_Scene.Move(previous.X-x,previous.Y-y);last=new(x,y);mapPointers[index]=last;
    }
    public override void TouchEnd(float x,float y,int index)
    {
        if(uiGesture){if(pointer==index){ui.Pointer(x,y,false);pointer=null;}return;}
        if(!Ready||!mapPointers.Remove(index))return;
        if(brushStroke){ApplyBrushSegment(brushPosition,new(x,y));FinishBrush();pointer=null;g_Scene.camera.SetAutoFixPos(true);return;}
        if(mapPointers.Count>0){
            var other=mapPointers.First();pointer=other.Key;start=last=other.Value;dragged=true;
            touchInertia.Init();touchInertia.TouchBegin(last.X,last.Y,other.Key);return;
        }
        pointer=null;
        touchInertia.TouchEnd(x,y,index);g_Scene.camera.SetAutoFixPos(true);
        if(dragged)return;touchInertia.Stop();
        g_Scene.ScreenToScene(ref x,ref y);
        // Editor picking includes disabled regions so they can be enabled again.
        int id=g_Scene.DocumentMap?.HitTest(x,y)??(ushort)g_Scene.areaMark.GetMark((int)x,(int)y);
        if(id>=0&&id<g_Scene.areaCount)InteractArea(id);
    }
    private void ApplyBrushSegment(Vector2 from,Vector2 to)
    {
        if(ui.IsOverUI(to.X,to.Y))return;
        var hits=new HashSet<int>();int steps=Math.Max(1,(int)MathF.Ceiling(Vector2.Distance(from,to)/Math.Max(3,BrushRadius*.5f)));
        for(int i=0;i<=steps;i++){
            var p=Vector2.Lerp(from,to,i/(float)steps);
            if(ui.IsOverUI(p.X,p.Y))continue;
            if(g_Scene.DocumentMap is {} map){
                float x=p.X,y=p.Y;g_Scene.ScreenToScene(ref x,ref y);
                foreach(int id in ScenarioBrush.HitRegions(map.Geometry,new(x/map.Scale,y/map.Scale),BrushRadius/g_Scene.camera.scale/map.Scale))hits.Add(id);
            }else{
                for(float dy=-BrushRadius;dy<=BrushRadius;dy+=4)for(float dx=-BrushRadius;dx<=BrushRadius;dx+=4){
                    if(dx*dx+dy*dy>BrushRadius*BrushRadius)continue;
                    float x=p.X+dx,y=p.Y+dy;g_Scene.ScreenToScene(ref x,ref y);
                    int id=(ushort)g_Scene.areaMark.GetMark((int)x,(int)y);if(id<g_Scene.areaCount)hits.Add(id);
                }
            }
        }
        var fresh=hits.Where(id=>brushedAreas.Add(id)).Order().ToArray();if(fresh.Length>0)ApplyDeploymentIds(fresh);
    }
    private void FinishBrush(bool cancel=false)
    {
        if(!brushStroke)return;brushStroke=false;Document.EndEditGroup(cancel);brushedAreas.Clear();
        if(cancel)SyncPreview();ui.Refresh();
    }
    public override void TouchCancel(float x,float y,int index)
    {
        if(pointer!=index&&!mapPointers.ContainsKey(index))return;
        FinishBrush(true);
        ui.CancelPointer();pointer=null;mapPointers.Clear();touchInertia.Stop();g_Scene.camera.SetAutoFixPos(true);
    }
    public override void ScrollWheel(float x,float delta,float y){if(Ready&&!ui.IsOverUI(x,y))g_Scene.ZoomPreviewAt(x,y,MathF.Pow(1.15f,delta));}
    public override void KeyDown(int key)
    {
        if(ui.KeyDown(key))return;
        if(key==(int)Keys.F5)reloadUI=true;
        bool ctrl=Keyboard.GetState().IsKeyDown(Keys.LeftControl)||Keyboard.GetState().IsKeyDown(Keys.RightControl);
        if(ctrl&&key==(int)Keys.S)ui.Save();
        if(ctrl&&key==(int)Keys.Z)Change(()=>Document.Undo(),"已撤销");
        if(ctrl&&key==(int)Keys.Y)Change(()=>Document.Redo(),"已重做");
    }
    public override bool BackPressed(){if(ui.IsLoading||ui.HandleNestedBack()||ui.CloseConfiguration())return true;
        if(movingArmy!=null){movingArmy=null;movingFrom=-1;ui.ShowStatus("已取消当前单位的移动选择。");return true;}
        if(ActiveTool!=EditorTool.Select){FinishBrush();UseTool(EditorTool.Select);return true;}
        if(FreeMoveEnabled){SetFreeMove(false);return true;}
        ui.ConfirmDiscard(()=>CStateManager.Instance().SetCurState(MENU));return true;}
    public override bool OnEvent(Event evt)=>false;
    public void ReleaseGame(){g_Scene.Release();if(resourcesLoaded)g_GameRes.Release();resourcesLoaded=false;}
    public override void OnExit(){pointer=null;mapPointers.Clear();ui?.Dispose();ui=null;ReleaseGame();Document=null;GUIManager.Instance().FreeAllChild();}
}
