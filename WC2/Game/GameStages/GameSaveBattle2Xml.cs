using System.Xml.Linq;

namespace WC2;

public sealed partial class CGameManager
{
    /// <summary>Build a layout without writing it; also usable by preview/export callers.</summary>
    public XDocument BuildBattleXml(bool includeInactive=false)
    {
        var battle=new XElement("battle",new XAttribute("map",mapId));
        if(mapRenderMode!=MAP_RENDER_MODE.LEGACY)battle.SetAttributeValue("map-render-mode","layered");
        if(!string.IsNullOrWhiteSpace(mapDefinition))battle.SetAttributeValue("map-definition",mapDefinition);
        if(mapWrapX)battle.SetAttributeValue("map-wrap-x","true");
        if(!string.IsNullOrEmpty(areasEnable))battle.SetAttributeValue("areasenable",areasEnable);
        var countries=new XElement("list",new XAttribute("name","country"));
        for(int i=0;i<GetNumCountries();i++)countries.Add(BattleXmlWriter.Country(GetCountryByIndex(i)));
        battle.Add(countries);
        var areas=new XElement("list",new XAttribute("name","area"));
        for(int i=0;i<g_Scene.GetNumAreas();i++){
            var area=g_Scene.GetArea(i);
            if(!includeInactive&&(!area.info.enable||area.country==null))continue;
            if(includeInactive&&area.country==null&&area.armyCount==0&&area.info.constructionType==NO_CONSTRUCTION&&area.installationType==NO_INSTALLATION)continue;
            areas.Add(BattleXmlWriter.Area(area.id,area.country,area.info.constructionType,area.info.constructionLevel,area.installationType,
                Enumerable.Range(0,area.armyCount).Select(area.GetArmy)));
        }
        battle.Add(areas);
        var dialogues=new XElement("list",new XAttribute("name","dialogue"));
        for(int i=0;i<GetNumDialogues();i++){
            var item=GetDialogueByIndex(i);
            dialogues.Add(new XElement("dialogue",new XAttribute("commander",item.commander),new XAttribute("index",item.index),
                new XAttribute("atround",item.atRound),new XAttribute("left",item.left?1:0)));
        }
        battle.Add(dialogues);return new XDocument(battle);
    }
    /// <summary>Original public entry point, now sharing serializers with the editor.</summary>
    public void SaveBattle(string fileName)=>BuildBattleXml().Save(GetPath(fileName));
}
