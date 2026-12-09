using Myra.Graphics2D.UI;
using WC2.MyraXml;
using Button=Myra.Graphics2D.UI.Button;

namespace WC2.ScenarioEditor;

internal sealed class ScenarioDeploymentUI
{
    private readonly CEditState state;
    private readonly Widget root;
    private readonly Action<Action> enqueue;
    private readonly Action<string,string,string,Action<string>> beginInput;
    private readonly Action close;
    private string mode="Main",section="Territory",query="",unitType="",armyType="";
    private int page;
    private string[] options=[];
    private CArmy singleBuffTarget;
    private int singleBuffArea=-1;
    public string Mode=>mode;
    public int OptionCount=>options.Length;
    private T Find<T>(string id)where T:Widget=>root.FindChildById<T>(id)??throw new InvalidDataException("布置界面缺少 "+id);
    public ScenarioDeploymentUI(CEditState state,Widget root,Action<Action> enqueue,Action<string,string,string,Action<string>> beginInput,Action close)
    {
        this.state=state;this.root=root;this.enqueue=enqueue;this.beginInput=beginInput;this.close=close;
        foreach(string s in new[]{"Territory","Units","Structures"}){string selected=s;Bind("dep"+s+"Tab",()=>{section=selected;mode="Main";Refresh();});}
        foreach(var (id,tool) in new[]{("depEnable",EditorTool.Enable),("depDisable",EditorTool.Disable),("depOwner",EditorTool.Owner),
            ("depAbandon",EditorTool.Abandon),("depSelect",EditorTool.Select),("depPlaceUnit",EditorTool.Unit),("depRemoveUnit",EditorTool.RemoveUnit),
            ("depLevelUp",EditorTool.LevelUp),("depLevelDown",EditorTool.LevelDown),("depCity",EditorTool.City),("depIndustry",EditorTool.Industry),
            ("depAirport",EditorTool.Airport),("depFort",EditorTool.Fort),("depEntrenchment",EditorTool.Entrenchment),
            ("depAntiaircraft",EditorTool.Antiaircraft),("depRadar",EditorTool.Radar),("depClearConstruction",EditorTool.ClearConstruction),("depClearInstallation",EditorTool.ClearInstallation)}){
            var action=tool;Bind(id,()=>Activate(action));
        }
        Bind("depChooseUnit",()=>Open("Units"));Bind("depUnitType",()=>Open("UnitType"));Bind("depArmyType",()=>Open("ArmyType"));
        Bind("depBuffAdd",()=>Open("BuffAdd"));Bind("depBuffRemove",()=>Open("BuffRemove"));
        Bind("depSearch",()=>beginInput("depSearch","搜索名称或单位 ID",query,Search));Bind("depSearchClear",()=>Search(""));
        Bind("depPrevious",()=>{page--;RefreshCatalog();});Bind("depNext",()=>{page++;RefreshCatalog();});Bind("depCatalogBack",()=>Back());
        for(int i=0;i<10;i++){int row=i;Bind("depRow"+i,()=>Choose(row));}
        Bind("depPlaceLevelMinus",()=>SetLevel((state.PlacementLevel-1).ToString()));Bind("depPlaceLevelPlus",()=>SetLevel((state.PlacementLevel+1).ToString()));
        Bind("depPlaceLevel",()=>beginInput("depPlaceLevel","放置等级 0 - 4",state.PlacementLevel.ToString(),SetLevel));
        foreach(string id in new[]{"depInteraction","depTrayMode"})Bind(id,()=>{state.BrushEnabled=!state.BrushEnabled;Refresh();});
        foreach(string id in new[]{"depBrushMinus","depTrayMinus"})Bind(id,()=>{state.BrushRadius=Math.Max(6,state.BrushRadius-6);Refresh();});
        foreach(string id in new[]{"depBrushPlus","depTrayPlus"})Bind(id,()=>{state.BrushRadius=Math.Min(60,state.BrushRadius+6);Refresh();});
        Bind("depTrayCancel",()=>{state.UseTool(EditorTool.Select);Refresh();});
        Bind("depTrayUndo",()=>state.Change(()=>state.Document.Undo(),"已撤销一次布置；整笔涂抹会一并撤销。"));
        Bind("depTrayRedo",()=>state.Change(()=>state.Document.Redo(),"已重做一次布置。"));
        Bind("depFreeMove",()=>{state.SetFreeMove(!state.FreeMoveEnabled);close();Refresh();});
    }
    private void Bind(string id,Action action)=>Find<Button>(id).Click+=(_,_)=>enqueue(()=>{GUIButton.PlayClickSound?.Invoke();action();});
    private void Caption(string id,string text)
    {
        var control=Find<RoutedLegacyButton>(id);var button=control.Original;button.SetText(text);
        float available=(control.Width??178)-12*(ecGraphics.Instance().widthMode==3?2:1);
        while(button.text!=null&&text.Length>0&&button.text.GetStringWidth(0,true)*button.TextRenderScale>available){text=text[..^1];button.SetText(text+"...");}
    }
    private void SetLevel(string value)
    {
        if(!int.TryParse(value,out int level)||level<0||level>MAX_ARMY_LEVEL){state.UI.ShowStatus("放置等级请输入 0 - 4");return;}
        state.PlacementLevel=level;Refresh();
    }
    public bool InputText(string id,string value)
    {
        if(id=="depSearch"){Search(value);return true;}
        if(id=="depPlaceLevel"){SetLevel(value);return true;}
        return false;
    }
    private void Activate(EditorTool tool)
    {
        state.UseTool(tool);if(state.ActiveTool==tool){mode="Main";close();Refresh();}
    }
    private void Search(string value){query=value.Length>80?value[..80]:value;page=0;RefreshCatalog();}
    private void Open(string next){mode=next;query="";page=0;Refresh();}
    public bool Back()
    {
        if(mode=="Main")return false;
        if(mode=="BuffUnit"){close();return true;}
        mode=mode is "UnitType" or "ArmyType"?"Units":"Main";query="";page=0;Refresh();return true;
    }
    public void ResetView(){mode="Main";query="";page=0;singleBuffTarget=null;singleBuffArea=-1;}
    public void OpenUnitBuffCatalog()
    {
        singleBuffArea=state.SelectedAreaId;singleBuffTarget=state.Document?.Runtime.Area(singleBuffArea)?.Armies.ElementAtOrDefault(state.TargetArmySlot);
        if(singleBuffTarget==null)return;
        section="Units";Open("BuffUnit");
    }
    private static string Category(string key)=>key switch{
        ""=>"全部","infantry"=>"步兵","armor"=>"装甲","artillery"=>"火炮","navy"=>"海军","transport"=>"运输","air"=>"航空",
        "panzer"=>"装甲车","tank"=>"坦克","heavytank"=>"重型坦克","rocket"=>"火箭炮","destroyer"=>"驱逐舰","cruiser"=>"巡洋舰",
        "battleship"=>"战列舰","aircraftcarrier"=>"航空母舰","carrier"=>"运输船","airstrike"=>"空袭","bomber"=>"轰炸",
        "airborne"=>"空降","nuclearbomb"=>"核弹","eliteinfantry"=>"精锐步兵","realbomber"=>"轰炸机",_=>key};
    public void Refresh()
    {
        if(state.Document==null)return;
        Find<Panel>("deploymentMain").Visible=mode=="Main";Find<Panel>("deploymentCatalog").Visible=mode!="Main";
        foreach(string s in new[]{"Territory","Units","Structures"}){
            Find<Panel>("dep"+s+"Page").Visible=section==s;
            Find<RoutedLegacyButton>("dep"+s+"Tab").Original.greyValue=section==s?1:.55f;
        }
        Find<LegacyCaption>("depCountry").Text="当前势力："+(state.SelectedCountry==""?"未选择":Short(state.SelectedCountry,12));
        Caption("depChooseUnit",state.SelectedUnit==""?"选择兵种":"兵种："+state.SelectedUnit);
        Caption("depPlaceLevel",state.PlacementLevel.ToString());Find<Button>("depPlaceLevelMinus").Enabled=state.PlacementLevel>0;Find<Button>("depPlaceLevelPlus").Enabled=state.PlacementLevel<MAX_ARMY_LEVEL;
        var army=state.Document.Runtime.Area(state.SelectedAreaId)?.Armies.ElementAtOrDefault(state.TargetArmySlot);
        Find<LegacyCaption>("depArmyInfo").Text=army==null?"选择地块后，可在右侧驻军栏选单位、改等级和buff。":$"地块 #{state.SelectedAreaId}：{Short(army.basicAbilities.name,24)} · 等级 {army.level} · buff {army.cards}";
        Caption("depFreeMove",state.FreeMoveEnabled?"移动：开":"移动：关");
        Caption("depInteraction",state.BrushEnabled?"交互：笔刷":"交互：点击");Find<LegacyCaption>("depBrushSize").Text=$"笔刷半径 {state.BrushRadius:0}";
        Caption("depTrayMode",state.BrushEnabled?"笔刷":"点击");Find<LegacyCaption>("depTraySize").Text=state.BrushRadius.ToString("0");
        foreach(string id in new[]{"depBrushMinus","depTrayMinus"})Find<Button>(id).Enabled=state.BrushRadius>6;
        foreach(string id in new[]{"depBrushPlus","depTrayPlus"})Find<Button>(id).Enabled=state.BrushRadius<60;
        string detail=state.ActiveTool==EditorTool.Unit?state.SelectedUnit:state.ActiveTool is EditorTool.BuffAdd or EditorTool.BuffRemove?ScenarioDeployment.BuffTitle(state.SelectedBuff):"";
        Find<LegacyCaption>("depTrayTitle").Text=ScenarioDeployment.Title(state.ActiveTool)+(detail==""?"":" · "+Short(detail,14));
        Find<LegacyCaption>("depTrayInfo").Text=$"势力 {Short(state.SelectedCountry,12)}";
        Find<Button>("depTrayUndo").Enabled=state.Document.CanUndo;
        Find<Button>("depTrayRedo").Enabled=state.Document.CanRedo;
        if(mode!="Main")RefreshCatalog();
    }
    private static string Short(string text,int length)=>text.Length>length?text[..length]+"...":text;
    private void RefreshCatalog()
    {
        if(mode=="Main")return;
        options=mode switch{
            "Units"=>ScenarioDocument.SearchUnits(unitType,armyType,"").Where(a=>ScenarioDeployment.IsPlaceableUnitType(a.unitType)&&(a.name.Contains(query,StringComparison.OrdinalIgnoreCase)||a.id.ToString()==query)).Select(a=>a.name).ToArray(),
            "UnitType"=>new[]{""}.Concat(CObjectDef.Instance().unitTypes.Where(ScenarioDeployment.IsPlaceableUnitType).Order()).ToArray(),
            "ArmyType"=>new[]{""}.Concat(CObjectDef.Instance().armyTypeUnitTypes.Where(p=>ScenarioDeployment.IsPlaceableUnitType(p.Value)&&(unitType==""||p.Value==unitType)).Select(p=>p.Key).Order()).ToArray(),
            _=>EditorBuffCatalog.Search(query).Select(e=>e.Id).ToArray()};
        if(mode is "UnitType" or "ArmyType"&&query!="")options=options.Where(n=>(n+" "+Category(n)).Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        int pages=Math.Max(1,(options.Length+9)/10);page=Math.Clamp(page,0,pages-1);
        Caption("depSearch",query==""?mode.StartsWith("Buff")?"选择要处理的 buff":"搜索名称或单位 ID...":query);
        Caption("depUnitType","一级："+Category(unitType));Caption("depArmyType","二级："+Category(armyType));
        Find<Button>("depUnitType").Visible=Find<Button>("depArmyType").Visible=mode=="Units";
        Find<LegacyCaption>("depBuffScope").Visible=mode.StartsWith("Buff");
        Find<LegacyCaption>("depBuffScope").Text=mode=="BuffUnit"?"当前单位："+Short(singleBuffTarget?.basicAbilities.name??"",24)+" · 点击切换状态":
            $"批量{(mode=="BuffAdd"?"添加":"移除")} · 第 {state.TargetArmySlot+1} 槽 · 可连续点选或笔刷";
        for(int i=0;i<10;i++){
            int index=page*10+i;var row=Find<RoutedLegacyButton>("depRow"+i);row.Visible=index<options.Length;
            var preview=Find<LegacyUnitPreview>("depUnitImage"+i);preview.Visible=row.Visible&&mode=="Units";
            if(!row.Visible)continue;string name=options[index];preview.Unit=mode=="Units"?name:"";
            var buff=mode.StartsWith("Buff")?EditorBuffCatalog.Find(name):null;
            bool applied=mode=="BuffUnit"&&singleBuffTarget?.HasCard(buff.Kind)==true;
            Caption("depRow"+i,buff!=null?(mode=="BuffUnit"?(applied?"已启用 · ":"未启用 · "):"")+buff.Name:mode=="Units"?name:Category(name)+(name==""?"":" · "+name));
            row.Original.greyValue=mode!="BuffUnit"||applied?1:.65f;
        }
        Find<LegacyCaption>("depEmpty").Visible=options.Length==0;
        Find<LegacyCaption>("depPage").Text=$"{page+1} / {pages} · {options.Length} 项";
        Find<Button>("depPrevious").Enabled=page>0;Find<Button>("depNext").Enabled=page+1<pages;
    }
    private void Choose(int row)
    {
        int index=page*10+row;if(index>=options.Length)return;string value=options[index];
        if(mode=="Units"){state.SelectedUnit=value;Activate(EditorTool.Unit);return;}
        if(mode=="UnitType"){unitType=value;armyType="";Open("Units");return;}
        if(mode=="ArmyType"){armyType=value;Open("Units");return;}
        var buff=EditorBuffCatalog.Find(value);if(buff==null)return;
        if(mode=="BuffUnit"){
            var area=state.Document.Runtime.Area(singleBuffArea);int slot=area?.Armies.IndexOf(singleBuffTarget)??-1;
            if(slot<0||state.SelectedAreaId!=singleBuffArea){state.UI.ShowStatus("原单位已变化，请重新选择。");close();return;}
            state.TargetArmySlot=slot;state.ToggleSidebarBuff(buff.Kind);Refresh();return;
        }
        bool add=mode=="BuffAdd";state.SelectedBuff=buff.Kind;Activate(add?EditorTool.BuffAdd:EditorTool.BuffRemove);
    }
}
