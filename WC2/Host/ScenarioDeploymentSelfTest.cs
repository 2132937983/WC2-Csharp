using Microsoft.Xna.Framework;
using WC2.MapRuntime;
using WC2.ScenarioEditor;

namespace WC2;

internal static class ScenarioDeploymentSelfTest
{
    internal static void Run(Action<bool,string> check)
    {
        var ship=new ecImage{textureRect=new ecTextureRect(0,0,196,60,95,54)};
        var badge=new ecImage{textureRect=new ecTextureRect(0,0,64,86,28,74)};
        foreach(float direction in new[]{-1f,1f})foreach(float scale in new[]{.1f,.735f,1f}){
            var anchor=TransportMarkLayout.Place(ship,badge,100,180,direction,scale);
            var tip=anchor+(TransportMarkLayout.Tip(badge)-new Vector2(28,74))*scale;
            check(Vector2.Distance(tip,new Vector2(100+3*direction,156))<.0001f,"transport badge tip meets the mirrored ship center without a minimum gap: "+direction+" / "+scale);
        }
        var draft=new OrderedRosterDraft(new[]{new OrderedRosterDraft.Entry("a","Alpha","1"),new OrderedRosterDraft.Entry("b","Beta","2"),new OrderedRosterDraft.Entry("c","Gamma","3")},Array.Empty<string>());
        draft.Toggle("c");draft.Toggle("a");
        check(draft.Search("beta",false).Single().Id=="b"&&draft.Selected.SequenceEqual(new[]{"c","a"}),"roster search preserves click-order selection across filters");
        check(draft.Complete().SequenceEqual(new[]{"c","a","b"})&&draft.Search("",true).Select(e=>e.Id).SequenceEqual(new[]{"c","a"}),"selected-only roster and completed list retain selection order with default tail");
        draft.Toggle("c");draft.Toggle("c");check(draft.Selected.SequenceEqual(new[]{"a","c"}),"deselecting then reselecting appends an entry without duplicates");
        var categories=new OrderedRosterDraft(new[]{new OrderedRosterDraft.Entry("inf","步兵","1","infantry","infantry"),new OrderedRosterDraft.Entry("tank","坦克","2","armor","tank"),new OrderedRosterDraft.Entry("ship","战列舰","3","navy","battleship")},new[]{"tank"});
        check(categories.Search("",false,"navy","battleship").Select(e=>e.Id).SequenceEqual(new[]{"ship"})&&categories.Selected.SequenceEqual(new[]{"tank"}),"roster category filters combine without changing ordered selection");
        check(categories.Search("",true,"navy","battleship").Single().Id=="tank","selected-only view includes selections outside the current category filters");
        var prefix=new DeploymentPreferences();prefix.SetPrefix(new[]{"battleship","de-tank","battleship","missing"},new[]{"battleship","de-tank","am-infantry","destroyer"});
        check(prefix.Sort(new[]{"battleship","de-tank","am-infantry","destroyer"}).SequenceEqual(new[]{"battleship","de-tank","am-infantry","destroyer"}),"custom prefix uses click order while unselected units keep the default land/type/name order");
        var strokeDocument=ScenarioDocument.New("maps/d-day-detailed.xml",3);
        var stroke=new ScenarioBrushStroke();var applied=new List<int>();var samples=new List<Vector2>();
        IEnumerable<int> Hit(Vector2 point,float radius){samples.Add(point);return point.X<10?new[]{0,0}:new[]{0,1};}
        void Paint(int[] ids){applied.AddRange(ids);foreach(int id in ids)strokeDocument.SetEnabled(id,false);}
        stroke.Begin(strokeDocument,Vector2.Zero);
        stroke.Move(new(20,0),6,_=>false,Hit,Paint);stroke.Move(Vector2.Zero,6,_=>false,Hit,Paint);stroke.End();
        check(applied.SequenceEqual(new[]{0,1})&&samples.Any(p=>p.X>0&&p.X<20),"brush interpolates sparse pointer events and applies each region once per stroke");
        check(strokeDocument.Undo()&&strokeDocument.Enabled.All(e=>e)&&!strokeDocument.CanUndo&&strokeDocument.Redo()&&!strokeDocument.Enabled[0]&&!strokeDocument.Enabled[1],
            "extracted brush commits the whole stroke as exactly one undo step");
        stroke.Begin(strokeDocument,Vector2.Zero);stroke.Move(new(20,0),6,_=>true,Hit,_=>throw new InvalidOperationException("blocked stroke applied"));stroke.End();
        check(stroke.Position==new Vector2(20,0),"UI-blocked brush segments update the cursor without executing commands");
        stroke.Begin(strokeDocument,Vector2.Zero);stroke.Move(Vector2.Zero,6,_=>false,(_,_)=>new[]{2},Paint);stroke.End(true);
        check(strokeDocument.Enabled[2]&&!stroke.Active,"cancelling an extracted brush stroke restores its document and ends the session");
        check(!ScenarioDeployment.IsPlaceableUnitType("air")&&!ScenarioDeployment.IsPlaceableUnitType("transport")&&
            ScenarioDeployment.IsPlaceableUnitType("navy")&&ScenarioDeployment.IsPlaceableUnitType("infantry"),
            "editor deployment hides air and transport categories while keeping navy and land units");
        var doc=ScenarioDocument.New("maps/d-day-detailed.xml",6);doc.AddCountry("a1","a","de");doc.AddCountry("b1","b","am");
        string unit=CObjectDef.Instance().armyDefsById.Values.OrderBy(a=>a.id).First().name;
        var defaultsDoc=ScenarioDocument.New("maps/d-day-detailed.xml",1);defaultsDoc.AddCountry("a1","a","de");
        defaultsDoc.SetOwner(0,"a1");
        int defaultBuffs=(1<<(int)ARMY_CARD.COMMANDER)|(1<<(int)ARMY_CARD.ASSAULT);
        ScenarioDeployment.Apply(defaultsDoc,0,EditorTool.Unit,"",unit,0,ARMY_CARD.ASSAULT,3,placementBuffs:defaultBuffs);
        check(defaultsDoc.Runtime.Areas[0].Armies.Single() is {level:3} placed&&placed.cards==defaultBuffs,
            "unit placement applies level and multiple default buffs together");
        defaultsDoc.Undo();check(defaultsDoc.Runtime.Areas[0].Armies.Count==0&&defaultsDoc.Redo()&&defaultsDoc.Runtime.Areas[0].Armies.Single().cards==defaultBuffs,
            "placement defaults belong to the same undo record as the new unit");
        var ordered=new DeploymentPreferences().Sort(new[]{"battleship","de-infantry","am-infantry","de-tank","de-panzer","destroyer"});
        check(ordered.SequenceEqual(new[]{"am-infantry","de-infantry","de-panzer","de-tank","destroyer","battleship"}),"default unit order groups land before navy, then secondary type IDs, then names");
        string prefsPath=GetDocumentPath("editor-deployment.json");
        File.WriteAllText(prefsPath,"{\"Order\":[\"aircraftcarrier\",\"am-infantry\"],\"Units\":{\"aircraftcarrier\":{\"Level\":3,\"Buffs\":8}}}");
        var migrated=DeploymentPreferences.Load();
        check(migrated.Sort(new[]{"aircraftcarrier","am-infantry"})[0]=="am-infantry"&&migrated.For("aircraftcarrier").Level==3&&migrated.For("aircraftcarrier").Buffs==8,"old carrier-first order migrates without losing unit defaults");
        migrated.Move("aircraftcarrier",-int.MaxValue,new[]{"aircraftcarrier","am-infantry"});migrated.Save();
        check(DeploymentPreferences.Load().Sort(new[]{"aircraftcarrier","am-infantry"})[0]=="aircraftcarrier","new manual ordering survives preference reload");
        migrated.ResetOrder();migrated.Save();
        check(DeploymentPreferences.Load().Sort(new[]{"aircraftcarrier","am-infantry"})[0]=="am-infantry"&&migrated.For("aircraftcarrier").Level==3,"restore default sorting applies the same comparator without resetting buffs or levels");
        var preferences=new DeploymentPreferences();preferences.Move("c",-int.MaxValue,new[]{"a","b","c"});
        check(preferences.Sort(new[]{"a","b","c","d"}).SequenceEqual(new[]{"c","a","b","d"}),
            "custom unit ordering keeps promoted units first and includes newly defined units");
        preferences.For("c").Level=3;preferences.For("c").Buffs=defaultBuffs;
        check(preferences.For("a").Level==0&&preferences.For("a").Buffs==0&&preferences.For("c").Buffs==defaultBuffs,
            "placement defaults are independent for each unit type");
        var packed=UnitPaletteLayout.Pack(new float[]{40,100,40,100},200);
        check(packed.Length==2&&packed[0].Widths.Length==3&&packed[1].Start==3&&packed.All(p=>Math.Abs(p.Widths.Sum()-200)<.01f),
            "variable-width unit pages fill all available space without dropping entries");
        check(Math.Abs(packed[0].Widths[1]/packed[0].Widths[0]-2.5f)<.01f,
            "wide models receive proportionally wider cells than narrow models");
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
        doc.SetOwner(1,"b1");Apply(1,EditorTool.Unit);
        check(doc.Runtime.Areas[1].Country.id=="b1"&&doc.Runtime.Areas[1].Armies.Single().country.id=="b1",
            "placing units follows the target owner instead of the selected faction");
        ScenarioDeployment.Apply(doc,1,EditorTool.BuffAdd,"","",0,ARMY_CARD.COMMANDER);
        check(doc.Runtime.Areas[1].Armies.Single().HasCard(ARMY_CARD.COMMANDER),"buff edits require no selected faction");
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
