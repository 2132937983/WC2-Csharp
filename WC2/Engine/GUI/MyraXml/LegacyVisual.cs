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
    public string Text { get; set; }
    private readonly ecText text = new();
    private string displayed;
    public override bool InputFallsThrough(Point point) => true;
    public override void InternalRender(RenderContext context)
    {
        if (text.font == null) { text.Init(g_FontHt); text.SetColor(0xff33313eu); }
        if (displayed != Text) { text.SetText(Text); displayed = Text; }
        LegacyVisual.Draw(this, context, (rect, opacity) => text.DrawText(rect.x, rect.y, TextAlign.LEFT_ALIGNED));
    }
}
