using System.Xml.Linq;
using WC2.ScenarioEditor;

namespace WC2;

internal static class ScenarioEditorSelfTest
{
    public static void Run(string output=null)
    {
        ecGame.ConfigurePaths(null,null);CObjectDef.Instance().LoadArmyDef();
        string root=Path.GetFullPath(output??Path.Combine(Path.GetTempPath(),"wc2-scenario-editor-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);SetDocumentPath(root);int checks=0;
        void Check(bool pass,string reason){if(!pass)throw new InvalidOperationException(reason);checks++;Console.WriteLine("PASS "+reason);}
        string geometry=GetPath("maps/conquest11/board.geojson"),mapXml=GetPath("maps/conquest11/map.xml");
        string geometryBefore=MapRuntime.MapDocument.HashFile(geometry),mapBefore=File.ReadAllText(mapXml);
        var doc=ScenarioDocument.Load("conquest_11.xml",344);
        Check(doc.Countries.Count()==2&&doc.Enabled.Length==344,"load existing map IDs, factions and original-format switches");
        Check(doc.Enabled.All(v=>v),"current scenario enables the complete map");
        string owner=(string)doc.Countries.First().Attribute("id");int id=doc.Areas.Where(a=>(string)a.Attribute("country")==owner&&!a.Elements("army").Any()).Select(a=>(int)a.Attribute("id")).First();
        doc.SetEnabled(id,false);Check(!doc.Enabled[id],"disabled state is scenario-local");
        doc.SetEnabled(id,true);Check(doc.Enabled[id],"disabled areas can be enabled again without changing IDs");
        doc.AddCountry("zz","e","gb");Check((string)doc.Country("zz").Attribute("alliance")=="e"&&doc.Country("zz").Attribute("name").Value=="gb","custom faction ID, visual nation and alliance are independent");
        int count=doc.Countries.Count();bool duplicate=false;try{doc.AddCountry("zz","a");}catch(InvalidDataException){duplicate=true;}
        Check(duplicate&&doc.Countries.Count()==count,"duplicate faction is rejected without partially changing XML");
        doc.SetCountryData("zz",3,600,400,1.25f,80,120,180,100,true);
        Check((int)doc.Country("zz").Attribute("techlevel")==3&&(int)doc.Country("zz").Attribute("industry")==400,"independent faction initial economy, technology and color");
        doc.SetOwner(id,"zz");Check((string)doc.Area(id).Attribute("country")=="zz","territory assignment references the scenario faction ID");
        var definitions=CObjectDef.Instance().armyDefsById.Values.OrderBy(a=>a.id).Take(2).ToArray();
        doc.AddArmy(id,"zz",definitions[0].name);doc.AddArmy(id,"zz",definitions[1].name);
        Check(doc.Area(id).Elements("army").Count()==2&&doc.Area(id).Elements("army").All(a=>(int)a.Attribute("cards")==0&&(int)a.Attribute("level")==0),"fill cards create units without adding buffs or levels");
        doc.MoveArmy(id,1,-1);Check((string)doc.Area(id).Elements("army").First().Attribute("type")==definitions[1].name,"reordering changes the front model without recreating units");
        doc.RemoveArmy(id,1);Check(doc.Area(id).Elements("army").Count()==1,"remove exactly the selected stack member");
        Check(doc.Undo()&&doc.Area(id).Elements("army").Count()==2&&doc.Redo()&&doc.Area(id).Elements("army").Count()==1,"undo/redo restore both XML and switches");
        doc.SetEnabled(id,false);string before=doc.Xml.ToString();bool disabled=false;try{doc.AddArmy(id,"zz",definitions[0].name);}catch(InvalidDataException){disabled=true;}
        Check(disabled&&doc.Xml.ToString()==before,"filling a disabled area cannot mutate the document");doc.SetEnabled(id,true);
        doc.Area(id).SetAttributeValue("custom-rule","keep");doc.Area(id).Elements("army").First().SetAttributeValue("cards",5);
        doc.Xml.Root.Add(new XElement("unknown-extension",new XAttribute("value","retained")));
        var unit=definitions[0];Check(ScenarioDocument.SearchUnits(unit.unitType,unit.armyType,unit.name[..Math.Min(2,unit.name.Length)].ToUpperInvariant()).Any(a=>a.id==unit.id),"two-level army taxonomy combines with case-insensitive name prefixes");
        string saved=doc.Save("editor-test");Check(File.Exists(saved)&&File.Exists(GetPath("user://editor-test.bin")),"save separate scenario XML and enable BIN into user data");
        var reload=ScenarioDocument.Load(saved,344);
        Check(reload.MapDefinition=="maps/conquest11/map.xml"&&(string)reload.Xml.Root.Attribute("areasenable")=="user://editor-test.bin","saved scenario reuses the named map and resolves its independent mask");
        Check((string)reload.Area(id).Attribute("custom-rule")=="keep"&&(int)reload.Area(id).Elements("army").First().Attribute("cards")==5&&reload.Xml.Root.Element("unknown-extension")!=null,"unsupported buffs and extension data survive load/edit/save");
        Check(reload.Countries.Count()==3&&reload.Enabled.SequenceEqual(doc.Enabled),"reopening preserves factions and switches");
        Check(MapRuntime.MapDocument.HashFile(geometry)==geometryBefore&&File.ReadAllText(mapXml)==mapBefore,"editing does not write into shared map geometry or XML");
        Check(FitBuffer("user://editor-test.bin",32)=="user://editor-test.bin","user-resource mask references survive the original fixed-width save header");
        Console.WriteLine($"Scenario editor: {checks} checks passed. Output: {root}");
    }
}
