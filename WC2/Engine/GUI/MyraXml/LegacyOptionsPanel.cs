using Myra.Graphics2D;
using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>The original options board, with native XML children above it.</summary>
public sealed class LegacyOptionsPanel : Panel, IDisposable
{
    private ecTexture texture;
    private ecImage image;
    public string TextureFile { get; set; }
    public override void InternalRender(RenderContext context)
    {
        if (image == null) {
            texture = string.IsNullOrEmpty(TextureFile)
                ? ecGraphics.Instance().LoadWEBPTexture(ecGraphics.Instance().widthMode == 3
                    ? "options_board_sides@2x.webp" : "options_board_sides.webp")
                : ecGraphics.Instance().LoadTexture(TextureFile);
            if (texture != null) image = new ecImage(texture, 0, 0, texture.w, texture.h);
        }
        if (image != null) LegacyVisual.Draw(this, context, (rect, opacity) => {
            image.SetAlpha(opacity, -1); image.Render(rect.x, rect.y, rect.w, rect.h);
        });
        base.InternalRender(context);
    }
    public void Dispose()
    {
        ecGraphics.Instance().FreeTexture(texture); texture = null; image = null;
    }
}
