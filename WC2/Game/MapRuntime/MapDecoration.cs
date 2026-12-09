using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SkiaSharp;

namespace WC2.MapRuntime;

/// <summary>Cached map labels and display-only river strokes. No connectivity inference.</summary>
public sealed class MapDecoration : IDisposable
{
    public readonly record struct RiverSegment(Vector2 First, Vector2 Second, float WidthScale);
    public static RiverSegment[] RiverSegments(MapGeometry geometry, MapAttributes attributes)
    {
        var riverPairs = attributes.Edges.Where(e=>e.River).ToDictionary(e=>(Math.Min(e.First,e.Second),Math.Max(e.First,e.Second)),e=>e.RiverWidthScale);
        if (riverPairs.Count == 0) return [];
        // Match final contour segments only to locate a stroke for an ALREADY
        // authored link. This map is never used for picking or game adjacency.
        var segments = new Dictionary<(long,long,long,long), (int Owner, Vector2 A, Vector2 B)>();
        var result = new List<RiverSegment>();
        static (long,long) Point(Vector2 p) => ((long)Math.Round(p.X*100000), (long)Math.Round(p.Y*100000));
        foreach (var region in geometry.Regions) foreach (var polygon in region.Polygons) foreach (var ring in polygon)
            for (int i=0;i<ring.Length;i++) {
                var a=ring[i]; var b=ring[(i+1)%ring.Length]; var ka=Point(a); var kb=Point(b);
                if (ka==kb) continue;
                var key=ka.CompareTo(kb)<0?(ka.Item1,ka.Item2,kb.Item1,kb.Item2):(kb.Item1,kb.Item2,ka.Item1,ka.Item2);
                if (segments.TryGetValue(key,out var prior)) {
                    var pair=(Math.Min(prior.Owner,region.Index),Math.Max(prior.Owner,region.Index));
                    if (riverPairs.TryGetValue(pair,out float width))result.Add(new(a,b,width));
                } else segments[key]=(region.Index,a,b);
            }
        return result.ToArray();
    }
    private sealed record Annotation(int Id, Vector2 Marker, Vector2 Label, float Span, string Name, string Type,
        bool Italic, MapBounds Ink = default, float WorldScale = 0);
    private readonly List<Annotation> labels = new();
    private readonly MapFontAtlas atlas;
    private readonly Texture2D markers;
    private readonly MapRiverStroke riverStroke;
    private readonly DynamicVertexBuffer riverVertices;
    private Matrix riverTransform;
    private float riverPixels = -1;
    private readonly RiverSegment[] rivers;
    public MapDecoration(GraphicsDevice device, MapGeometry geometry, MapMesh mesh, MapAttributes attributes, MapPresentation presentation)
    {
        rivers=RiverSegments(geometry,attributes);
        riverStroke = new(rivers);
        if (riverStroke.Vertices.Length > 0)
            riverVertices = new(device, typeof(VertexPositionColor), riverStroke.Vertices.Length, BufferUsage.WriteOnly);
        foreach (var region in geometry.Regions) {
            string name=attributes.Names[region.Index],type=attributes.Types[region.Index]; if(string.IsNullOrEmpty(name)&&type=="normal")continue;
            var points=presentation.Regions[region.Index];
            labels.Add(new(region.Index,points.Marker,points.Label,presentation.Spans[region.Index],name,type,attributes.NameItalic[region.Index]));
        }
        atlas = new(device,labels.Select(l=>(l.Name,l.Italic)));
        for (int i = 0; i < labels.Count; i++) {
            var label = labels[i]; var ink = atlas.Bounds(label.Name, label.Italic);
            labels[i] = label with { Ink = ink,
                WorldScale = MapLabelLayout.FitScale(geometry.Regions[label.Id], label.Label, label.Span, ink) };
        }
        if(labels.Any(l=>l.Type is "large city" or "normal city" or "capital"))markers=CreateMarkers(device);
        Log($"Map decoration: {labels.Count(l=>l.Name.Length>0)} names, {atlas.GlyphCount} shared glyphs / {atlas.PageCount} atlas pages, {labels.Count(l=>l.Type is "large city" or "normal city" or "capital")} city markers, {rivers.Length} river contour segments");
    }
    private static Texture2D CreateMarkers(GraphicsDevice device)
    {
        using var bitmap=MarkerAtlas();
        using var image=SKImage.FromBitmap(bitmap);using var png=image.Encode(SKEncodedImageFormat.Png,100);using var stream=png.AsStream();return Texture2D.FromStream(device,stream);
    }
    public static SKBitmap MarkerAtlas()
    {
        var bitmap=new SKBitmap(144,48,SKColorType.Rgba8888,SKAlphaType.Premul);
        using var canvas=new SKCanvas(bitmap);canvas.Clear(SKColors.Transparent);
        foreach(var (name,index) in new[]{("large-city",0),("normal-city",1),("capital",2)}){
            string file=Path.Combine(AssetsRoot,"map-icons",name+".png");
            using var source=SKBitmap.Decode(file)??throw new InvalidDataException("Missing map marker: "+file);
            canvas.DrawBitmap(source,new SKRect(index*48,0,(index+1)*48,48));
        }
        return bitmap;
    }
    public void DrawRivers(GraphicsDevice device, BasicEffect effect, Matrix transform, float pixelsPerUnit)
    {
        if (riverVertices == null) return;
        if (transform != riverTransform || pixelsPerUnit != riverPixels) {
            riverStroke.Update(transform, pixelsPerUnit); riverTransform = transform; riverPixels = pixelsPerUnit;
            if (riverStroke.VertexCount > 0) riverVertices.SetData(riverStroke.Vertices, 0, riverStroke.VertexCount, SetDataOptions.Discard);
        }
        if (riverStroke.VertexCount == 0) return;
        device.SetVertexBuffer(riverVertices);
        effect.World = Matrix.Identity; effect.View = Matrix.Identity;
        effect.VertexColorEnabled = true; effect.DiffuseColor = Vector3.One; effect.Alpha = 1;
        foreach (var pass in effect.CurrentTechnique.Passes) {
            pass.Apply(); device.DrawPrimitives(PrimitiveType.TriangleList, 0, riverStroke.VertexCount / 3);
        }
    }
    public void DrawAnnotations(SpriteBatch sprites,Matrix transform,float pixelsPerUnit,Rectangle clip,MapGeometry geometry,MapBounds view,Func<int,bool> enabled,bool drawMarkers=true,bool drawNames=true)
    {
        var occupied=new List<Rectangle>();
        foreach(var label in labels){
            if(!enabled(label.Id)||!geometry.Regions[label.Id].Bounds.Intersects(view))continue;
            var point=Vector2.Transform(label.Marker,transform);
            float markerSize=Math.Clamp(label.Span*pixelsPerUnit*.24f,16,128);
            int icon=label.Type switch{"large city"=>0,"normal city"=>1,"capital"=>2,_=>-1};
            if(drawMarkers&&icon>=0&&markers!=null)sprites.Draw(markers,point,new Rectangle(icon*48,0,48,48),Color.White,0,new Vector2(24,24),markerSize/48,SpriteEffects.None,0);
            if(!drawNames||label.Name.Length==0)continue;
            float scale = Math.Min(label.WorldScale * pixelsPerUnit, 128 * .765f / MapFontAtlas.FontPixels);
            // Never inflate labels to a pixel-size floor on a detailed map.
            // Tiny text returns naturally when the map is zoomed in.
            if (scale * MapFontAtlas.FontPixels < 4) continue;
            var baseline=Vector2.Transform(label.Label,transform);
            var box = new Rectangle((int)MathF.Floor(baseline.X + label.Ink.X * scale) - 1,
                (int)MathF.Floor(baseline.Y + label.Ink.Y * scale) - 1,
                (int)MathF.Ceiling(label.Ink.Width * scale) + 2, (int)MathF.Ceiling(label.Ink.Height * scale) + 2);
            if(!clip.Intersects(box)||occupied.Any(r=>r.Intersects(box)))continue;
            occupied.Add(box);atlas.Draw(sprites,label.Name,baseline,scale,label.Italic);
        }
    }
    public void Dispose(){atlas.Dispose();markers?.Dispose();riverVertices?.Dispose();}
}
