using System.Text.Json;
using System.Text.Json.Nodes;
using WC2.MapRuntime;
using Microsoft.Xna.Framework;

namespace WC2;

internal static class MapAttributesSelfTest
{
    internal static void Run(string root, Action<bool,string> check)
    {
        var map=MapDocument.Load(Path.Combine(root,"map.document.json"));
        var geometry=JsonNode.Parse(File.ReadAllText(map.Resolve(map.Geometry.Uri)));
        geometry["metadata"]=new JsonObject{["topologyId"]="attributes-fixture"};
        string geometryFile=Path.Combine(root,"attributes.geojson");File.WriteAllText(geometryFile,geometry.ToJsonString());
        map.TopologyId="attributes-fixture";map.Geometry=new(){Uri=geometryFile};
        object[] regions=Enumerable.Range(0,3).Select(id=>(object)new{areaId=id,sourceRegionId=100+id}).ToArray();
        MapResource Write(string file,object value){string full=Path.Combine(root,file);File.WriteAllText(full,JsonSerializer.Serialize(value));return new(){Uri=full};}
        object[] canonical={map.TopologyId,new object[]{"topology",new[]{new[]{0,1},new[]{0,2}}},new object[]{"remote",Array.Empty<int[]>()}};
        string linksId=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical))).ToLowerInvariant();
        map.Links=Write("attributes.links.json",new{format="wc2-region-links",version=1,topologyId=map.TopologyId,directed=false,regions,links=new[]{new{first=0,second=1},new{first=0,second=2}}});
        map.RegionTypes=Write("attributes.types.json",new{format="wc2-region-types",version=1,topologyId=map.TopologyId,regions,entries=Enumerable.Range(0,3).Select(id=>new{areaId=id,sourceRegionId=100+id,type=id==0?"capital":"normal",name=id==0?"Paris":"",nameItalic=id==0})});
        map.RegionEconomy=Write("attributes.economy.json",new{format="wc2-region-economy",version=1,topologyId=map.TopologyId,regions,entries=Enumerable.Range(0,3).Select(id=>new{areaId=id,sourceRegionId=100+id,baseTax=7,baseIndustry=3})});
        map.RegionGeography=Write("attributes.geography.json",new{format="wc2-region-geography",version=1,topologyId=map.TopologyId,regions,entries=Enumerable.Range(0,3).Select(id=>new{areaId=id,sourceRegionId=100+id,domain=id==1?"sea":"land"})});
        map.LinkGeography=Write("attributes.edge-geography.json",new{format="wc2-link-geography",version=1,topologyId=map.TopologyId,linksId,regions,
            topologyEdges=new[]{new{first=0,second=1,coast=true,river=true,riverWidthScale=2},new{first=0,second=2,coast=false,river=false,riverWidthScale=1}},remoteLinks=Array.Empty<object>()});
        // Fixture saves earlier in the suite may have unrelated optional refs.
        map.RegionTerrain=null;map.LinkAttributes=null;
        string documentFile=Path.Combine(root,"attributes.document.json");map.Save(documentFile);
        var shape=new MapGeometry(map);var links=new MapLinks(shape,map.Links);var attributes=new MapAttributes(shape,links);
        check(attributes.Domains.SequenceEqual(new[]{"land","sea","land"}),"independent geography overrides display-source domains");
        check(attributes.Names[0]=="Paris"&&attributes.Names[1]==""&&attributes.Types[0]=="capital","optional names and city types load from separate type table");
        check(attributes.NameItalic[0]&&!attributes.NameItalic[1],"per-region italic name style loads independently");
        check(attributes.BaseTax.All(n=>n==7)&&attributes.BaseIndustry.All(n=>n==3),"independent economy loads tax and base industry");
        var rivers=MapDecoration.RiverSegments(shape,attributes);
        check(rivers.Length>0&&rivers.All(s=>s.WidthScale==2)&&links.EdgeCount==2,"river display uses authored link flags and width without changing links");
        var rightAngle = new MapRiverStroke(new[] {
            new MapDecoration.RiverSegment(new(0,0),new(10,0),3),
            new MapDecoration.RiverSegment(new(10,0),new(10,10),3) });
        rightAngle.Update(Matrix.CreateScale(10),10);
        check(rightAngle.Vertices.Take(rightAngle.VertexCount).Any(v=>Vector3.Distance(v.Position,new(102.4f,-2.4f,0))<.001f),
            "three-times-wide rivers retain the outer right-angle corner with a joined miter");
        var sharp = new MapRiverStroke(new[] {
            new MapDecoration.RiverSegment(new(0,0),new(10,0),3),
            new MapDecoration.RiverSegment(new(10,0),new(0,.001f),3) });
        sharp.Update(Matrix.CreateScale(10),10);
        check(sharp.Vertices.Take(sharp.VertexCount).All(v=>float.IsFinite(v.Position.X)&&float.IsFinite(v.Position.Y)&&
            v.Position.X>=-3&&v.Position.X<=103&&Math.Abs(v.Position.Y)<3),
            "sharp river turns use a bounded bevel rather than an unbounded spike");
        check(MapRiverStroke.WidthPixels(.01f,3)==MapRiverStroke.WidthPixels(.01f,1)&&
            Math.Abs(MapRiverStroke.WidthPixels(20,3)-3*MapRiverStroke.WidthPixels(20,1))<.001f,
            "river width multiplies map units without multiplying the overview pixel floor");
        using(var names=MapFontAtlas.Build(new[]{"Paris","Sainte-Mere-Eglise"})){
            var shortInk=MapFontAtlas.Measure(names.Glyphs,"Paris");
            var longInk=MapFontAtlas.Measure(names.Glyphs,"Sainte-Mere-Eglise");
            var baseline=new Vector2(2,25);
            float shortScale=MapLabelLayout.FitScale(shape.Regions[0],baseline,31,shortInk);
            float longScale=MapLabelLayout.FitScale(shape.Regions[0],baseline,31,longInk);
            check(longScale>0&&longScale<shortScale&&MapLabelLayout.Fits(shape.Regions[0],baseline,longInk,longScale),
                "long city names fit the actual region at their authored baseline");
            float tiny=MapLabelLayout.FitScale(shape.Regions[2],new(10.2f,11.5f),2,longInk);
            check(tiny>0&&tiny*MapFontAtlas.FontPixels<1&&MapLabelLayout.Fits(shape.Regions[2],new(10.2f,11.5f),longInk,tiny),
                "tiny region names scale down without a fixed font-size floor");
            check(Math.Abs(MapLabelLayout.Coverage(shape.Regions[0],Vector2.Zero,new(8,8,6,6),1)-32d/36)<1e-6&&
                !MapLabelLayout.Fits(shape.Regions[0],Vector2.Zero,new(9.5f,9.5f,3,3),1),
                "label fitting subtracts island holes and rejects boxes with more than one third outside land");
            var square=new MapRegion{Bounds=new(0,0,10,10),Polygons=new[]{new[]{new[]{new Vector2(0,0),new Vector2(10,0),new Vector2(10,10),new Vector2(0,10)}}}};
            check(MapLabelLayout.Fits(square,Vector2.Zero,new(0,2,15,4),1)&&
                !MapLabelLayout.Fits(square,Vector2.Zero,new(0,2,15.1f,4),1),
                "city names may extend outside their region while exactly two thirds of the ink box remains inside");
            check(Math.Abs(MapLabelLayout.Coverage(square,Vector2.Zero,new(-5,-5,20,20),1)-.25)<1e-6,
                "label overlap measures area rather than corners or contour crossing count");
        }
        using(var atlas=MapFontAtlas.Build(new[]{"Paris","Paris"})){
            check(atlas.Glyphs.Count==5&&atlas.Pages.Count==1&&atlas.Pages[0].Pixels.Any(p=>p.Alpha>0),"shared glyph atlas reuses repeated names and has rendered text pixels");
            check(atlas.Glyphs.Values.All(g=>g.Advance>0&&g.Source.Right<=512&&g.Source.Bottom<=512),"glyph atlas stores bounded source rectangles and font advances");
        }
        using(var empty=MapFontAtlas.Build(new[]{""}))check(empty.Pages.Count==0,"unnamed old maps allocate no font atlas pages");
        using(var mixed=MapFontAtlas.Build(new[]{("Paris",false),("Paris",true),("Paris",true)})){
            check(mixed.Glyphs.Count==10&&mixed.Glyphs[("P",false)].Source!=mixed.Glyphs[("P",true)].Source,
                "normal and italic glyph variants share an atlas without overwriting one another");
        }
        var generated=new MapPresentation(shape,new MapMesh(shape));
        check(Enumerable.Range(0,3).All(id=>shape.Regions[id].Contains(generated.Regions[id].Army.X,generated.Regions[id].Army.Y)&&
            shape.Regions[id].Contains(generated.Regions[id].Marker.X,generated.Regions[id].Marker.Y)),"default render anchors stay inside their own region, including tiny islands");
        var pointEntries=generated.Regions.Select((p,id)=>new {areaId=id,sourceRegionId=100+id,
            army=new[]{p.Army.X,p.Army.Y},flag=new[]{p.Flag.X,p.Flag.Y},
            marker=id==0?new[]{20f,30f}:new[]{p.Marker.X,p.Marker.Y},label=new[]{p.Label.X,p.Label.Y},building=new[]{p.Building.X,p.Building.Y}}).ToArray();
        map.RegionPresentation=Write("attributes.presentation.json",new{format="wc2-region-presentation",version=1,coordinateSpace="map-local",topologyId=map.TopologyId,entries=pointEntries});
        map.Save(documentFile);
        var authored=new MapPresentation(shape,new MapMesh(shape));
        check(authored.Regions[0].Marker==new Microsoft.Xna.Framework.Vector2(20,30),"authored southeast marker overrides the northwest preference without being moved back");
        check(authored.Regions.All(p=>p.Installation==p.Building),"old presentation tables retain the previous building anchor for installations");
        var independent=JsonNode.Parse(File.ReadAllText(map.Resolve(map.RegionPresentation.Uri)));
        independent["entries"][0]["flag"]=new JsonArray(20,25);independent["entries"][0]["installation"]=new JsonArray(25,30);
        map.RegionPresentation=Write("attributes.independent-points.json",independent);map.Save(documentFile);
        var broken=JsonNode.Parse(File.ReadAllText(map.Resolve(map.RegionPresentation.Uri)));broken["entries"][0]["army"]=new JsonArray(11,11);
        var presentation=map.RegionPresentation;map.RegionPresentation=Write("attributes.bad-presentation.json",broken);
        bool badPoint=false;try{_=new MapPresentation(shape,new MapMesh(shape));}catch(InvalidDataException){badPoint=true;}
        check(badPoint,"render point in another island or a polygon hole is rejected");map.RegionPresentation=presentation;
        string wrapper=Path.Combine(root,"attributes.map.xml");File.WriteAllText(wrapper,"<map document=\"attributes.document.json\" scene-scale=\"8\" />");
        var scene=new CScene();scene.Init(null,1,MAP_RENDER_MODE.LAYERED,wrapper,false);
        check(scene.DocumentMap.FlagPoint(0)==new Vector2(160,200)&&scene.DocumentMap.InstallationPoint(0)==new Vector2(200,240)&&
            scene.GetArea(0).info.installationPos.SequenceEqual(new[]{200,240}),"runtime flag and installation anchors independently reach scaled scene positions");
        check(scene.camera.MaximumScale>1,"new map maximum zoom responds to the smallest island area");
        scene.camera.SetPosAndScale(100,100,1000);
        check(scene.camera.scale==scene.camera.MaximumScale,"new map camera clamps at its derived maximum zoom");
        var legacyCamera=new CCamera();legacyCamera.Init(0,0,1000,1000);legacyCamera.SetPosAndScale(500,500,1000);
        check(legacyCamera.MaximumScale==1&&legacyCamera.scale==1,"legacy cameras keep the original maximum scale");
        using(var scaled=new SceneMap(wrapper,false)){
            File.WriteAllText(Path.Combine(root,"attributes.half.xml"),"<map document=\"attributes.document.json\" scene-scale=\"4\" />");
            using var half=new SceneMap(Path.Combine(root,"attributes.half.xml"),false);
            check(scaled.FlagWidth(0)>0&&Math.Abs(scaled.FlagWidth(0)-half.FlagWidth(0)*2)<.001f&&scaled.FlagWidth(0)>scaled.FlagWidth(2)*10,
                "document flags follow individual region area and scene scale, not the global average");
            check(scaled.RecruitIndicatorScale(0,132)>scaled.RecruitIndicatorScale(2,132)*10&&
                Math.Abs(scaled.RecruitIndicatorScale(0,132)-2*half.RecruitIndicatorScale(0,132))<.001f,
                "recruit arrows follow local region size and explicit map scale");
        }
        check(!scene.GetArea(0).info.sea&&scene.GetArea(1).info.sea&&scene.GetArea(0).info.areaType==CAPITAL,"new map geography and type tables reach gameplay");
        check(scene.GetArea(0).info.tax==7&&scene.GetArea(0).info.baseIndustry==3&&scene.GetArea(0).GetIndustry()==13,"new map base industry contributes independently to original city industry");
        scene.InitAreas(1,null);
        check(scene.GetArea(0).info.tax==7&&scene.GetArea(0).info.areaType==CAPITAL&&scene.GetArea(0).info.baseIndustry==3,"adjacency refresh never overwrites document attributes with legacy areatax");
        scene.CreateArrow(0,2);
        var arrow=scene.GetArea(2);
        float arrowWidth=Vector2.Distance(new(arrow.arrowStartOffset[0],arrow.arrowStartOffset[1]),
            new(arrow.arrowStartOffsetMinus[0],arrow.arrowStartOffsetMinus[1]));
        var start=scene.DocumentMap.Anchor(0);var end=scene.DocumentMap.Anchor(2);
        check(arrowWidth>0&&arrowWidth<=Vector2.Distance(start,end)*.44f+.001f&&
            arrowWidth<=scene.DocumentMap.RecruitIndicatorScale(2,1)*.6f+.001f,
            "movement and attack arrow width respects the smaller region and link length");
        check(Vector2.Distance(new((arrow.arrowStartOffset[0]+arrow.arrowStartOffsetMinus[0])/2,
            (arrow.arrowStartOffset[1]+arrow.arrowStartOffsetMinus[1])/2),start)<.001f,
            "movement arrow uses the precise authored unit point");
        scene.CreateArrow(0,0);
        check(scene.GetArea(0).arrowEndOffset.All(float.IsFinite),"zero-length arrows remain finite");
        var flag=new GUISelBattle.ImageInfo {image=new ecImage {textureRect=new ecTextureRect(0,0,30,50,7,46)},scale=4};
        var shadow=new ecImage {textureRect=new ecTextureRect(0,0,40,20,10,5)};
        foreach (float x in new[]{-100f,0,999f}) foreach(float y in new[]{-100f,0,999f}) {
            flag.x=x;flag.y=y;flag.scale=4;
            GUISelCountry.FitPreviewFlag(flag,200,160,shadow);
            check(flag.x-10*flag.scale>=-.001f&&flag.x+30*flag.scale<=200.001f&&
                flag.y-46*flag.scale>=-.001f&&flag.y+15*flag.scale<=160.001f,
                "preview clamps the whole flag and shadow at map edges: "+x+","+y);
        }
        scene.Release();
        var invalid=JsonNode.Parse(File.ReadAllText(map.Resolve(map.RegionTypes.Uri)));invalid["topologyId"]="stale";
        var previous=map.RegionTypes;map.RegionTypes=Write("attributes.bad.json",invalid);
        bool rejected=false;try{_=new MapAttributes(shape,links);}catch(InvalidDataException){rejected=true;}
        check(rejected,"stale attribute topology is rejected");map.RegionTypes=previous;
        var noTables=MapDocument.Load(documentFile);noTables.RegionTypes=null;noTables.RegionEconomy=null;noTables.RegionGeography=null;noTables.LinkGeography=null;
        var legacy=new MapAttributes(new MapGeometry(noTables),null);
        check(legacy.Names.All(string.IsNullOrEmpty)&&legacy.BaseIndustry.All(n=>n==0),"old document maps without tables retain unnamed zero-base-industry defaults");
    }
}
