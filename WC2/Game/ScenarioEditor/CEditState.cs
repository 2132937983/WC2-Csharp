using System.Globalization;
using System.Xml.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using WC2.ScenarioEditor;

namespace WC2;

public enum EditorTool { Select, Enable, Disable, Owner, Unit }

/// <summary>Scenario editor. Original lifecycle, inertial map dragging and click selection
/// restored from CEditState in the shipped x86_64 SO (0x64150–0x64886).
/// Scenario edits use an independent XML document; no battle turn/AI is run.</summary>
public sealed class CEditState : CBaseState
{
    public static string PendingFile = "conquest_11.xml";
    public static bool StartRequested;
    public readonly CTouchInertia touchInertia = new();
    public int renderMode, mapId=1;
    public ScenarioDocument Document { get; private set; }
    public int SelectedAreaId { get; private set; } = -1;
    public string SelectedCountry { get; set; } = "";
    public string SelectedUnit { get; set; } = "";
    public EditorTool ActiveTool { get; private set; }
    public bool Ready => Document != null;
    private ScenarioEditorUI ui;
    internal ScenarioEditorUI UI => ui;
    private Vector2 start,last;
    private int? pointer;
    private bool uiGesture,dragged,reloadUI;
    private bool resourcesLoaded;
    public CEditState(){stateId=EDIT;exist=true;}
    public override void OnEnter()
    {
        GUIManager.Instance().currentState=this;GUIMotionManager.Instance().currentState=this;
        // The native OnEnter registers receivers, fades in and initializes the
        // map/resources. Heavy Hex generation is deliberately absent here.
        ui=new(this);ui.ShowStatus("正在载入关卡…");
        InitGame();GUIManager.Instance().FadeIn(-1);
    }
    public void InitGame()
    {
        g_GameRes.Load();resourcesLoaded=true;touchInertia.Init();
        try{Open(PendingFile);}catch(Exception ex){ui.ShowStatus("载入失败："+ex.Message);Log("Editor load failed: "+ex);}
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
            }else if(input.Root?.Name=="board-package"||input.Root?.Name=="map"){
                g_Scene.Init(null,1,MAP_RENDER_MODE.LAYERED,file,false);
                Document=ScenarioDocument.New(file,g_Scene.areaCount);
            }else throw new InvalidDataException("请选择关卡 XML 或已有地图套件 XML");
        }catch{
            Document=old;
            if(old!=null){g_Scene.Release();InitScene(old.Xml.Root,old.SourcePath);SyncPreview();}
            throw;
        }
        PendingFile=file;SelectedAreaId=-1;ActiveTool=EditorTool.Select;SelectedCountry=(string)Document.Countries.FirstOrDefault()?.Attribute("id")??"";
        touchInertia.Stop();SyncPreview();ui.Refresh();FitMap();
        ui.ShowStatus($"已载入 {g_Scene.areaCount} 个地块；拖动平移、滚轮缩放，点击选取。只编辑关卡层。");
        Log($"Scenario editor ready: {g_Scene.areaCount} areas, {Document.Countries.Count()} countries");
    }
    public void NewScenario()
    {
        if(Document==null)return;
        var previous=Document;Document=ScenarioDocument.New(previous.MapDefinition,g_Scene.areaCount,previous.MapId,previous.RenderMode);
        SelectedAreaId=-1;ActiveTool=EditorTool.Select;SelectedCountry="";SyncPreview();ui.Refresh();ui.ShowStatus("已保留地图，清空关卡势力与布兵；请添加势力。");
    }
    public void SelectArea(int id)
    {
        if(Document==null||id<0||id>=Document.Enabled.Length)return;
        SelectedAreaId=id;g_Scene.areaSelected=g_Scene.GetArea(id);ui.RefreshSelection();
        Log($"Editor selected area {id}, enabled={Document.Enabled[id]}");
    }
    public void UseTool(EditorTool tool)
    {
        if(tool==EditorTool.Unit&&string.IsNullOrEmpty(SelectedUnit)){ui.ShowStatus("请先在兵种库选择兵种");return;}
        ActiveTool=tool;touchInertia.Stop();ui.RefreshActiveCard();
        ui.ShowStatus(tool==EditorTool.Select?"选择模式：点击查看地块；拖动平移。":"已选工具；可连续点击多个地块应用。拖动仍为平移，取消部署可返回选择模式。");
    }
    public void ApplyCard(int id)
    {
        if(ActiveTool==EditorTool.Select)return;
        Change(()=>{
            switch(ActiveTool){
                case EditorTool.Enable:Document.SetEnabled(id,true);break;
                case EditorTool.Disable:Document.SetEnabled(id,false);break;
                case EditorTool.Owner:Document.SetOwner(id,SelectedCountry);break;
                case EditorTool.Unit:Document.AddArmy(id,SelectedCountry,SelectedUnit);break;
            }
        },$"已应用到地块 #{id}；可继续点选其他目标。");
    }
    public void Change(Action action,string message)
    {
        if(Document==null)return;
        try{action();SyncPreview();ui.Refresh();ui.ShowStatus(message);}catch(Exception ex){ui.ShowStatus(ex.Message);}
    }
    public void Save(string name)
    {
        if(Document==null)return;
        try{string path=Document.Save(name);ui.ShowStatus("已保存："+path);Log("Scenario editor saved: "+path);}
        catch(Exception ex){ui.ShowStatus("保存失败："+ex.Message);}
    }
    public void SyncPreview()
    {
        if(Document==null)return;
        static int Int(XElement e,string key,int fallback=0)=>(int?)e?.Attribute(key)??fallback;
        var countries=Document.Countries.ToDictionary(e=>(string)e.Attribute("id"),e=>new CCountry{
            id=(string)e.Attribute("id"),name=(string)e.Attribute("name")??(string)e.Attribute("id"),
            alliance=BattleScenario.ParseAlliance((string)e.Attribute("alliance")),ai=Int(e,"ai",1)!=0,
            tech=Int(e,"techlevel",1),money=Int(e,"money"),industry=Int(e,"industry"),
            r=(byte)Math.Clamp(Int(e,"r",255),0,255),g=(byte)Math.Clamp(Int(e,"g",255),0,255),
            b=(byte)Math.Clamp(Int(e,"b",255),0,255),a=(byte)Math.Clamp(Int(e,"a",100),0,255)});
        var areas=Document.Areas.ToDictionary(e=>(int)e.Attribute("id"));
        for(int id=0;id<g_Scene.areaCount;id++){
            var area=g_Scene.GetArea(id);area.info.enable=Document.Enabled[id];area.country=null;area.ClearAllArmy();
            area.info.constructionType=NO_CONSTRUCTION;area.info.constructionLevel=0;area.installationType=NO_INSTALLATION;
            if(!areas.TryGetValue(id,out var source)||!countries.TryGetValue((string)source.Attribute("country")??"",out var country))continue;
            area.country=country;country.areaIdList.Add(id);
            area.info.constructionType=(CONSTRUCTION_TYPE)BattleScenario.ParseConstruction((string)source.Attribute("construction"));
            area.info.constructionLevel=Int(source,"level");area.installationType=(INSTALLATION_TYPE)BattleScenario.ParseInstallation((string)source.Attribute("installation"));
            foreach(var entry in source.Elements("army").Take(AREA_RENDER_ARMY_LIMIT)){
                var def=CObjectDef.Instance().armyDefsById.Values.FirstOrDefault(d=>d.name==(string)entry.Attribute("type"));
                if(def==null)continue;var army=new CArmy();army.Init(def,country);
                army.level=Math.Clamp(Int(entry,"level"),0,MAX_ARMY_LEVEL);army.cards=Int(entry,"cards");army.ResetMaxStrength(false);army.hp=army.GetMaxStrength();
                area.army[area.armyCount++]=army;
            }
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
        ui.Update();if(!Ready)return;
        touchInertia.Update(delta);if(touchInertia.GetSpeed(out float x,out float y))g_Scene.Move(-x*delta,-y*delta);
        g_Scene.Update(delta);
    }
    public override void Render(){if(Ready)g_Scene.Render();ecGraphics.Instance().SetViewPoint(0,0,1);ecGraphics.Instance().Flush();ui.Render();}
    public override void TouchBegin(float x,float y,int index)
    {
        if(pointer.HasValue)return;pointer=index;uiGesture=ui.IsOverUI(x,y);ui.Pointer(x,y,true);start=last=new(x,y);dragged=false;
        if(!uiGesture&&Ready){touchInertia.TouchBegin(x,y,index);g_Scene.camera.SetAutoFixPos(false);}
    }
    public override void TouchMove(float x,float y,int index)
    {
        if(pointer!=index)return;ui.Pointer(x,y,true);if(uiGesture||!Ready)return;
        if(Vector2.Distance(start,new(x,y))>4)dragged=true;
        touchInertia.TouchMove(x,y,index);g_Scene.Move(last.X-x,last.Y-y);last=new(x,y);
    }
    public override void TouchEnd(float x,float y,int index)
    {
        if(pointer!=index)return;ui.Pointer(x,y,false);pointer=null;
        if(uiGesture||!Ready)return;
        touchInertia.TouchEnd(x,y,index);g_Scene.camera.SetAutoFixPos(true);
        if(dragged)return;touchInertia.Stop();
        g_Scene.ScreenToScene(ref x,ref y);
        // Editor picking includes disabled regions so they can be enabled again.
        int id=g_Scene.DocumentMap?.HitTest(x,y)??(ushort)g_Scene.areaMark.GetMark((int)x,(int)y);
        if(id>=0&&id<g_Scene.areaCount){SelectArea(id);ApplyCard(id);}
    }
    public override void TouchCancel(float x,float y,int index){if(pointer!=index)return;ui.Pointer(x,y,false);pointer=null;touchInertia.Stop();}
    public override void ScrollWheel(float x,float delta,float y){if(!ui.IsOverUI(x,y))Zoom(MathF.Pow(1.15f,delta));else ui.Wheel(x,y,delta);}
    public override void KeyDown(int key)
    {
        if(key==(int)Keys.F5)reloadUI=true;
        bool ctrl=Keyboard.GetState().IsKeyDown(Keys.LeftControl)||Keyboard.GetState().IsKeyDown(Keys.RightControl);
        if(ctrl&&key==(int)Keys.S)ui.Save();
        if(ctrl&&key==(int)Keys.Z)Change(()=>Document.Undo(),"已撤销");
        if(ctrl&&key==(int)Keys.Y)Change(()=>Document.Redo(),"已重做");
    }
    public override bool BackPressed(){ui.ConfirmDiscard(()=>CStateManager.Instance().SetCurState(MENU));return true;}
    public override bool OnEvent(Event evt)=>false;
    public void ReleaseGame(){g_Scene.Release();if(resourcesLoaded)g_GameRes.Release();resourcesLoaded=false;}
    public override void OnExit(){pointer=null;ui?.Dispose();ui=null;ReleaseGame();Document=null;GUIManager.Instance().FreeAllChild();}
}
