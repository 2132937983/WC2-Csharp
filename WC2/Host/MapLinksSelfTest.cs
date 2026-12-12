using System.Text.Json.Nodes;
using System.Xml.Linq;
using WC2.MapRuntime;

namespace WC2;

internal static class MapLinksSelfTest
{
    internal static void Run(string root, Action<bool, string> check)
    {
        var scenario = XDocument.Load(GetPath("conquest_11.xml"));
        string definition = scenario.Root.Attribute("map-definition").Value;
        string switches = scenario.Root.Attribute("areasenable").Value;
        check(FitBuffer(switches,32)==switches,"map-local switch path fits the original save header without truncation");
        var scene = new CScene();
        scene.Init(switches, 1, MAP_RENDER_MODE.LAYERED, definition, false);
        var map = scene.DocumentMap;
        check(scene.areaCount == 1195 && map.Links.EdgeCount == 3445, "current conquest11 imports 1195 regions and 3445 authored links");
        check(map.Attributes.Names.Count(n=>!string.IsNullOrEmpty(n))==34 &&
            map.Attributes.Names.Count(n=>n=="Paris")==1 && map.Attributes.Names[843]=="Paris" &&
            map.Attributes.Types[843]=="capital", "detailed Normandy names and the unique Paris capital are preserved");
        check(map.Attributes.Edges.Count(e=>e.River)==143 && MapDecoration.RiverSegments(map.Geometry,map.Attributes).Length>0,
            "detailed Normandy river contacts have drawable contour segments");
        using(var names=MapFontAtlas.Build(map.Attributes.Names.Select((name,id)=>(name,map.Attributes.NameItalic[id])))){
            check(Enumerable.Range(0,scene.areaCount).Where(id=>map.Attributes.Names[id].Length>0).All(id=>{
                var ink=MapFontAtlas.Measure(names.Glyphs,map.Attributes.Names[id],map.Attributes.NameItalic[id]);
                var region=map.Geometry.Regions[id];var baseline=map.Presentation.Regions[id].Label;
                float size=MapLabelLayout.FitScale(region,baseline,map.Presentation.Spans[id],ink);
                return size>0&&MapLabelLayout.Fits(region,baseline,ink,size);
            }),"all 34 detailed Normandy labels keep two thirds of their ink boxes in their regions without moving their baselines");
        }
        check(map.Document.RegionPresentation!=null && map.Presentation.Regions.All(p=>p.Flag==p.Building) &&
            map.Presentation.Regions.Count(p=>p.Army!=p.Flag)>300,
            "exported flag feet align with construction icons while city attributes and troops retain separate anchors");
        check(map.Presentation.Regions.All(p=>p.Label.X>p.Marker.X && p.Label.Y>p.Marker.Y),
            "current map names sit beside their independently placed city markers");
        check(Enumerable.Range(0,scene.areaCount).All(id=>scene.GetArea(id).info.sea==(map.Attributes.Domains[id]=="sea") &&
            scene.GetArea(id).info.tax==map.Attributes.BaseTax[id] && scene.GetArea(id).info.baseIndustry==map.Attributes.BaseIndustry[id]),
            "production game areas use independent geography and economy tables");
        check(Enumerable.Range(0, scene.areaCount).All(a =>
            Enumerable.Range(0, scene.GetNumAdjacentAreas(a)).Select(i => scene.GetAdjacentAreaID(a, i))
            .SequenceEqual(map.Links.Neighbors[a]) && map.Links.Neighbors[a].All(b => scene.CheckAdjacent(b, a))),
            "every authored link reaches gameplay queries symmetrically");
        check(map.Geometry.Regions.All(r => { var p = map.Anchor(r.Index); return map.HitTest(p.X, p.Y) == r.Index; }),
            "new map anchors remain pickable after geometry update");
        int target = map.Links.Neighbors[0][0];
        scene.areaSelected = scene.GetArea(0);
        check(scene.AdjacentLinkSegments(false).Select(e=>e.AreaId).Order().SequenceEqual(map.Links.Neighbors[0])&&
            !map.AreaOverlays(scene,false,null).Any(o=>o.AfterFill),"selection draws authored neighbor links without tinting adjacent polygons");
        check(!scene.ShouldHighlightAdjacentArea(0, false) && map.AreaOverlays(scene, true, null).Count == 0,
            "neighbor links exclude selection and skip mode");
        scene.fightFlashAreaId[0] = target;
        check(!scene.ShouldHighlightAdjacentArea(target, false), "combat flashes take priority over neighbor links");
        scene.fightFlashAreaId[0] = -1;
        string mask = Path.Combine(root, "links-switches.bin");
        void Mask(bool enabled) {
            using var writer = new BinaryWriter(File.Create(mask)); writer.Write(scene.areaCount);
            for (int i = 0; i < scene.areaCount; i++) writer.Write((byte)(i == target && !enabled ? 0 : 1));
            writer.Close(); scene.LoadAreaEnable(mask, true);
        }
        Mask(false);
        check(!scene.ShouldHighlightAdjacentArea(target, false), "neighbor links respect disabled region switches");
        check(scene.GetNumAdjacentAreas(target) == 0 && !scene.CheckAdjacent(0, target) && scene.IsAdjoin(0, target),
            "disabled regions filter runtime links without losing authored topology");
        Mask(true);
        scene.areaSelected = null;
        check(map.AreaOverlays(scene, false, null).Count == 0&&!scene.AdjacentLinkSegments(false).Any(), "clearing selection removes every neighbor line");
        check(scene.CheckAdjacent(0, target), "reenabling switches restores links");
        scene.GetArea(target).info.enable=false;scene.RefreshDocumentAdjacency(new[]{target});
        var incremental=Enumerable.Range(0,scene.areaCount).Select(a=>Enumerable.Range(0,scene.GetNumAdjacentAreas(a)).Select(i=>scene.GetAdjacentAreaID(a,i)).ToArray()).ToArray();
        scene.RefreshDocumentAdjacency();
        check(Enumerable.Range(0,scene.areaCount).All(a=>incremental[a].SequenceEqual(Enumerable.Range(0,scene.GetNumAdjacentAreas(a)).Select(i=>scene.GetAdjacentAreaID(a,i)))),"incremental switch painting matches a full topology refresh");
        scene.GetArea(target).info.enable=true;scene.RefreshDocumentAdjacency(new[]{target});
        scene.DelAdjoin(0, target);
        check(!scene.IsAdjoin(0, target) && !scene.CheckAdjacent(target, 0), "link deletion updates both directions");
        scene.MakeAdjoin(0, target);
        check(scene.CheckAdjacent(0, target) && scene.CheckAdjacent(target, 0), "link insertion updates both directions");

        var original = JsonNode.Parse(File.ReadAllText(map.Document.Resolve(map.Document.Links.Uri)));
        string testFile = Path.Combine(root, "mutated-links.json");
        var resource = new MapResource { Uri = testFile };
        void Reject(Action<JsonNode> mutate, string reason) {
            var node = original.DeepClone(); mutate(node); File.WriteAllText(testFile, node.ToJsonString());
            bool rejected = false;
            try { _ = new MapLinks(map.Geometry, resource); } catch (InvalidDataException) { rejected = true; }
            check(rejected, reason);
        }
        Reject(n => n["topologyId"] = "wrong", "links reject different topology revision");
        Reject(n => n["regions"][0]["sourceRegionId"] = -1, "links reject mismatched source IDs");
        Reject(n => n["links"].AsArray().Add(n["links"][0].DeepClone()), "links reject duplicate edges");
        Reject(n => n["links"][0]["second"] = n["links"][0]["first"].DeepClone(), "links reject self edges");
        Reject(n => n["links"][0]["second"] = scene.areaCount, "links reject out of range IDs");
        var star = original.DeepClone(); var edges = new JsonArray();
        for (int i = 1; i <= 20; i++) edges.Add(new JsonObject { ["first"] = 0, ["second"] = i });
        star["links"] = edges; File.WriteAllText(testFile, star.ToJsonString());
        var graph = new MapLinks(map.Geometry, resource);
        scene.SetDocumentAdjacency(graph.Neighbors);
        check(scene.GetNumAdjacentAreas(0) == 20 && scene.GetAdjacentAreaID(0, 19) == 20 && scene.CheckAdjacent(20, 0),
            "independent links retain more than sixteen neighbors");
        scene.Release();
        scene.Init(null,1,MAP_RENDER_MODE.LAYERED,Path.Combine(root,"unlinked.xml"),false);
        check(scene.areaCount==1195&&scene.DocumentMap.Links==null&&scene.DocumentMap.Attributes.Names.All(string.IsNullOrEmpty),
            "JSON map wrappers remain loadable without optional attribute tables");
        scene.Release();
        var legacy = new CScene { areaCount = 2, adjoin = new int[34] };
        legacy.areaList.Add(new CArea { id = 0, info = new AreaInfo { enable = true } });
        legacy.areaList.Add(new CArea { id = 1, info = new AreaInfo { enable = true } });
        legacy.adjoin[0] = 1; legacy.adjoin[1] = 1; legacy.areaSelected = legacy.areaList[0];
        check(legacy.ShouldHighlightAdjacentArea(1, false) && !legacy.ShouldHighlightAdjacentArea(1, true),
            "legacy rendering shares the same runtime adjacency highlighting policy");
        check(scene.GetNumAdjacentAreas(0) == 0, "release clears dynamic adjacency");
        scene.Init(null, 1, MAP_RENDER_MODE.LAYERED, Path.Combine(root,"unlinked.xml"), false);
        check(scene.GetNumAdjacentAreas(0) == 0, "old map reload never inherits new map links");
        scene.Release();
    }
}
