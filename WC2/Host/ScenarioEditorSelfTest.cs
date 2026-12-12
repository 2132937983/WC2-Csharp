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
        string geometry=GetPath("maps/d-day-detailed.board.geojson"),mapXml=GetPath("maps/d-day-detailed.xml");
        string geometryBefore=MapRuntime.MapDocument.HashFile(geometry),mapBefore=File.ReadAllText(mapXml);
        int areaCount = new MapRuntime.MapGeometry(MapRuntime.MapDocument.Load(mapXml)).Regions.Length;
        var doc=ScenarioDocument.Load("conquest_11.xml",areaCount);
        Check(doc.Countries.Count()==2&&doc.Enabled.Length==areaCount,"load existing map IDs, factions and original-format switches");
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
        doc.Edit(()=>{doc.Area(id).SetAttributeValue("custom-rule","keep");doc.Area(id).Elements("army").First().SetAttributeValue("cards",5);
            doc.Xml.Root.Add(new XElement("unknown-extension",new XAttribute("value","retained")));});
        var unit=definitions[0];Check(ScenarioDocument.SearchUnits(unit.unitType,unit.armyType,unit.name[..Math.Min(2,unit.name.Length)].ToUpperInvariant()).Any(a=>a.id==unit.id),"two-level army taxonomy combines with case-insensitive name prefixes");
        string saved=doc.Save("editor-test");Check(File.Exists(saved)&&File.Exists(GetPath("user://editor-test.bin")),"save separate scenario XML and enable BIN into user data");
        Check(ScenarioStorage.ResolveExternalScenario(GetPath("user://editor-test.bin")) == saved,
            "external BIN selection locates its corresponding battle XML without modifying the source");
        var reload=ScenarioDocument.Load(saved,areaCount);
        var currentMap = ScenarioDocument.New(mapXml, areaCount);
        currentMap.SetEnabled(1, false);
        string externalPath = Path.Combine(root, "external-current-map.xml");
        var externalXml = reload.ExportXml();
        externalXml.Root.SetAttributeValue("map", 1);
        externalXml.Root.SetAttributeValue("map-render-mode", "legacy");
        externalXml.Root.SetAttributeValue("map-definition", "missing-foreign-map.xml");
        externalXml.Save(externalPath);
        var importedOnMap = ScenarioDocument.LoadOnCurrentMap(externalPath, currentMap);
        Check(importedOnMap.RenderMode == MAP_RENDER_MODE.LAYERED
            && importedOnMap.MapDefinition == currentMap.Resolve(currentMap.MapDefinition)
            && importedOnMap.Enabled.SequenceEqual(reload.Enabled)
            && importedOnMap.Countries.Count() == reload.Countries.Count() && importedOnMap.Dirty,
            "external scenario imports factions and BIN onto current map without loading foreign map references");
        externalXml.Root.SetAttributeValue("areasenable", null);
        externalXml.Save(externalPath);
        Check(ScenarioDocument.LoadOnCurrentMap(externalPath, currentMap).Enabled.SequenceEqual(currentMap.Enabled),
            "external scenario without a BIN preserves current map switches");
        bool mismatchRejected = false;
        try { ScenarioDocument.LoadOnCurrentMap(saved, ScenarioDocument.New(mapXml, areaCount - 1)); }
        catch (InvalidDataException) { mismatchRejected = true; }
        Check(mismatchRejected && !currentMap.Enabled[1],
            "external scenario with incompatible IDs or BIN count fails before modifying current map");
        Check(reload.MapDefinition=="maps/d-day-detailed.xml"&&(string)reload.Xml.Root.Attribute("areasenable")=="user://editor-test.bin","saved scenario reuses the named map and resolves its independent mask");
        Check((string)reload.Area(id).Attribute("custom-rule")=="keep"&&(int)reload.Area(id).Elements("army").First().Attribute("cards")==5&&reload.Xml.Root.Element("unknown-extension")!=null,"unsupported buffs and extension data survive load/edit/save");
        Check(reload.Countries.Count()==3&&reload.Enabled.SequenceEqual(doc.Enabled),"reopening preserves factions and switches");
        Check(MapRuntime.MapDocument.HashFile(geometry)==geometryBefore&&File.ReadAllText(mapXml)==mapBefore,"editing does not write into shared map geometry or XML");
        Check(FitBuffer("user://editor-test.bin",32)=="user://editor-test.bin","user-resource mask references survive the original fixed-width save header");
        var catalog=new EditorMapCatalog();
        Check(catalog.Search(false,"").Select(e=>e.Id).SequenceEqual(new[]{"d-day","d-day-detailed"}),"map catalog separates both Normandy packages from the legacy world");
        Check(catalog.Search(false,"DETAILED").Single().Id=="d-day-detailed"&&catalog.Search(false,"诺曼底").Length==2&&catalog.Search(true,"").Single().MapId==1,
            "map search supports Chinese names, case-insensitive asset IDs and separate legacy selection");
        Check(catalog.Search(false,"not-a-map").Length==0,"empty search results never select an unrelated map");
        foreach(var entry in catalog.Search(false,"")) {
            var package=MapRuntime.MapDocument.Load(GetPath(entry.Definition));
            var shape=new MapRuntime.MapGeometry(package);var mesh=new MapRuntime.MapMesh(shape);
            var links=new MapRuntime.MapLinks(shape,package.Links);var attributes=new MapRuntime.MapAttributes(shape,links);
            Check(shape.Regions.Length==entry.Regions&&mesh.Areas.Length==entry.Regions&&File.Exists(package.Resolve(package.Source.Uri)),"named map package and its independent resources load: "+entry.Id);
        }
        Check(FitBuffer("maps/d-day-detailed.enable.bin",32)=="maps/d-day-detailed.enable.bin","renamed map switch resource fits the original save header");
        var detailed=MapRuntime.MapDocument.Load(mapXml);
        var combination=new EditorMapAssembly(catalog,detailed);
        Check(combination[MapPart.Geometry].Id=="d-day-detailed"&&combination.Options(MapPart.Background).Length==2&&
            combination.Options(MapPart.Links).Length==1&&!combination.Changed,"combination opens the current geometry, with independent compatible resource choices");
        var detailedTypes=combination.Options(MapPart.Types).Single();
        combination.Clear(MapPart.Types);
        var composed=combination.Validate();
        Check(composed.Document.RegionTypes==null&&composed.Document.RegionEconomy!=null&&composed.Document.Links!=null,
            "omitting city types preserves independent economy and link resources");
        string combinedDefinition=combination.SaveDescriptor(composed.Document);
        using(var sceneMap=new MapRuntime.SceneMap(combinedDefinition,false))
            Check(sceneMap.Geometry.Regions.Length==1195&&sceneMap.Scale==8&&sceneMap.Attributes.Names.All(string.IsNullOrEmpty),
                "separate composition descriptors load in the game with the correct scene scale");
        var combinedDoc=ScenarioDocument.Load("conquest_11.xml",areaCount);
        int originalCountries=combinedDoc.Countries.Count(),originalArmies=combinedDoc.Areas.Sum(a=>a.Elements("army").Count());
        combinedDoc.UseMapDefinition(combinedDefinition);string combinedSave=combinedDoc.Save("combined-test");
        var combinedReload=ScenarioDocument.Load(combinedSave,areaCount);
        Check(combinedReload.MapDefinition==combinedDefinition&&combinedReload.Countries.Count()==originalCountries&&
            combinedReload.Areas.Sum(a=>a.Elements("army").Count())==originalArmies,"composition saves/reopens without copying resources or clearing the scenario layers");
        combination.Select(combination.Options(MapPart.Geometry).Single(s=>s.Id=="d-day"));
        Check(combination[MapPart.Types]==null&&combination.Validate().Geometry.Regions.Length==344,
            "changing geometry refreshes incompatible resources and preserves explicitly omitted layers");
        bool incompatible=false;try{combination.Select(detailedTypes);}catch(InvalidDataException){incompatible=true;}
        Check(incompatible,"resources from another topology cannot be combined with the new geometry");
        combination.Clear(MapPart.Links);
        Check(combination[MapPart.LinkAttributes]==null&&combination[MapPart.LinkGeography]==null&&combination.Options(MapPart.LinkAttributes).Length==0&&combination.Validate().Document.Links==null,
            "removing links clears dependent attributes while retaining geography and other layers");
        var wrapFont=new ecUniFont {fontHeight=10};
        foreach(char c in "中文a ")wrapFont.encoding[c]=new ecCharImage {encode=c,w=c==' '?5:10,image=new ecImage()};
        Check(ecText.WrapText(wrapFont,"中文中文",20)=="中文\n中文","Chinese wrapping breaks before the pending glyph without reading beyond the buffer");
        Check(ecText.WrapText(wrapFont,"aa aa",25)=="aa \naa","word wrapping subtracts the width of the space before the new line");
        Check(ecText.WrapText(wrapFont,"中文\n中文",20)=="中文\n中文","explicit paragraph breaks survive text wrapping");
        var factionCatalog=new FactionCatalog();
        Check(factionCatalog.Flags.Contains("de")&&factionCatalog.Flags.Contains("am")&&
            factionCatalog.Commanders.Any(c=>c.Name=="Guderian"&&c.Portrait!=""),"faction choices come from flag atlas and commander portrait definitions");
        var factionDoc=ScenarioDocument.Load("conquest_11.xml",areaCount);
        string sourcePath=GetPath("conquest_11.xml"),sourceBefore=File.ReadAllText(sourcePath);
        string[] filesBefore=Directory.GetFiles(root,"*",SearchOption.AllDirectories);
        var settings=new FactionSettings("de1","de","Guderian",true,"land",1.25f,3000,1500,3,'a',new Microsoft.Xna.Framework.Color(71,87,99,90));
        factionDoc.PutFaction(null,settings,factionCatalog);
        var expected=new XElement("country");settings.WriteTo(expected);
        Check(expected.Attributes().All(a=>factionDoc.Country("de1").Attribute(a.Name)?.Value==a.Value),"faction form stores every XML attribute including independent alpha and tax multiplier");
        factionDoc.SetOwner(id,"de1");factionDoc.Edit(()=>factionDoc.Country("de1").SetAttributeValue("extension","keep"));
        factionDoc.PutFaction("de1",settings with{Id="de2",AI=false,Defeated="core",TechLevel=5,Alliance='z'},factionCatalog);
        Check(factionDoc.Country("de1")==null&&(string)factionDoc.Area(id).Attribute("country")=="de2"&&
            (string)factionDoc.Country("de2").Attribute("extension")=="keep","editing faction ID updates ownership and preserves unknown attributes");
        Check(factionDoc.Undo()&&factionDoc.Country("de1")!=null&&(string)factionDoc.Area(id).Attribute("country")=="de1"&&factionDoc.Redo(),"faction edits and ownership renames undo atomically");
        var orderBefore=factionDoc.Countries.Select(c=>(string)c.Attribute("id")).ToArray();
        string countryBefore=factionDoc.Country("de2").ToString(),areasBefore=factionDoc.List("area").ToString();
        factionDoc.MoveFaction("de2",-1);
        Check(factionDoc.Countries.Select(c=>(string)c.Attribute("id")).SequenceEqual(new[]{orderBefore[0],"de2",orderBefore[1]})&&
            factionDoc.Country("de2").ToString()==countryBefore&&factionDoc.List("area").ToString()==areasBefore,
            "bubble move swaps adjacent factions without changing attributes, units or ownership");
        Check(factionDoc.Undo()&&factionDoc.Countries.Select(c=>(string)c.Attribute("id")).SequenceEqual(orderBefore)&&factionDoc.Redo(),
            "faction ordering supports atomic undo and redo");
        factionDoc.MoveFaction("de2",1);
        string orderSnapshot=factionDoc.Xml.ToString();factionDoc.MoveFaction("de2",1);
        Check(factionDoc.Xml.ToString()==orderSnapshot,"moving the last faction down does not mutate the document");
        CObjectDef.Instance().LoadCommanderDef();CObjectDef.Instance().LoadGeneralPhotos();
        foreach(var (name,flag) in new[]{("Bradley","am"),("Eisenhower","am"),("Kluge","de"),("Rundstedt","de"),("Simonds","ca")}){
            var definition=CObjectDef.Instance().GetCommanderDef(name);var photo=CObjectDef.Instance().GetGeneralPhoto(name);
            using var bitmap=SkiaSharp.SKBitmap.Decode(GetPath(photo.fileName.Replace(".webp","@2x.webp")));
            Check(definition?.country==flag&&definition.medal.Length==6&&bitmap.Width==photo.w*2&&bitmap.Height==photo.h*2&&
                factionCatalog.Commanders.Any(c=>c.Name==name&&c.Portrait==photo.fileName),"new commander definition and HD portrait resolve: "+name);
        }
        foreach(var invalid in new[]{settings with{Id="de2"},settings with{TechLevel=6},settings with{Name="missing-flag"},
            settings with{Commander="missing-commander"},settings with{Alliance='0'},settings with{TaxFactor=float.NaN},settings with{Money=-1},settings with{Defeated="invalid"}}){
            string snapshot=factionDoc.Xml.ToString();bool rejected=false;
            try{factionDoc.PutFaction(null,invalid,factionCatalog);}catch(InvalidDataException){rejected=true;}
            Check(rejected&&snapshot==factionDoc.Xml.ToString(),"invalid faction rejected atomically: "+invalid.Id+" / "+invalid.Name+" / "+invalid.TechLevel+" / "+invalid.Defeated);
        }
        foreach(var color in new[]{settings.Color,Microsoft.Xna.Framework.Color.Red,Microsoft.Xna.Framework.Color.White,Microsoft.Xna.Framework.Color.Black}){
            var hsv=FactionColor.ToHsv(color);
            Check(FactionColor.FromHsv(hsv.H,hsv.S,hsv.V,color.A)==color&&FactionColor.ParseHex(FactionColor.Hex(color),0)==color,"HSV and HEX round-trip preserve RGB and alpha: "+FactionColor.Hex(color));
        }
        Check(FactionColor.ParseHex("#475763",90)==settings.Color,"six-digit HEX preserves existing transparency");
        Check(File.ReadAllText(sourcePath)==sourceBefore&&Directory.GetFiles(root,"*",SearchOption.AllDirectories).SequenceEqual(filesBefore),"faction add/edit creates no files and never overwrites source assets");
        PlaygroundSelfTest.Run(root,Check);
        ScenarioDeploymentSelfTest.Run(Check);
        ScenarioRuntimeSelfTest.Run(root,Check);
        Console.WriteLine($"Scenario editor: {checks} checks passed. Output: {root}");
    }
}
