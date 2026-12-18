using System.Xml.Linq;
using System.IO.Compression;
using WC2.ScenarioEditor;

namespace WC2;

internal static class ScenarioRuntimeSelfTest
{
    public static void Run(string root,Action<bool,string> check)
    {
        var doc=ScenarioDocument.New("maps/d-day-detailed.xml",5);doc.AddCountry("blue","z","de");doc.AddCountry("red","a","am");
        var rosterDoc=ScenarioDocument.New("maps/d-day-detailed.xml",0);rosterDoc.AddCountry("blue","z","de");rosterDoc.AddCountry("red","a","am");
        rosterDoc.AddCountry("green","b","gb");
        var originalBlue=rosterDoc.Runtime.Country("blue");
        rosterDoc.ReorderFactions(new[]{"green","red"});
        check(rosterDoc.Runtime.Countries.Select(c=>c.id).SequenceEqual(new[]{"green","red","blue"})&&ReferenceEquals(originalBlue,rosterDoc.Runtime.Country("blue")),"faction multi-selection moves the ordered prefix without replacing runtime factions");
        check(rosterDoc.Undo()&&rosterDoc.Runtime.Countries.Select(c=>c.id).SequenceEqual(new[]{"blue","red","green"})&&rosterDoc.Redo()&&rosterDoc.Runtime.Countries[0].id=="green","faction roster application is one reversible editor command");
        var units=CObjectDef.Instance().armyDefsById.Values.OrderBy(a=>a.id).Take(2).ToArray();
        var deletion = ScenarioDocument.New("maps/d-day-detailed.xml", 3);
        deletion.AddCountry("blue", "a", "de"); deletion.AddCountry("red", "b", "am");
        deletion.AddArmy(0, "red", units[0].name); deletion.AddArmy(1, "blue", units[1].name);
        deletion.EditRuntime(() => { deletion.Runtime.Areas[0].Construction = INDUSTRY; deletion.Runtime.Areas[0].ConstructionLevel = 2; });
        deletion.SetEnabled(0, false);
        string deletionBefore = deletion.ExportXml().ToString();
        deletion.DeleteFaction("red");
        check(deletion.Runtime.Country("red") == null && deletion.Runtime.Areas[0].Country == null
            && deletion.Runtime.Areas[0].Armies.Count == 0 && deletion.Runtime.Areas[1].Armies.Count == 1
            && deletion.Runtime.Areas[0].Construction == INDUSTRY && deletion.Runtime.Areas[0].ConstructionLevel == 2 && !deletion.Enabled[0],
            "deleting a faction removes only its ownership and garrisons, preserving buildings, switches and other factions");
        string deletionAfter = deletion.ExportXml().ToString();
        check(deletion.Undo() && deletion.ExportXml().ToString() == deletionBefore && deletion.Redo()
            && deletion.ExportXml().ToString() == deletionAfter, "faction deletion, all its garrisons and ownership form one undo/redo command");
        string deletionPath = deletion.Save("faction-deleted");
        check(ScenarioDocument.Load(deletionPath, 3).Runtime.Country("red") == null,
            "a deleted faction exports and reloads without dangling owned armies");
        deletion.DeleteFaction("blue");
        check(deletion.Runtime.Countries.Count == 0 && deletion.Runtime.Areas.All(a => a.Country == null && a.Armies.Count == 0),
            "deleting the last faction leaves an editable empty roster");
        doc.AddArmy(0,"blue",units[0].name);doc.AddArmy(0,"blue",units[1].name);
        var army=doc.Runtime.Areas[0].Armies[0];var country=doc.Runtime.Country("blue");
        ScenarioDeployment.Apply(doc,0,EditorTool.LevelUp,"blue","",0,ARMY_CARD.ASSAULT);
        ScenarioDeployment.Apply(doc,0,EditorTool.BuffAdd,"blue","",0,ARMY_CARD.DEFENCE);
        check(ReferenceEquals(army,doc.Runtime.Areas[0].Armies[0])&&army.level==1&&army.HasCard(ARMY_CARD.DEFENCE)&&ReferenceEquals(country,army.country),
            "runtime CArmy and CCountry identities survive upgrade and buff edits");
        doc.MoveArmy(0,0,1);check(ReferenceEquals(army,doc.Runtime.Areas[0].Armies[1]),"reordering moves the same runtime army object");
        doc.TransferArmy(0,1,4);check(ReferenceEquals(army,doc.Runtime.Areas[4].Armies[0])&&doc.Runtime.Areas[4].Country==country&&army.level==1&&army.cards==2,
            "free transfer ignores distance and keeps the actual army, level and buffs");
        check(doc.Undo()&&doc.Runtime.Areas[4].Armies.Count==0&&doc.Runtime.Areas[0].Armies.Count==2&&doc.Redo()&&doc.Runtime.Areas[4].Armies.Count==1,
            "runtime transfer undo and redo restore both endpoints atomically");
        doc.Edit(()=>doc.Area(4).Element("army").SetAttributeValue("unit-extension","retained"));
        doc.TransferArmy(4,0,3);check((string)doc.Area(3).Element("army").Attribute("unit-extension")=="retained","unknown per-army XML metadata follows the unit across cells");
        doc.AddArmy(2,"red",units[0].name);string before=doc.Xml.ToString();bool rejected=false;
        try{doc.TransferArmy(3,0,2);}catch(InvalidDataException){rejected=true;}
        check(rejected&&before==doc.Xml.ToString(),"free movement cannot silently overwrite another faction's stationed units");
        doc.EditRuntime(()=>doc.Runtime.Country("blue").defeatType=DEFEAT_TYPE.CORE);
        var manager=new CGameManager();manager.allCountry.Add(doc.Runtime.Country("blue"));
        var exported=manager.BuildBattleXml().Root.Elements("list").First(e=>(string)e.Attribute("name")=="country").Element("country");
        check((string)exported.Attribute("alliance")=="z"&&(string)exported.Attribute("defeated")=="core", "original SaveBattle serializer now preserves core and all a-z alliances");
        doc.SetEnabled(3,false);string saved=doc.Save("runtime-new");var reopened=ScenarioDocument.Load(saved,5);
        check(!reopened.Enabled[3]&&reopened.Runtime.Areas[3].Armies.Count==1&&reopened.Runtime.Areas[3].Armies[0].level==1&&
            (string)reopened.Area(3).Element("army").Attribute("unit-extension")=="retained", "new runtime scenario XML and independent BIN round-trip disabled garrisons and metadata");
        _=doc.Xml;doc.Runtime.Areas[3].Armies[0].level=3;
        check((int)doc.ExportXml().Root.Elements("list").First(e=>(string)e.Attribute("name")=="area").Elements("area").First(e=>(int)e.Attribute("id")==3).Element("army").Attribute("level")==3,
            "export always serializes current CArmy objects rather than a cached XML projection");
        var scene=new CScene{areaCount=3};
        for(int i=0;i<3;i++)scene.areaList.Add(new CArea{id=i,info=new AreaInfo{enable=i!=1}});
        string mask=Path.Combine(root,"scene-enable.bin");scene.SaveAreaEnable(mask);
        using var reader=new BinaryReader(File.OpenRead(mask));
        check(reader.BaseStream.Length==7&&reader.ReadInt32()==3&&reader.ReadBytes(3).SequenceEqual(new byte[]{1,0,1}),
            "existing CScene.SaveAreaEnable hook writes the original count-plus-bytes BIN format");
        var order=ScenarioDocument.New("maps/d-day-detailed.xml",1);order.AddCountry("x","a","de");
        order.AddArmy(0,"x",units[0].name);order.AddArmy(0,"x",units[1].name);var rear=order.Runtime.Areas[0].Armies[1];
        order.MoveArmyToFront(0,1);
        check(ReferenceEquals(order.Runtime.Areas[0].Armies[0],rear)&&order.Undo()&&ReferenceEquals(order.Runtime.Areas[0].Armies[0].basicAbilities,units[0]),
            "click-style move-to-front is a single undoable operation");
        check(EditorBuffCatalog.Search("transport").Single().Kind==ARMY_CARD.CARRIER&&
            EditorBuffCatalog.Search("进攻").Single().Kind==ARMY_CARD.ASSAULT&&EditorBuffCatalog.Search("COMMANDER").Single().Kind==ARMY_CARD.COMMANDER,
            "shared buff catalog searches localized names, ids and aliases");
        var forks=ScenarioDocument.New("maps/d-day-detailed.xml",5);forks.AddCountry("blue","a","de");forks.AddCountry("red","b","am");
        forks.Edit(()=>forks.Country("blue").SetAttributeValue("extension","keep"));
        string forkId=forks.ForkFaction("blue");
        check(forks.Runtime.Countries.Select(c=>c.id).SequenceEqual(new[]{"blue",forkId,"red"})&&forks.Runtime.Country(forkId)!=forks.Runtime.Country("blue")&&
            (string)forks.Country(forkId).Attribute("extension")=="keep"&&forks.Runtime.Areas.All(a=>a.Country==null),
            "faction fork inserts an independent copy after its source, preserving extensions without annexing territory");
        check(forks.Undo()&&forks.Runtime.Country(forkId)==null&&forks.Redo()&&forks.Runtime.Country(forkId)!=null,"faction fork is one undoable command");
        var sourceCountry=forks.Runtime.Country("blue");
        forks.AddArmy(0,"blue",units[0].name,3);forks.AddArmy(0,"blue",units[1].name,1);
        forks.EditRuntime(()=>forks.Runtime.Areas[0].Armies[0].cards=261);
        forks.Edit(()=>forks.Area(0).Elements("army").First().SetAttributeValue("extension","unit-copy"));
        var clipboard=forks.CopyGarrison(0);forks.SetOwner(1,"red");forks.PasteGarrison(1,clipboard);
        check(forks.Runtime.Areas[1].Armies.Count==2&&forks.Runtime.Areas[1].Armies[0].level==3&&forks.Runtime.Areas[1].Armies[0].cards==261&&
            forks.Runtime.Areas[1].Armies[0]!=forks.Runtime.Areas[0].Armies[0]&&forks.Runtime.Areas[1].Armies.All(a=>a.country.id=="red")&&
            (string)forks.Area(1).Elements("army").First().Attribute("extension")=="unit-copy",
            "garrison fork creates independent units with levels, known and extension buffs and metadata, using target ownership");
        check(forks.Undo()&&forks.Runtime.Areas[1].Armies.Count==0&&forks.Redo()&&forks.Runtime.Areas[1].Armies.Count==2,"entire garrison paste undoes and redoes atomically");
        forks.PasteGarrison(2,clipboard);check(forks.Runtime.Areas[2].Country.id=="blue","pasting to an unowned cell adopts the source faction");
        forks.PasteGarrison(1,clipboard);before=forks.ExportXml().ToString();rejected=false;
        try{forks.PasteGarrison(1,clipboard);}catch(InvalidDataException){rejected=true;}
        check(rejected&&before==forks.ExportXml().ToString(),"full target rejects an entire garrison paste without overwriting units");
        forks.SetEnabled(3,false);rejected=false;try{forks.PasteGarrison(3,clipboard);}catch(InvalidDataException){rejected=true;}
        check(rejected&&forks.Runtime.Areas[3].Armies.Count==0,"disabled cells reject garrison copies");
        using var archive=new System.IO.Compression.ZipArchive(new MemoryStream(ScenarioExport.Build(forks,"fork-test")));
        using var xmlStream=archive.GetEntry("fork-test.xml").Open();var exportedScenario=XDocument.Load(xmlStream);
        using var maskReader=new BinaryReader(archive.GetEntry("fork-test.bin").Open());
        check((string)exportedScenario.Root.Attribute("areasenable")=="fork-test.bin"&&(string)exportedScenario.Root.Attribute("map-definition")=="asset://maps/d-day-detailed.xml"&&
            maskReader.ReadInt32()==5&&maskReader.ReadBytes(5).SequenceEqual(new byte[]{1,1,1,0,1}),
            "external ZIP pairs relative XML/BIN with shared map references and exact enable bits");
        check(forks.Dirty,"exporting a snapshot does not falsely mark the local working copy saved");
        var combination=ScenarioDocument.New("user://maps/editor-map-1.xml",5);
        using(var combinedZip=new System.IO.Compression.ZipArchive(new MemoryStream(ScenarioExport.Build(combination,"combo")))){
            string extract=Path.Combine(root,"relocated");Directory.CreateDirectory(extract);combinedZip.ExtractToDirectory(extract,true);
            var relocated=ScenarioDocument.Load(Path.Combine(extract,"combo.xml"),5);
            string wrapper=relocated.Resolve(relocated.MapDefinition);
            var combinedMap=WC2.MapRuntime.MapDocument.Load(Path.Combine(Path.GetDirectoryName(wrapper),(string)XDocument.Load(wrapper).Root.Attribute("document")));
            check(File.Exists(combinedMap.Resolve(combinedMap.Geometry.Uri))&&combinedMap.Geometry.Uri.StartsWith("asset://"),
                "export relocates custom map descriptors while rebasing shared resources to asset references");
        }
        var insertSettings=new FactionSettings("middle","de","",true,"land",1,300,100,3,'a',Microsoft.Xna.Framework.Color.White);
        forks.PutFaction(null,insertSettings,new FactionCatalog(),"blue");
        check(forks.Runtime.Countries.Select(c=>c.id).Take(3).SequenceEqual(new[]{"blue","middle",forkId}),"new factions insert immediately after the selected faction");
        var friendly=new CCountry{alliance=1};var hostile=new CCountry{alliance=2};var neutral=new CCountry{alliance=(int)NEUTRAL};
        var neighbours=new[]{new CArea{country=hostile,armyCount=1,info=new AreaInfo{areaType=NORMAL}},new CArea{country=hostile,armyCount=1,info=new AreaInfo{areaType=CAPITAL}}};
        check(CArea.IsEncircled(friendly,neighbours),"enemy garrisons in every linked neighbour encircle an area");
        neighbours[0].armyCount=0;check(!CArea.IsEncircled(friendly,neighbours),"empty enemy-owned ordinary land breaks encirclement");
        neighbours[0].armyCount=1;neighbours[0].country=friendly;check(!CArea.IsEncircled(friendly,neighbours),"allied garrisons break encirclement");
        neighbours[0].country=neutral;check(!CArea.IsEncircled(friendly,neighbours),"neutral garrisons break encirclement");
        neighbours[0].country=null;check(!CArea.IsEncircled(friendly,neighbours)&&!CArea.IsEncircled(friendly,Array.Empty<CArea>()),"unowned neighbours and an area with no links never count as encircled");
        string imported=ScenarioStorage.Import([new("import.zip",ScenarioExport.Build(forks,"copied"))]);var importedDocument=ScenarioDocument.Load(imported,5);
        check(importedDocument.Enabled.SequenceEqual(forks.Enabled)&&importedDocument.Runtime.Areas[1].Armies[0].cards==261,
            "external ZIP import restores the paired enable mask and garrison buffs");
        check(ScenarioStorage.List(false,"copied.xml").Any(e=>e.Path==imported)&&ScenarioStorage.List(true,"conquest_11.xml").Length==1,
            "editor library discovers both private saved scenarios and built-in asset battle XML");
        using(var traversal=new MemoryStream()){
            using(var zip=new ZipArchive(traversal,ZipArchiveMode.Create,true)){using var writer=new StreamWriter(zip.CreateEntry("../escaped.xml").Open());writer.Write("<battle />");}
            rejected=false;try{ScenarioStorage.Import([new("bad.zip",traversal.ToArray())]);}catch(InvalidDataException){rejected=true;}
            check(rejected&&!File.Exists(Path.Combine(root,"imported","escaped.xml")),"external ZIP import rejects paths outside its staging directory");
        }
        var loose=forks.ExportXml();loose.Root.SetAttributeValue("areasenable","user://absent.bin");rejected=false;
        try{ScenarioStorage.Import([new("loose.xml",System.Text.Encoding.UTF8.GetBytes(loose.ToString()))]);}catch(InvalidDataException){rejected=true;}
        check(rejected,"loose external XML reports a missing enable BIN instead of silently losing switches");
        var defaults=ScenarioDocument.New("maps/d-day-detailed.xml",3);defaults.InheritSwitches(new[]{false,true,false});
        check(defaults.Enabled.SequenceEqual(new[]{false,true,false})&&!defaults.Dirty,"new scenarios inherit map default switches without marking an edit");
        defaults.SetEnabled(0,true);check(defaults.Undo()&&defaults.Enabled.SequenceEqual(new[]{false,true,false}),"undo restores inherited map switches rather than an all-enabled baseline");
    }
}
