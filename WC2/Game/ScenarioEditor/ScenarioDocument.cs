using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace WC2.ScenarioEditor;

/// <summary>Editable scenario layer. The source XML (including unknown attributes and buffs)
/// stays intact; map geometry, geography and logical IDs are external resources.</summary>
public sealed class ScenarioDocument
{
    public XDocument Xml { get; private set; }
    public bool[] Enabled { get; private set; }
    public bool Dirty { get; private set; }
    public string SourcePath { get; }
    public string MapDefinition => (string)Xml.Root.Attribute("map-definition") ?? "";
    public int MapId => (int?)Xml.Root.Attribute("map") ?? 1;
    public bool WrapX => (string)Xml.Root.Attribute("map-wrap-x") == "true";
    public MAP_RENDER_MODE RenderMode => BattleScenario.ParseMapRenderMode((string)Xml.Root.Attribute("map-render-mode"),SourcePath);
    private readonly Stack<(string Xml, bool[] Enabled)> undo = new(), redo = new();
    private ScenarioDocument(XDocument xml,string path,int count) { Xml=xml;SourcePath=path;Enabled=Enumerable.Repeat(true,count).ToArray(); }
    public XElement List(string name) => Xml.Root.Elements("list").FirstOrDefault(e=>(string)e.Attribute("name")==name);
    public IEnumerable<XElement> Countries => List("country")?.Elements("country") ?? [];
    public IEnumerable<XElement> Areas => List("area")?.Elements("area") ?? [];
    public XElement Country(string id) => Countries.FirstOrDefault(e=>(string)e.Attribute("id")==id);
    public XElement Area(int id) => Areas.FirstOrDefault(e=>(int?)e.Attribute("id")==id);
    public static ScenarioDocument New(string mapDefinition,int count,int mapId=1,MAP_RENDER_MODE mode=MAP_RENDER_MODE.LAYERED) =>
        new(new XDocument(new XElement("battle",new XAttribute("map",mapId),new XAttribute("map-render-mode",mode==MAP_RENDER_MODE.LEGACY?"legacy":"layered"),
            new XAttribute("map-definition",mapDefinition),new XAttribute("map-wrap-x","false"),
            new XElement("list",new XAttribute("name","country")),new XElement("list",new XAttribute("name","area")))),GetPath("conquest_11.xml"),count);
    public static XDocument Read(string path)
    {
        using var reader=System.Xml.XmlReader.Create(GetPath(path),new(){DtdProcessing=System.Xml.DtdProcessing.Prohibit});
        return XDocument.Load(reader);
    }
    public static ScenarioDocument Load(string path,int count)
    {
        var xml=Read(path);if(xml.Root?.Name!="battle")throw new InvalidDataException("请选择关卡 battle XML");
        var result=new ScenarioDocument(xml,GetPath(path),count);
        foreach(string name in new[]{"country","area"})if(result.List(name)==null)xml.Root.Add(new XElement("list",new XAttribute("name",name)));
        var ids=result.Countries.Select(e=>(string)e.Attribute("id")).ToArray();
        if(ids.Any(string.IsNullOrWhiteSpace)||ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("势力 ID 缺失或重复");
        var areas=result.Areas.ToArray();
        if(areas.Any(e=>(int?)e.Attribute("id") is not int id || id<0||id>=count)||areas.Select(e=>(int)e.Attribute("id")).Distinct().Count()!=areas.Length)
            throw new InvalidDataException("关卡地块 ID 与地图不匹配");
        if(areas.Any(e=>!ids.Contains((string)e.Attribute("country"))))throw new InvalidDataException("地块引用了不存在的势力");
        string switches=(string)xml.Root.Attribute("areasenable");
        if(!string.IsNullOrWhiteSpace(switches))result.ReadSwitches(result.Resolve(switches));
        return result;
    }
    public string Resolve(string value)
    {
        if(value.StartsWith("user://")||value.StartsWith("asset://")||Path.IsPathRooted(value))return GetPath(value);
        string local=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath)!,value));
        return File.Exists(local)?local:GetPath(value);
    }
    public void ReadSwitches(string path)
    {
        using var r=new BinaryReader(File.OpenRead(path));
        if(r.ReadInt32()!=Enabled.Length||r.BaseStream.Length!=4+Enabled.Length)throw new InvalidDataException("地块开关数量与地图不一致");
        var bytes=r.ReadBytes(Enabled.Length);for(int i=0;i<Enabled.Length;i++)Enabled[i]=bytes[i]!=0;
    }
    private XElement EnsureArea(int id)
    {
        CheckArea(id);var area=Area(id);if(area!=null)return area;
        area=new XElement("area",new XAttribute("id",id),new XAttribute("construction","none"),new XAttribute("level",0),new XAttribute("installation","none"));
        List("area").Add(area);return area;
    }
    private void CheckArea(int id) { if(id<0||id>=Enabled.Length)throw new ArgumentOutOfRangeException(nameof(id)); }
    public void Edit(Action action)
    {
        var before=(Xml.ToString(),(bool[])Enabled.Clone());
        try { action(); } catch {Xml=XDocument.Parse(before.Item1);Enabled=before.Item2;throw;}
        if(before.Item1==Xml.ToString()&&before.Item2.SequenceEqual(Enabled))return;
        undo.Push(before);if(undo.Count>32){var keep=undo.Take(32).Reverse().ToArray();undo.Clear();foreach(var item in keep)undo.Push(item);}
        redo.Clear();Dirty=true;
    }
    public void SetEnabled(int id,bool enabled) {CheckArea(id);Edit(()=>Enabled[id]=enabled);}
    public void AddCountry(string id,string alliance,string flagName=null)
    {
        id=id.Trim();if(!Regex.IsMatch(id,"^[A-Za-z0-9_-]{1,20}$")||Country(id)!=null)throw new InvalidDataException("势力 ID 必须唯一，使用 1–20 个字母、数字、横线或下划线");
        if(!Regex.IsMatch(alliance,"^[a-z]$"))throw new InvalidDataException("派系使用 a–z；d 为中立");
        Edit(()=>List("country").Add(new XElement("country",new XAttribute("id",id),new XAttribute("name",string.IsNullOrWhiteSpace(flagName)?id:flagName),
            new XAttribute("alliance",alliance),new XAttribute("ai",1),new XAttribute("defeated","land"),new XAttribute("techlevel",1),
            new XAttribute("money",300),new XAttribute("industry",200),new XAttribute("taxfactor","1.0"),
            new XAttribute("r",100),new XAttribute("g",150),new XAttribute("b",200),new XAttribute("a",100))));
    }
    public void SetCountryData(string id,int tech,int money,int industry,float tax,byte r,byte g,byte b,byte a,bool ai)
    {
        if(Country(id)==null||tech<0||money<0||industry<0||!float.IsFinite(tax)||tax<0)throw new InvalidDataException("势力初始数据无效");
        Edit(()=>{var c=Country(id);c.SetAttributeValue("techlevel",tech);c.SetAttributeValue("money",money);c.SetAttributeValue("industry",industry);
            c.SetAttributeValue("taxfactor",tax.ToString(CultureInfo.InvariantCulture));c.SetAttributeValue("r",r);c.SetAttributeValue("g",g);c.SetAttributeValue("b",b);c.SetAttributeValue("a",a);c.SetAttributeValue("ai",ai?1:0);});
    }
    public void SetOwner(int id,string owner)
    {
        CheckArea(id);if(Country(owner)==null)throw new InvalidDataException("请先选择势力");
        Edit(()=>EnsureArea(id).SetAttributeValue("country",owner));
    }
    public void AddArmy(int id,string owner,string type)
    {
        CheckArea(id);if(!Enabled[id])throw new InvalidDataException("请先启用这个地块");
        if(Country(owner)==null)throw new InvalidDataException("请先选择势力");
        var definition=CObjectDef.Instance().armyDefsById.Values.FirstOrDefault(a=>a.name==type);
        if(definition==null)throw new InvalidDataException("兵种不存在");
        var area=Area(id);string oldOwner=(string)area?.Attribute("country");
        if(!string.IsNullOrEmpty(oldOwner)&&oldOwner!=owner)throw new InvalidDataException("该地块属于其他势力；请先点击设为所选势力");
        if((area?.Elements("army").Count()??0)>=AREA_RENDER_ARMY_LIMIT)throw new InvalidDataException($"每地块最多 {AREA_RENDER_ARMY_LIMIT} 个单位");
        Edit(()=>{var e=EnsureArea(id);e.SetAttributeValue("country",owner);e.Add(new XElement("army",new XAttribute("type",type),new XAttribute("level",0),new XAttribute("cards",0)));});
    }
    public void RemoveArmy(int id,int index) => Edit(()=>GetArmy(id,index).Remove());
    private XElement GetArmy(int id,int index) => Area(id)?.Elements("army").ElementAtOrDefault(index) ?? throw new InvalidDataException("请选择驻军");
    public void MoveArmy(int id,int index,int delta)
    {
        var army=GetArmy(id,index);var siblings=Area(id).Elements("army").ToArray();int target=index+delta;if(target<0||target>=siblings.Length)return;
        Edit(()=>{army.Remove();if(delta<0)siblings[target].AddBeforeSelf(army);else siblings[target].AddAfterSelf(army);});
    }
    public bool Undo()=>Restore(undo,redo);
    public bool Redo()=>Restore(redo,undo);
    private bool Restore(Stack<(string Xml,bool[] Enabled)> source,Stack<(string Xml,bool[] Enabled)> target)
    {
        if(source.Count==0)return false;target.Push((Xml.ToString(),(bool[])Enabled.Clone()));var item=source.Pop();Xml=XDocument.Parse(item.Xml);Enabled=item.Enabled;Dirty=true;return true;
    }
    public string Save(string name)
    {
        if(!Regex.IsMatch(name,"^[A-Za-z0-9_-]{1,20}$"))throw new InvalidDataException("文件名使用 1–20 个字母、数字、横线或下划线");
        string xmlPath=GetDocumentPath(name+".xml"),maskPath=GetDocumentPath(name+".bin");
        var output=new XDocument(Xml);output.Root.SetAttributeValue("areasenable","user://"+name+".bin");
        // Keep packaged references portable. Rebase scenario-local definitions to
        // an explicit path rather than accidentally binding another asset basename.
        if(!string.IsNullOrWhiteSpace(MapDefinition)) {
            string resolved=Resolve(MapDefinition),assets=Path.GetFullPath(AssetsRoot)+Path.DirectorySeparatorChar,docs=Path.GetFullPath(DocumentFilePath)+Path.DirectorySeparatorChar;
            output.Root.SetAttributeValue("map-definition",resolved.StartsWith(assets,StringComparison.OrdinalIgnoreCase)?Path.GetRelativePath(AssetsRoot,resolved).Replace('\\','/'):
                resolved.StartsWith(docs,StringComparison.OrdinalIgnoreCase)?"user://"+Path.GetRelativePath(DocumentFilePath,resolved).Replace('\\','/'):resolved);
        }
        using(var w=new BinaryWriter(File.Create(maskPath+".tmp"))){w.Write(Enabled.Length);foreach(bool on in Enabled)w.Write((byte)(on?1:0));}
        output.Save(xmlPath+".tmp");File.Move(maskPath+".tmp",maskPath,true);File.Move(xmlPath+".tmp",xmlPath,true);Dirty=false;return xmlPath;
    }
    public static IEnumerable<ArmyDef> SearchUnits(string unitType,string armyType,string prefix) => CObjectDef.Instance().armyDefsById.Values
        .Where(a=>(string.IsNullOrEmpty(unitType)||a.unitType==unitType)&&(string.IsNullOrEmpty(armyType)||a.armyType==armyType)&&
            (string.IsNullOrWhiteSpace(prefix)||a.name.StartsWith(prefix.Trim(),StringComparison.OrdinalIgnoreCase)))
        .OrderBy(a=>a.name,StringComparer.OrdinalIgnoreCase);
}
