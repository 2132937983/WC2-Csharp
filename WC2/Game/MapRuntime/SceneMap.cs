using System.Globalization;
using System.Xml.Linq;
using Microsoft.Xna.Framework;

namespace WC2.MapRuntime;

/// <summary>Explicit map-local to legacy scene-unit adapter, without legacy area files.</summary>
public sealed class SceneMap : IDisposable
{
    public MapDocument Document { get; }
    public MapGeometry Geometry { get; }
    public MapMesh Mesh { get; }
    public MapLinks Links { get; }
    public MapAttributes Attributes { get; }
    public MapPresentation Presentation { get; }
    public float Scale { get; }
    private readonly float[] flagWidths;
    public float FlagWidth(int id) => flagWidths[id];
    private MapRenderer renderer;
    private readonly List<MapOverlay> overlays = new();
    public SceneMap(string definition, bool repeatX)
    {
        string path = GetPath(definition, null), documentPath = path;
        MapResource linkOverride = null;
        Scale = 1;
        if (Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = System.Xml.XmlReader.Create(path, new() { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
            var map = XDocument.Load(reader).Root;
            if (map?.Name == "map") {
                string resource = (string)map.Attribute("document") ?? throw new InvalidDataException("Map document reference missing");
                documentPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, resource));
            } else if (map?.Name != "board-package") throw new InvalidDataException("Invalid map definition");
            if (map.Attribute("scene-scale") is { } scale) Scale = float.Parse(scale.Value, CultureInfo.InvariantCulture);
            if (map.Name == "map" && map.Attribute("links") is { } links)
                linkOverride = new() { Uri = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, links.Value)),
                    Sha256 = (string)map.Attribute("links-sha256") ?? "" };
        }
        if (!float.IsFinite(Scale) || Scale <= 0 || Scale > 10000) throw new InvalidDataException("Invalid map scene scale");
        Document = MapDocument.Load(documentPath); Document.RepeatX = repeatX;
        Geometry = new(Document); Mesh = new(Geometry);
        Presentation=new(Geometry,Mesh);
        flagWidths=new float[Geometry.Regions.Length];
        for(int id=0;id<flagWidths.Length;id++){
            double area=0;var range=Mesh.Areas[id];
            for(int i=range.FirstIndex;i<range.FirstIndex+range.IndexCount;i+=3){
                var a=Mesh.Vertices[Mesh.FillIndices[i]].Position;var b=Mesh.Vertices[Mesh.FillIndices[i+1]].Position;var c=Mesh.Vertices[Mesh.FillIndices[i+2]].Position;
                area+=Math.Abs((double)(b.X-a.X)*(c.Y-a.Y)-(double)(b.Y-a.Y)*(c.X-a.X))/2;
            }
            flagWidths[id]=(float)Math.Sqrt(area)*Scale*.34f*.85f;
        }
        if ((linkOverride ?? Document.Links) is { } linkResource) Links = new(Geometry, linkResource);
        Attributes = new(Geometry, Links);
    }
    public static bool IsDocumentMap(string definition)
    {
        if (Path.GetExtension(definition).Equals(".json", StringComparison.OrdinalIgnoreCase)) return true;
        using var reader = System.Xml.XmlReader.Create(GetPath(definition, null), new() { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
        var root = XDocument.Load(reader).Root;
        return root?.Name == "board-package" || root?.Name == "map" && root.Attribute("document") != null;
    }
    public int HitTest(float sceneX, float sceneY) => Geometry.HitTest(sceneX / Scale, sceneY / Scale) ?? 0xffff;
    public Vector2 Anchor(int id) => Presentation.Regions[id].Army*Scale;
    public Vector2 FlagPoint(int id) => Presentation.Regions[id].Flag*Scale;
    public Vector2 InstallationPoint(int id) => Presentation.Regions[id].Installation*Scale;
    public float RecruitIndicatorScale(int id, float spriteHeight)
    {
        var bounds = Geometry.Regions[id].Bounds;
        float extent = Math.Min(Presentation.Spans[id], Math.Min(bounds.Width, bounds.Height));
        return extent * Scale * .6f / Math.Max(1, spriteHeight);
    }
    public void PrepareRenderer()
    {
        var graphics = ecGraphics.Instance();
        if (graphics.device == null) return; // Headless map validation has no GPU.
        graphics.Flush();
        renderer ??= new(graphics.device, Geometry, Mesh, Attributes, Presentation);
    }
    public bool PrepareInitialView(CCamera camera)
    {
        PrepareRenderer();
        if (renderer == null) return true;
        var graphics = ecGraphics.Instance();
        float zoom = camera.scale;
        var view = new MapBounds((camera.centerPos[0] - camera.screenHalfSize[0] / zoom) / Scale,
            (camera.centerPos[1] - camera.screenHalfSize[1] / zoom) / Scale,
            graphics.screenW / zoom / Scale, graphics.screenH / zoom / Scale);
        return renderer.PrepareView(view, Scale * zoom * graphics.layoutToScreenMultiplier[0]);
    }
    public float IconWidth(int id) => Presentation.Spans[id]*Scale*.30f;
    public float UnitScale(int id) {
        var graphics=ecGraphics.Instance();
        float pixelScale=Math.Max(.001f,g_Scene.camera.scale*graphics.layoutToScreenMultiplier[0]);
        return Math.Max(Presentation.Spans[id]*Scale*.60f,18/pixelScale)/64;
    }
    public Color BaseRegionColor(CScene scene, int id, bool skip, CCountry currentCountry)
    {
        var area = scene.areaList[id];
        // The renderer supplies the original textured surface for disabled areas.
        // Do not replace that material with a flat gray or an ownership tint.
        if (!area.info.enable)
            return Color.Transparent;
        if (!skip && area == scene.areaSelected) return Color.Transparent;
        if (area.country != null) {
            if (scene.documentHighlightCountryId == null) {
                if (scene.newRoundFlashing && area.country == currentCountry) return Color.Transparent;
                if (area.info.sea) return Color.Transparent;
            }
            return new Color { PackedValue = area.country.ColorRGBA };
        }
        return MapMesh.RegionColor(Document, Geometry.Regions[id]);
    }
    public IReadOnlyList<MapOverlay> AreaOverlays(CScene scene, bool skip, CCountry currentCountry)
    {
        overlays.Clear();
        if (!skip) {
            if (scene.areaSelected is { } selected && selected.info.enable)
                overlays.Add(new(selected.id, new Color { PackedValue = CScene.SelectedAreaColor(selected, scene.flashTimer) }));
            foreach (int id in scene.fightFlashAreaId)
                if (id >= 0 && id < scene.areaCount && scene.areaList[id].info.enable)
                    overlays.Add(new(id, new Color { PackedValue = CScene.FlashAreaColor(0xff8080ffu, scene.flashTimer) }));
        }
        foreach (var area in scene.areaList) {
            if (!area.info.enable || area.country == null) continue;
            if (area.country.id == scene.documentHighlightCountryId)
                overlays.Add(new(area.id, new Color { PackedValue = CScene.FlashAreaColor(area.country.ColorRGBA, scene.flashTimer) }, true));
            else if (scene.documentHighlightCountryId == null && scene.newRoundFlashing &&
                area.country == currentCountry && (skip || area != scene.areaSelected))
                overlays.Add(new(area.id, new Color { PackedValue = CScene.FlashAreaColor(area.country.ColorRGBA, scene.flashTimer) }));
        }
        return overlays;
    }
    public void Render(CScene scene)
    {
        var graphics = ecGraphics.Instance(); if (graphics.device == null) return;
        graphics.GetViewPoint(out float x, out float y, out float zoom);
        if (!Document.RepeatX)
        {
            // A screen-sized rim stays legible when zooming. Its margin is
            // outside the actual map, so it never changes picking or area IDs.
            float rim = 18 / zoom, lip = 2 / zoom;
            float width = (float)Document.Crop.Width * Scale, height = (float)Document.Crop.Height * Scale;
            graphics.RenderRect(x, y, graphics.screenW / zoom, graphics.screenH / zoom, new Color(42, 38, 32).PackedValue);
            graphics.RenderRect(-rim, -rim, width + rim * 2, height + rim * 2, new Color(101, 77, 51).PackedValue);
            graphics.RenderRect(-rim, -rim, width + rim * 2, lip, new Color(171, 141, 98).PackedValue);
            graphics.RenderRect(-rim, -rim, lip, height + rim * 2, new Color(155, 123, 82).PackedValue);
            graphics.RenderRect(width + rim - lip, -rim, lip, height + rim * 2, new Color(55, 42, 29).PackedValue);
            graphics.RenderRect(-rim, height + rim - lip, width + rim * 2, lip, new Color(55, 42, 29).PackedValue);
            for (int grain = 1; grain <= 3; grain++) {
                float inset = rim * grain / 4;
                graphics.RenderRect(-rim, -inset, width + rim * 2, .5f / zoom, new Color(118, 91, 59).PackedValue);
                graphics.RenderRect(-rim, height + inset, width + rim * 2, .5f / zoom, new Color(118, 91, 59).PackedValue);
            }
            graphics.RenderRect(-lip, -lip, width + lip * 2, height + lip * 2, new Color(36, 32, 25).PackedValue);
        }
        graphics.Flush(); renderer ??= new(graphics.device, Geometry, Mesh, Attributes, Presentation);
        var transform = Matrix.CreateScale(Scale, Scale, 1) * Matrix.CreateTranslation(-x, -y, 0) *
            Matrix.CreateScale(zoom * graphics.layoutToScreenMultiplier[0], zoom * graphics.layoutToScreenMultiplier[1], 1) *
            Matrix.CreateTranslation(graphics.offsetX, graphics.offsetY, 0);
        var view = new MapBounds(x / Scale, y / Scale, graphics.screenW / zoom / Scale, graphics.screenH / zoom / Scale);
        bool skip = g_GameManager.SkipMode;
        var current = scene.newRoundFlashing ? g_GameManager.GetCurCountry() : null;
        renderer.Draw(transform, view, Scale * zoom * graphics.layoutToScreenMultiplier[0], graphics.screenClip,
            id => BaseRegionColor(scene, id, skip, current), AreaOverlays(scene, skip, current),
            !skip && scene.areaSelected?.info.enable == true ? scene.areaSelected.id : -1,id=>scene.areaList[id].info.enable,!scene.documentDeferAnnotations,
            id => scene.areaList[id].info.sea);
    }
    public void RenderAnnotations(CScene scene, bool markers = true, bool names = true)
    {
        if(renderer==null)return;var graphics=ecGraphics.Instance();graphics.Flush();
        graphics.GetViewPoint(out float x,out float y,out float zoom);
        var transform=Matrix.CreateScale(Scale,Scale,1)*Matrix.CreateTranslation(-x,-y,0)*
            Matrix.CreateScale(zoom*graphics.layoutToScreenMultiplier[0],zoom*graphics.layoutToScreenMultiplier[1],1)*Matrix.CreateTranslation(graphics.offsetX,graphics.offsetY,0);
        var view=new MapBounds(x/Scale,y/Scale,graphics.screenW/zoom/Scale,graphics.screenH/zoom/Scale);
        renderer.DrawAnnotations(transform,view,Scale*zoom*graphics.layoutToScreenMultiplier[0],graphics.screenClip,id=>scene.areaList[id].info.enable,markers,names);
    }
    public void Dispose() { renderer?.Dispose(); renderer = null; }
}
