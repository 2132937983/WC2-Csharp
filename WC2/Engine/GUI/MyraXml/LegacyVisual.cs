using Microsoft.Xna.Framework;
using Myra.Graphics2D;
using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

internal static class LegacyVisual
{
    internal static void Draw(Widget widget, RenderContext context, Action<GUIRect, float> draw)
    {
        var g = ecGraphics.Instance(); var clip = g.screenClip; var deviceClip = g.device.ScissorRectangle;
        context.End();
        try
        {
            var origin = context.ToGlobal(Vector2.Zero);
            g.WindowToLogical(origin.X, origin.Y, out float x, out float y);
            g.screenClip = Rectangle.Intersect(clip, context.Scissor);
            if (g.screenClip.Width > 0 && g.screenClip.Height > 0)
            {
                draw(new GUIRect(x, y, widget.Bounds.Width, widget.Bounds.Height), context.Opacity);
                g.Flush();
            }
        }
        finally { g.screenClip = clip; g.device.ScissorRectangle = deviceClip; context.Begin(); }
    }
}

/// <summary>Original atlas decoration placed by native XML; never a hit target.</summary>
public sealed class LegacySprite : Widget
{
    public string Source { get; set; }
    private ecImage image;
    public override bool InputFallsThrough(Point point) => true;
    public override void InternalRender(RenderContext context)
    {
        if (image == null && GUIElement.s_TextureRes.GetImage(Source) is { } attr) image = new ecImage(attr);
        if (image != null) LegacyVisual.Draw(this, context, (rect, opacity) => {
            image.SetColor(((uint)(opacity * 255) << 24) | 0x00ffffffu, -1); image.Render(rect.x, rect.y);
        });
    }
}

/// <summary>Preserve the game's bitmap font and localized caption rendering.</summary>
public sealed class LegacyCaption : Widget
{
    private string value;
    public string Text { get => value; set { if (this.value == value) return; this.value = value; InvalidateMeasure(); } }
    public bool Wrap { get; set; }
    public bool Centered {get;set;}
    public Color TextColor { get; set; } = new(51, 49, 62);
    public float FontSize { get; set; }
    private float FontScale => FontSize>0&&text.font?.fontHeight>0?FontSize/text.font.fontHeight:1;
    private readonly ecText text = new();
    private string displayed;
    internal GUIRect LastInkBounds {get;private set;}
    private void Prepare(int width)
    {
        if (text.font == null) text.Init(g_FontHt);
        string content = Wrap && width > 0 ? ecText.WrapText(g_FontHt, Text ?? "", width/FontScale) : Text ?? "";
        if (displayed != content) { text.SetText(content); displayed = content; }
    }
    protected override Point InternalMeasure(Point availableSize)
    {
        Prepare(availableSize.X);
        if (FontSize>0) {
            var ink = text.GetInkBounds();
            return new Point((int)Math.Ceiling(Math.Max(ink.w,text.GetStringWidth(0,true))*FontScale), (int)Math.Ceiling(ink.h*FontScale));
        }
        return new Point((int)Math.Ceiling(text.GetStringWidth(0, true)), (int)Math.Ceiling(text.GetHeight()));
    }
    public override bool InputFallsThrough(Point point) => true;
    public override void InternalRender(RenderContext context)
    {
        Prepare(Bounds.Width);
        LegacyVisual.Draw(this, context, (rect, opacity) => {
            float x=rect.x,y=rect.y,scale=FontScale;var ink=text.GetInkBounds();
            // Myra positions this text widget inside its padded parent. The
            // bitmap font's bearing is normalized here; backgrounds belong to
            // the parent and are drawn by Myra's normal background mechanism.
            if(FontSize>0){x-=ink.x*scale;y-=ink.y*scale;}
            if(Centered)x+=(rect.w-ink.w*scale)/2;
            x=MathF.Round(x);y=MathF.Round(y);
            LastInkBounds=new GUIRect(x+ink.x*scale,y+ink.y*scale,ink.w*scale,ink.h*scale);
            var color = TextColor;
            for (var p = Parent; p != null; p = p.Parent)
                if (p is Myra.Graphics2D.UI.Button button && button.IsPressed) { color *= 210 / 255f; break; }
            text.SetColor(color.PackedValue); text.SetAlpha(opacity);
            ecTextDrawScaled(text,x,y,TextAlign.LEFT_ALIGNED,scale);
        });
    }
}
