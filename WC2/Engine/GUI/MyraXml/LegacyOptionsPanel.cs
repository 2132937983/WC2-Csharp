using Myra.Graphics2D;
using Myra.Graphics2D.UI;
using Microsoft.Xna.Framework;

namespace WC2.MyraXml;

/// <summary>The original options board, with native XML children above it.</summary>
public sealed class LegacyOptionsPanel : Panel, IDisposable
{
    private ecTexture texture;
    private ecImage image;
    public string TextureFile { get; set; }
    public bool FullBleed {get;set;}
    public override void InternalRender(RenderContext context)
    {
        if (image == null) {
            texture = string.IsNullOrEmpty(TextureFile)
                ? ecGraphics.Instance().LoadWEBPTexture(ecGraphics.Instance().widthMode == 3
                    ? "options_board_sides@2x.webp" : "options_board_sides.webp")
                : ecGraphics.Instance().LoadTexture(TextureFile);
            if (texture != null) image = new ecImage(texture, 0, 0, texture.w, texture.h);
        }
        if(image!=null&&FullBleed)RenderDockBackground(context);
        else if (image != null) LegacyVisual.Draw(this, context, (rect, opacity) => {
            image.SetAlpha(opacity, -1); image.Render(rect.x, rect.y, rect.w, rect.h);
        });
        base.InternalRender(context);
    }
    /// <summary>Decorative dock background covers physical letterbox/cutout margins; children stay in the safe UI.</summary>
    private void RenderDockBackground(RenderContext context)
    {
        var graphics=ecGraphics.Instance();var clip=graphics.screenClip;var deviceClip=graphics.device.ScissorRectangle;
        context.End();
        try{
            var origin=context.ToGlobal(Vector2.Zero);
            graphics.WindowToLogical(0,origin.Y,out float left,out float top);
            graphics.WindowToLogical(graphics.layoutW,graphics.layoutH,out float right,out float bottom);
            graphics.screenClip=new Rectangle(0,Math.Max(0,(int)origin.Y),graphics.layoutW,Math.Max(0,graphics.layoutH-(int)origin.Y));
            float bleed=6*(graphics.widthMode==3?2:1);
            image.SetAlpha(context.Opacity,-1);image.Render(left-bleed,top,right-left+2*bleed,bottom-top+bleed);graphics.Flush();
        }finally{graphics.screenClip=clip;graphics.device.ScissorRectangle=deviceClip;context.Begin();}
    }
    public void Dispose()
    {
        ecGraphics.Instance().FreeTexture(texture); texture = null; image = null;
    }
}
