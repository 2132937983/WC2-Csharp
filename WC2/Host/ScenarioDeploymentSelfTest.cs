using Microsoft.Xna.Framework;
using WC2.MapRuntime;
using WC2.ScenarioEditor;

namespace WC2;

internal static class ScenarioDeploymentSelfTest
{
    internal static void Run(Action<bool,string> check)
    {
        check(!ScenarioDeployment.IsPlaceableUnitType("air")&&!ScenarioDeployment.IsPlaceableUnitType("transport")&&
            ScenarioDeployment.IsPlaceableUnitType("navy")&&ScenarioDeployment.IsPlaceableUnitType("infantry"),
            "editor deployment hides air and transport categories while keeping navy and land units");
        var doc=ScenarioDocument.New("maps/d-day-detailed.xml",6);doc.AddCountry("a1","a","de");doc.AddCountry("b1","b","am");
        string unit=CObjectDef.Instance().armyDefsById.Values.OrderBy(a=>a.id).First().name;
        void Apply(int id,EditorTool tool,int slot=0,ARMY_CARD buff=ARMY_CARD.ASSAULT,int level=0,bool sea=false)=>
            ScenarioDeployment.Apply(doc,id,tool,"a1",unit,slot,buff,level,sea);
        Apply(0,EditorTool.Owner);Apply(0,EditorTool.Unit,level:2);Apply(0,EditorTool.Unit);
        check((int)doc.Area(0).Elements("army").First().Attribute("level")==2,"placement level is serialized with its unit in one editor command");
        doc.Undo();check(doc.Area(0).Elements("army").Count()==1,"undo placement removes exactly one unit");doc.Redo();
        Apply(0,EditorTool.LevelUp,slot:1);Apply(0,EditorTool.BuffAdd,slot:1,buff:ARMY_CARD.COMMANDER);
        Apply(0,EditorTool.BuffAdd,slot:1,buff:ARMY_CARD.CARRIER);
        check((int)doc.Area(0).Elements("army").First().Attribute("level")==2&&
            (int)doc.Area(0).Elements("army").Last().Attribute("level")==1&&
            (int)doc.Area(0).Elements("army").Last().Attribute("cards")==12,"level and buff tools target only the explicitly chosen stack slot");
        doc.EditRuntime(()=>doc.Runtime.Areas[0].Armies.Last().cards=12|256);
        Apply(0,EditorTool.BuffRemove,slot:1,buff:ARMY_CARD.CARRIER);
        check((int)doc.Area(0).Elements("army").Last().Attribute("cards")==264,"removing one buff preserves commander and unknown extension bits");
        for(int i=0;i<8;i++)Apply(0,EditorTool.LevelUp,slot:1);
        check((int)doc.Area(0).Elements("army").Last().Attribute("level")==MAX_ARMY_LEVEL,"unit upgrade cannot exceed maximum level");
        for(int i=0;i<8;i++)Apply(0,EditorTool.LevelDown,slot:1);
        check((int)doc.Area(0).Elements("army").Last().Attribute("level")==0,"unit downgrade cannot go below zero");
        foreach(var (tool,cap,type) in new[]{(EditorTool.City,MAX_CITY_LEVEL,"city"),(EditorTool.Industry,MAX_INDUSTRY_LEVEL,"industry"),(EditorTool.Airport,MAX_AIRPORT_LEVEL,"airport")}){
            for(int i=0;i<8;i++)Apply(0,tool);
            check((string)doc.Area(0).Attribute("construction")==type&&(int)doc.Area(0).Attribute("level")==cap,"repeated structure placement caps independently: "+type);
        }
        Apply(0,EditorTool.Fort);Apply(0,EditorTool.Radar);Apply(0,EditorTool.Abandon);
        check((string)doc.Area(0).Attribute("country")==""&&!doc.Area(0).Elements("army").Any()&&
            (string)doc.Area(0).Attribute("installation")=="radar"&&(string)doc.Area(0).Attribute("construction")=="airport","abandon removes owner and troops while retaining structures and installations");
        Apply(0,EditorTool.ClearConstruction);Apply(0,EditorTool.ClearInstallation);
        check((int)doc.Area(0).Attribute("level")==0&&(string)doc.Area(0).Attribute("installation")=="none","construction and installation removal are independent editor tools");
        Apply(0,EditorTool.City);Apply(0,EditorTool.Disable);
        string snapshot=doc.Xml.ToString();bool rejected=false;try{Apply(0,EditorTool.Unit);}catch(InvalidDataException){rejected=true;}
        check(rejected&&snapshot==doc.Xml.ToString()&&!doc.Enabled[0],"disabled cells reject deployment without losing authored data");
        Apply(0,EditorTool.Enable);check((string)doc.Area(0).Attribute("construction")=="city","reenabling restores existing building data");
        snapshot=doc.Xml.ToString();rejected=false;try{Apply(1,EditorTool.City,sea:true);}catch(InvalidDataException){rejected=true;}
        check(rejected&&snapshot==doc.Xml.ToString(),"land structures are rejected on water before any mutation");
        doc.SetOwner(1,"b1");snapshot=doc.Xml.ToString();rejected=false;try{Apply(1,EditorTool.Unit);}catch(InvalidDataException){rejected=true;}
        check(rejected&&snapshot==doc.Xml.ToString(),"placing a unit never silently captures another faction's cell");
        doc.BeginEditGroup();Apply(2,EditorTool.City);Apply(3,EditorTool.City);Apply(4,EditorTool.City);doc.EndEditGroup();
        check(doc.Undo()&&doc.Area(2)==null&&doc.Area(3)==null&&doc.Area(4)==null&&doc.Redo()&&doc.Area(4)!=null,"a complete multi-cell brush stroke undoes and redoes as one transaction");
        snapshot=doc.Xml.ToString();doc.BeginEditGroup();Apply(2,EditorTool.Disable);Apply(3,EditorTool.Abandon);doc.EndEditGroup(true);
        check(snapshot==doc.Xml.ToString()&&doc.Enabled[2],"cancelling a brush gesture restores the entire in-memory stroke");
        var map=MapDocument.Load(GetPath("maps/d-day-detailed.xml"));var geometry=new MapGeometry(map);
        var first=geometry.Regions[0];var point=first.Polygons[0][0][0];
        check(ScenarioBrush.HitRegions(geometry,point,.01f).Contains(0),"brush includes polygon edges rather than testing centers only");
        check(!ScenarioBrush.HitRegions(geometry,new(-10000,-10000),2).Any(),"brush outside the map cannot affect an unrelated cell");
        var authored=ScenarioDocument.Load("conquest_11.xml",geometry.Regions.Length);string authoredBefore=authored.Xml.ToString();
        authored.BeginEditGroup();authored.SetEnabled(0,false);authored.EndEditGroup(true);
        check(authoredBefore==authored.Xml.ToString()&&authored.Enabled[0],"cancelling a stroke preserves the source document's authored whitespace as well as its values");
    }
}
