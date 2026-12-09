using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SkiaSharp;

namespace WC2.MapRuntime;

/// <summary>One shared, demand-built glyph atlas; repeated names reuse the same characters.</summary>
public sealed class MapFontAtlas : IDisposable
{
    public const float FontPixels = 72;
    public readonly record struct Glyph(int Page, Rectangle Source, Vector2 Offset, float Advance);
    public sealed class Data : IDisposable
    {
        public List<SKBitmap> Pages { get; } = new();
        public Dictionary<(string Character,bool Italic),Glyph> Glyphs { get; } = new();
        public void Dispose(){foreach(var page in Pages)page.Dispose();}
    }
    public static Data Build(IEnumerable<string> names)
        => Build(names.Select(name=>(name,false)));
    public static Data Build(IEnumerable<(string Text,bool Italic)> names)
    {
        var data=new Data();int x=0,y=0,row=0;
        void Page(){data.Pages.Add(new SKBitmap(512,512,SKColorType.Rgba8888,SKAlphaType.Premul));data.Pages[^1].Erase(SKColors.Transparent);x=y=row=0;}
        foreach(var (character,italic) in names.SelectMany(n=>n.Text.EnumerateRunes().Select(r=>(r.ToString(),n.Italic))).Distinct()){
            if(data.Pages.Count==0)Page();
            bool cjk=char.ConvertToUtf32(character,0)>=0x2e80;
            string stem=cjk?"map-cjk":"map-latin",packaged=Path.Combine(AssetsRoot,"fonts",stem+(italic?"-italic":"")+".ttf");
            if(!File.Exists(packaged))packaged=Path.Combine(AssetsRoot,"fonts",stem+".ttf");
            using var face=File.Exists(packaged)?SKTypeface.FromFile(packaged):SKFontManager.Default.MatchFamily(cjk?"KaiTi":"Times New Roman",italic?SKFontStyle.Italic:SKFontStyle.Normal)??SKTypeface.Default;
            using var font=new SKFont(face,FontPixels);
            if(italic&&face.FontSlant==SKFontStyleSlant.Upright)font.SkewX=-.2f;
            var bounds=new SKRect();float advance=font.MeasureText(character,out bounds);
            const int pad=4;int w=Math.Max(1,(int)MathF.Ceiling(bounds.Width)+pad*2),h=Math.Max(1,(int)MathF.Ceiling(bounds.Height)+pad*2);
            if(x+w>512){x=0;y+=row;row=0;}if(y+h>512)Page();
            using var canvas=new SKCanvas(data.Pages[^1]);using var paint=new SKPaint{IsAntialias=true,Color=new SKColor(247,240,215,230),Style=SKPaintStyle.Stroke,StrokeWidth=3,StrokeJoin=SKStrokeJoin.Round};
            canvas.DrawText(character,x+pad-bounds.Left,y+pad-bounds.Top,font,paint);
            paint.Style=SKPaintStyle.Fill;paint.Color=new SKColor(48,43,33);canvas.DrawText(character,x+pad-bounds.Left,y+pad-bounds.Top,font,paint);
            data.Glyphs[(character,italic)]=new(data.Pages.Count-1,new(x,y,w,h),new(bounds.Left-pad,bounds.Top-pad),advance);
            x+=w;row=Math.Max(row,h);
        }
        return data;
    }
    private readonly Texture2D[] pages;
    private readonly Dictionary<(string Character,bool Italic),Glyph> glyphs;
    public int PageCount=>pages.Length;
    public int GlyphCount=>glyphs.Count;
    public MapFontAtlas(GraphicsDevice device,IEnumerable<string> names)
        : this(device,names.Select(name=>(name,false))) { }
    public MapFontAtlas(GraphicsDevice device,IEnumerable<(string Text,bool Italic)> names)
    {
        using var data=Build(names);glyphs=data.Glyphs;
        pages=data.Pages.Select(bitmap=>{using var image=SKImage.FromBitmap(bitmap);using var png=image.Encode(SKEncodedImageFormat.Png,100);using var stream=png.AsStream();return Texture2D.FromStream(device,stream);}).ToArray();
    }
    public float Width(string text,bool italic=false)=>text.EnumerateRunes().Sum(r=>glyphs[(r.ToString(),italic)].Advance);
    public MapBounds Bounds(string text, bool italic = false) => Measure(glyphs, text, italic);
    public static MapBounds Measure(IReadOnlyDictionary<(string Character, bool Italic), Glyph> glyphs, string text, bool italic = false)
    {
        float cursor = 0, left = float.PositiveInfinity, top = float.PositiveInfinity;
        float right = float.NegativeInfinity, bottom = float.NegativeInfinity;
        foreach (var rune in text.EnumerateRunes())
        {
            var glyph = glyphs[(rune.ToString(), italic)];
            left = Math.Min(left, cursor + glyph.Offset.X); top = Math.Min(top, glyph.Offset.Y);
            right = Math.Max(right, cursor + glyph.Offset.X + glyph.Source.Width);
            bottom = Math.Max(bottom, glyph.Offset.Y + glyph.Source.Height); cursor += glyph.Advance;
        }
        return float.IsFinite(left) ? new(left, top, right - left, bottom - top) : default;
    }
    public void Draw(SpriteBatch sprites,string text,Vector2 baseline,float scale,bool italic=false)
    {
        foreach(var rune in text.EnumerateRunes()){
            var glyph=glyphs[(rune.ToString(),italic)];
            sprites.Draw(pages[glyph.Page],baseline+glyph.Offset*scale,glyph.Source,Color.White,0,Vector2.Zero,scale,SpriteEffects.None,0);
            baseline.X+=glyph.Advance*scale;
        }
    }
    public void Dispose(){foreach(var page in pages)page.Dispose();}
}
