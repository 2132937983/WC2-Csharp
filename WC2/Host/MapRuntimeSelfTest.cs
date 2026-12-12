using System.Text.Json;
using Microsoft.Xna.Framework;
using SkiaSharp;
using WC2.MapRuntime;

namespace WC2;

public static class MapRuntimeSelfTest
{
    public static void Run(string output = null)
    {
        ecGame.ConfigurePaths(null, null);
        string root = Path.GetFullPath(output ?? Path.Combine(Path.GetTempPath(), "wc2-map-test-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        int checks = 0;
        void Check(bool condition, string name)
        { if (!condition) throw new InvalidOperationException("Map runtime test failed: " + name); ++checks; Console.WriteLine("PASS " + name); }
        File.WriteAllText(Path.Combine(root, "source.svg"), """
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="80" viewBox="0 0 100 80">
              <rect width="50" height="80" fill="blue"/><rect x="50" width="50" height="80" fill="red"/>
            </svg>
            """);
        static double[][] Ring(double x, double y, double w, double h) =>
            new[] { new[] { x, y }, new[] { x + w, y }, new[] { x + w, y + h }, new[] { x, y + h }, new[] { x, y } };
        var polygons = new[] { new[] { Ring(0, 0, 25, 40), Ring(10, 10, 2, 2) },
            new[] { Ring(25, 0, 25, 40) }, new[] { Ring(10, 10, 2, 2) } };
        var features = polygons.Select((p, id) => new { type = "Feature", properties = new { areaId = id, sourceRegionId = 100 + id, domainKind = "sea" },
            geometry = new { type = "Polygon", coordinates = p } });
        File.WriteAllText(Path.Combine(root, "board.geojson"), JsonSerializer.Serialize(new { type = "FeatureCollection", features }));
        var triangles = new List<float[]>[3];
        for (int i = 0; i < 3; i++) triangles[i] = new();
        void Rect(int id, float x, float y, float w, float h)
        {
            triangles[id].Add(new[] { x, y, x + w, y, x + w, y + h });
            triangles[id].Add(new[] { x, y, x + w, y + h, x, y + h });
        }
        Rect(0, 0, 0, 25, 10); Rect(0, 0, 12, 25, 28); Rect(0, 0, 10, 10, 2); Rect(0, 12, 10, 13, 2);
        Rect(1, 25, 0, 25, 40); Rect(2, 10, 10, 2, 2);
        using (var writer = new BinaryWriter(File.Create(Path.Combine(root, "board.mesh.bin"))))
        {
            int n = triangles.Sum(t => t.Count) * 3;
            writer.Write(Encoding.ASCII.GetBytes("BMSH")); writer.Write(1); writer.Write(3); writer.Write(n); writer.Write(n);
            int first = 0;
            foreach (var t in triangles) { writer.Write(first); writer.Write(t.Count * 3); first += t.Count * 3; }
            foreach (var t in triangles) foreach (var triangle in t) foreach (float coordinate in triangle) writer.Write(coordinate);
            for (int i = 0; i < n; i++) writer.Write(i);
        }
        var doc = new MapDocument { Id = "fixture", Name = "Runtime seam and island test", Revision = "fixture-1",
            Source = new() { Uri = Path.Combine(root, "source.svg"), Width = 100, Height = 80, RepeatX = true },
            Crop = new() { X = 75, Y = 10, Width = 50, Height = 40 },
            Geometry = new() { Uri = Path.Combine(root, "board.geojson") }, Mesh = new() { Uri = Path.Combine(root, "board.mesh.bin") } };
        doc.Source.Sha256 = MapDocument.HashFile(doc.Source.Uri); // Explicit legacy checksum coverage.
        string mapPath = Path.Combine(root, "map.document.json"); doc.Save(mapPath); doc = MapDocument.Load(mapPath);
        var shape = new MapGeometry(doc); var mesh = new MapMesh(shape);
        MapImportSelfTest.Run(root, Check);
        foreach(var bounds in new[]{new MapBounds(-5,-5,10,10),new MapBounds(0,0,50,40),new MapBounds(9,9,4,4),new MapBounds(-10000,-10000,20000,20000),new MapBounds(100,100,1,1)})
            Check(shape.Query(bounds).Select(r=>r.Index).Order().SequenceEqual(shape.Regions.Where(r=>r.Bounds.Intersects(bounds)).Select(r=>r.Index).Order()),"indexed brush query matches exhaustive bounds candidates: "+bounds);
        MapAttributesSelfTest.Run(root, Check);
        Check(MapMesh.RegionColor(doc, shape.Regions[0]).A == 0, "unassigned regions have no debug tile tint");
        Check(shape.HitTest(5, 5) == 0 && shape.HitTest(30, 20) == 1, "exact region picking");
        Check(!shape.Regions[0].Contains(11, 11) && shape.HitTest(11, 11) == 2, "hole and tiny island picking");
        Check(shape.HitTest(55, 5) == null && shape.HitTest(-5, 5) == null, "regional seam crop stays finite");
        doc.RepeatX = true;
        Check(shape.HitTest(55, 5) == 0 && shape.HitTest(-5, 5) == 1, "full-board periodic picking");
        doc.RepeatX = false;
        Check(mesh.Areas.Length == 3 && mesh.FillIndices.Length == 36 && mesh.Vertices.Length < 36 + 15, "mesh ranges and indexed vertices");
        using (var cache = new MapBackgroundCache(doc, Path.Combine(root, "cache")))
        {
            string tile = cache.GetTileAsync(0, 0, 0).GetAwaiter().GetResult();
            using var image = SKBitmap.Decode(tile);
            Check(image.GetPixel(5, 5).Red > 240 && image.GetPixel(30, 5).Blue > 240, "SVG crop rasterizes across source seam");
            Check(image.GetPixel(51, 5).Alpha == 0 && image.GetPixel(5, 41).Alpha == 0, "crop clips tile padding");
            doc.Id = "other-overlay"; doc.Revision = "other-geometry";
            using var other = new MapBackgroundCache(doc, Path.Combine(root, "cache"));
            Check(cache.CacheKey == other.CacheKey, "background cache shared across overlays");
            var stamp = File.GetLastWriteTimeUtc(tile);
            Check(other.GetTileAsync(0, 0, 0).GetAwaiter().GetResult() == tile && File.GetLastWriteTimeUtc(tile) == stamp, "existing tile reused");
        }
        doc.View = new() { X = 12, Y = 18, Zoom = 2 }; doc.SelectedRegion = 2; doc.RegionColors[2] = "#11223380";
        string neutralSource=Path.Combine(root,"neutral-source.svg");
        File.WriteAllText(neutralSource,"""
            <svg xmlns="http://www.w3.org/2000/svg" width="200" height="160" viewBox="0 0 100 80">
              <defs><mask id="water" maskUnits="userSpaceOnUse" maskContentUnits="userSpaceOnUse" mask-type="luminance" style="mask-type:luminance" x="0" y="0" width="100" height="80">
                <rect width="100" height="80" fill="white"/><rect x="40" y="20" width="20" height="20" fill="black"/>
              </mask></defs>
              <g fill="#e9e2cf" mask="url(#water)"><rect x="10" y="0" width="80" height="80"/></g>
              <g fill="none" stroke="#756f61"><rect x="40" y="20" width="20" height="20"/></g>
            </svg>
            """);
        var neutral=new MapDocument { Id="neutral-fixture",Source=new() { Uri=neutralSource,Width=100,Height=80,Appearance="geography-neutral" },
            Crop=new() {Width=100,Height=80},Geometry=new() {Uri=doc.Resolve(doc.Geometry.Uri)},Mesh=new() {Uri=doc.Resolve(doc.Mesh.Uri)} };
        using(var neutralCache=new MapBackgroundCache(neutral,Path.Combine(root,"cache"))) {
            using var image=SKBitmap.Decode(neutralCache.GetTileAsync(0,0,0).GetAwaiter().GetResult());
            Check(image.GetPixel(5,30).Alpha==0&&image.GetPixel(50,30).Alpha==0&&image.GetPixel(20,30).Alpha==255,
                "neutral SVG preserves opaque land and transparent sea/lake interiors");
            Check(image.GetPixel(50,20).Alpha>0,"neutral SVG retains lake outlines");
        }
        string neutralSaved=Path.Combine(root,"neutral.document.json");neutral.Save(neutralSaved);
        Check(MapDocument.Load(neutralSaved).Source.Appearance=="geography-neutral","source appearance survives map saves");
        string linksPath = Path.Combine(root, "links.json");
        File.WriteAllText(linksPath, "{\"format\":\"wc2-region-links\",\"version\":1}");
        doc.TopologyId = "fixture-topology"; doc.Links = new() { Uri = linksPath };
        foreach(string table in new[] { "types", "economy", "terrain", "link-attributes", "region-geography", "link-geography" })
            File.WriteAllText(Path.Combine(root,table+".json"),"{}");
        doc.RegionTypes=new() { Uri=Path.Combine(root,"types.json") };
        doc.RegionEconomy=new() { Uri=Path.Combine(root,"economy.json") };
        doc.RegionTerrain=new() { Uri=Path.Combine(root,"terrain.json") };
        doc.LinkAttributes=new() { Uri=Path.Combine(root,"link-attributes.json") };
        doc.RegionGeography=new() { Uri=Path.Combine(root,"region-geography.json") };
        doc.LinkGeography=new() { Uri=Path.Combine(root,"link-geography.json") };
        string saved = Path.Combine(root, "saves", "saved.json"); doc.Save(saved);
        var restored = MapDocument.Load(saved);
        Check(restored.View.Zoom == 2 && restored.SelectedRegion == 2 && restored.RegionColors[2] == "#11223380", "map camera selection and colors survive save");
        Check(restored.Resolve(restored.Source.Uri) == Path.Combine(root, "source.svg"), "save rebases external resources");
        Check(restored.TopologyId == doc.TopologyId && restored.Resolve(restored.Links.Uri) == linksPath &&
            string.IsNullOrEmpty(restored.Links.Sha256), "optional link resource remains independent and survives map save");
        Check(restored.Resolve(restored.RegionTypes.Uri)==doc.RegionTypes.Uri &&
            restored.Resolve(restored.RegionEconomy.Uri)==doc.RegionEconomy.Uri &&
            restored.Resolve(restored.RegionTerrain.Uri)==doc.RegionTerrain.Uri &&
            restored.Resolve(restored.LinkAttributes.Uri)==doc.LinkAttributes.Uri &&
            restored.Resolve(restored.RegionGeography.Uri)==doc.RegionGeography.Uri &&
            restored.Resolve(restored.LinkGeography.Uri)==doc.LinkGeography.Uri &&
            string.IsNullOrEmpty(restored.RegionEconomy.Sha256),
            "independent type economy terrain and link tables survive rebased map saves");
        string manifest = Path.Combine(root, "manifest.xml");
        File.WriteAllText(manifest, """
            <board-package id="legacy" version="1"><scene width="50" height="40" wrap-x="true"/>
            <source image="source.svg" width="100" height="80" crop-x="75" crop-y="10" crop-width="50" crop-height="40"/>
            <areas geometry="board.geojson" mesh="board.mesh.bin"/></board-package>
            """);
        Check(!MapDocument.Load(manifest).RepeatX, "legacy seam flag does not repeat regional board");
        File.AppendAllText(Path.Combine(root, "source.svg"), "\n<!-- changed -->");
        bool rejected = false;
        try { MapDocument.Load(saved); } catch (InvalidDataException) { rejected = true; }
        Check(rejected, "changed resource revision detected");
        string realSource = Path.Combine(AssetsRoot, "maps", "world-gameplay-background.svg");
        if (File.Exists(realSource))
        {
            var world = new MapDocument { Source = new() { Uri = realSource, Width = 9843, Height = 5726, RepeatX = true },
                Crop = new() { X = 4627.548, Y = 1398.920, Width = 254.810, Height = 123.516 } };
            using var realCache = new MapBackgroundCache(world, Path.Combine(root, "cache"));
            using var tile = SKBitmap.Decode(realCache.GetTileAsync(0, 0, 0).GetAwaiter().GetResult());
            Check(tile.GetPixel(50, 50).Alpha > 0, "production world SVG rasterizes without a per-level screenshot");
        }
        // Keep the optional fixture launchable after the revision-mismatch test.
        doc.Source.Sha256 = ""; doc.Save(mapPath);
        var unlinkedDocument = MapDocument.Load(GetPath("maps/d-day-detailed.xml"));
        unlinkedDocument.Links = null; unlinkedDocument.RegionTypes = null; unlinkedDocument.RegionEconomy = null;
        unlinkedDocument.RegionGeography = null; unlinkedDocument.LinkGeography = null;
        unlinkedDocument.LinkAttributes = null; unlinkedDocument.RegionPresentation = null;
        unlinkedDocument.Save(Path.Combine(root, "unlinked.document.json"));
        string unlinkedDefinition = Path.Combine(root, "unlinked.xml");
        File.WriteAllText(unlinkedDefinition, "<map document=\"unlinked.document.json\" scene-scale=\"8\" />");
        using (var sceneMap = new SceneMap("maps/d-day-detailed.xml", false))
        {
            Check(sceneMap.Geometry.Regions.Length == 1195 && !sceneMap.Document.RepeatX, "conquest11 imports the exported finite map");
            Check(sceneMap.Scale == 8, "explicit map-to-scene unit conversion");
            Check(sceneMap.Geometry.Regions.All(region => {
                var anchor = sceneMap.Anchor(region.Index);
                return sceneMap.HitTest(anchor.X, anchor.Y) == region.Index;
            }), "all imported region anchors pick the same scene region");
            var scenario = new TiXmlDocument(GetPath("conquest_11.xml")); scenario.LoadFile();
            Check(scenario.RootElement().Attribute("map-wrap-x") == "false", "conquest11 disables horizontal looping");
        }
        var scene = new CScene();
        ecGraphics.Instance().screenW = 568; ecGraphics.Instance().screenH = 320;
        scene.Init(null, 1, MAP_RENDER_MODE.LAYERED, unlinkedDefinition, false);
        Check(scene.areaCount == 1195 && scene.areaMark.size[0] == 0 && scene.zoneImage.All(image => image == null),
            "scene skips old RAW and zone images");
        Check(scene.areaList.Any(area => area.info.sea) && scene.areaList.Any(area => !area.info.sea), "imported land/sea attributes reach game areas");
        Check(Enumerable.Range(0, scene.areaCount).All(id => scene.GetNumAdjacentAreas(id) == 0), "unconfigured links do not inherit map1 adjacency");
        var firstAnchor = scene.DocumentMap.Anchor(0);
        float screenX = (firstAnchor.X-scene.camera.centerPos[0])*scene.camera.scale + 284;
        float screenY = (firstAnchor.Y-scene.camera.centerPos[1])*scene.camera.scale + 160;
        Check(scene.ScreenToAreaID(screenX,screenY) == 0, "game screen picking uses the imported polygon transform");
        string mask = Path.Combine(root, "conquest-switches.bin");
        void WriteSwitches(int off) {
            using var writer = new BinaryWriter(File.Create(mask)); writer.Write(scene.areaCount);
            for (int i = 0; i < scene.areaCount; i++) writer.Write((byte)(i == off ? 0 : 1));
        }
        WriteSwitches(0); scene.LoadAreaEnable(mask, true);
        Check(!scene.GetArea(0).info.enable && scene.ScreenToAreaID(screenX,screenY) == 0xffff,
            "original conquest BIN switches disable imported area picking");
        WriteSwitches(1); scene.LoadAreaEnable(mask, true);
        Check(scene.GetArea(0).info.enable && !scene.GetArea(1).info.enable && scene.ScreenToAreaID(screenX,screenY) == 0,
            "same map supports different switch configurations");
        File.WriteAllBytes(mask, new byte[4]);
        bool badMask = false;
        try { scene.LoadAreaEnable(mask, true); } catch (InvalidDataException) { badMask = true; }
        Check(badMask, "switch BIN from a different map is rejected");
        var selectedArea = scene.GetArea(0);
        var testCountry = new CCountry { id = "test", r = 31, g = 117, b = 203, a = 90 };
        var sprite = new ecImage();
        selectedArea.country = testCountry; scene.areaSelected = selectedArea;
        bool originalSea = selectedArea.info.sea;
        selectedArea.info.enable = false;
        foreach (bool sea in new[] { false, true })
        {
            selectedArea.info.sea = sea;
            Check(CScene.PreviewZoneColor(selectedArea) == 0xFFFFFFFFu,
                "disabled legacy preview draws the unmodified zone texture");
            var disabledColor = scene.DocumentMap.BaseRegionColor(scene, 0, false, testCountry);
            Check(disabledColor == Color.Transparent,
                "disabled document region leaves its original surface art free of flat or ownership tints");
            Check(scene.DocumentMap.AreaOverlays(scene, false, testCountry).All(item => item.AreaId != 0),
                "disabled region cannot receive selection or owner highlights");
        }
        selectedArea.info.enable = true;
        Check(CScene.PreviewZoneColor(selectedArea) == null, "enabled legacy sea exposes the base map");
        selectedArea.info.sea = false;
        Check(CScene.PreviewZoneColor(selectedArea) == testCountry.ColorRGBA,
            "enabled legacy land uses its owner's tint");
        selectedArea.country = null;
        Check(CScene.PreviewZoneColor(selectedArea) == null, "enabled unowned land exposes the base map");
        selectedArea.info.sea = originalSea;
        selectedArea.country = testCountry;
        foreach (float alpha in new[] { .5f, .65f, .8f }) {
            scene.flashTimer = alpha;
            sprite.SetColor(testCountry.ColorRGBA); sprite.SetAlpha(alpha);
            Check(CScene.SelectedAreaColor(selectedArea, alpha) == sprite.GetColor(),
                $"selected polygon color matches original sprite color at flash {alpha}");
            var overlay = scene.DocumentMap.AreaOverlays(scene, false, null).Single(item => item.AreaId == 0);
            Check(overlay.Color.PackedValue == sprite.GetColor() && !overlay.AfterFill &&
                scene.DocumentMap.BaseRegionColor(scene, 0, false, null).A == 0,
                "selected region uses original tint once without a second ownership fill");
        }
        selectedArea.country = null; sprite.SetColor(0x80ff0000u); sprite.SetAlpha(scene.flashTimer);
        Check(scene.DocumentMap.AreaOverlays(scene, false, null).Single().Color.PackedValue == sprite.GetColor(),
            "unowned selection uses the original neutral color");
        scene.fightFlashAreaId[0] = 2;
        sprite.SetColor(0xff8080ffu); sprite.SetAlpha(scene.flashTimer);
        Check(scene.DocumentMap.AreaOverlays(scene, false, null).Single(item => item.AreaId == 2).Color.PackedValue == sprite.GetColor(),
            "combat flash uses the original sprite color and alpha");
        Check(scene.DocumentMap.AreaOverlays(scene, true, null).Count == 0, "skip mode suppresses selection and combat flashes");
        scene.fightFlashAreaId[0] = -1; scene.areaSelected = null;
        selectedArea.country = testCountry; scene.documentHighlightCountryId = "test";
        Check(scene.DocumentMap.AreaOverlays(scene, false, null).Single().AfterFill,
            "country picker preserves the original country highlight overlay order");
        scene.documentHighlightCountryId = null; selectedArea.country = null;
        var camera = scene.camera;
        camera.SetPosAndScale(-100000, 100000, .0001f);
        Check(Math.Abs(camera.scale-camera.MinimumScale)<.0001f &&
            Math.Abs(camera.centerPos[0]-scene.size[0]/2)<.01f && Math.Abs(camera.centerPos[1]-scene.size[1]/2)<.01f,
            "minimum zoom stops at the fitted centered overview");
        camera.Move(10000,-10000,true);
        Check(Math.Abs(camera.centerPos[0]-scene.size[0]/2)<.01f && Math.Abs(camera.centerPos[1]-scene.size[1]/2)<.01f,
            "whole-map overview cannot drift into empty margins");
        foreach (float zoom in new[] { camera.MinimumScale, .5f, 1f }) {
            camera.SetPosAndScale(0, 0, zoom);
            float left = 284 - camera.centerPos[0] * camera.scale;
            float top = 160 - camera.centerPos[1] * camera.scale;
            Check(left >= camera.viewPadding[0] - .01f && top >= camera.viewPadding[1] - .01f,
                $"top/left map edges remain inside the sand-table margin at zoom {zoom:0.###}");
            camera.SetPosAndScale(scene.size[0], scene.size[1], zoom);
            float right = 284 + (scene.size[0]-camera.centerPos[0])*camera.scale;
            float bottom = 160 + (scene.size[1]-camera.centerPos[1])*camera.scale;
            Check(right <= 568-camera.viewPadding[2]+.01f && bottom <= 320-camera.viewPadding[3]+.01f,
                $"bottom/right map edges remain inside the sand-table margin at zoom {zoom:0.###}");
        }
        // An asymmetric right inset must reserve real screen space at overview and while panning.
        camera.SetViewPadding(12,20,174,34);
        foreach(float zoom in new[]{camera.MinimumScale,1f}){
            camera.SetPosAndScale(float.MaxValue,scene.size[1]/2,zoom);
            float right=camera.screenHalfSize[0]+(scene.size[0]-camera.centerPos[0])*camera.scale;
            Check(right<=camera.screenHalfSize[0]*2-174+.01f,
                $"rightmost territories remain outside the editor army sidebar at zoom {zoom:0.###}");
        }
        scene.Release();
        Check(scene.DocumentMap == null && scene.areaCount == 0, "scene releases imported map resources");
        MapLinksSelfTest.Run(root, Check);
        Console.WriteLine($"Map runtime: {checks} checks passed. Fixture: {mapPath}");
        if (output == null) Directory.Delete(root, true);
    }
}
