namespace WC2;

/// <summary>"Loading..." hint drawn above the fade while a state switch is in progress (GUILoading.cpp).</summary>
public sealed class GUILoading : GUIElement
{
    public ecTexture textureLoading;
    public ecImage imageLoading;
    private ecTexture textureTitle;
    private ecImage imageTitle;
    private readonly ecText tip = new();
    private readonly ecText message = new();
    public bool Standalone { get; set; }
    public void SetMessage(string value) { message.Init(g_FontHt); message.SetText(value); }

    public GUILoading() { }

    /// <summary>Releases the image and the standalone texture of the hint.</summary>
    public override void Dispose()
    {
        if (IsDisposed) return;
        imageLoading = null;
        imageTitle = null;
        if (textureTitle != null) { ecGraphics.Instance().FreeTexture(textureTitle); textureTitle = null; }
        if (textureLoading != null)
        {
            ecGraphics.Instance().FreeTexture(textureLoading);
            textureLoading = null;
        }
        base.Dispose();
    }

    /// <summary>Loads the "loading" picture matching the screen layout and the language.</summary>
    public void Init(in GUIRect rectIn)
    {
        rect = rectIn;

        ecGraphics graphics = ecGraphics.Instance();
        bool wideLayout = graphics.widthMode == 3;
        string language = g_LocalizableStrings.GetString("language");
        bool chinese = language != null && language == "cn";

        if (wideLayout)
        {
            textureLoading = graphics.LoadTexture(chinese ? "loading_cn@2x.png" : "loading@2x.png");
            imageLoading = new ecImage(textureLoading, 0.0f, 0.0f, 156.0f, 22.0f);
        }
        else
        {
            textureLoading = graphics.LoadTexture(chinese ? "loading_cn.png" : "loading.png");
            imageLoading = new ecImage(textureLoading, 0.0f, 0.0f, 78.0f, 11.0f);
        }
        textureTitle = graphics.LoadTexture(wideLayout
            ? (chinese ? "loading_title_cn@2x.png" : "loading_title@2x.png")
            : (chinese ? "loading_title_cn.png" : "loading_title.png"));
        imageTitle = new ecImage(textureTitle, 0, 0, wideLayout ? 428 : 214, wideLayout ? 118 : 59);
        tip.Init(g_FontHt);
        tip.SetText(g_StringTable.GetString(Sprintf("tip %d", (int)(lrand48() % 11) + 1)));
    }

    /// <summary>Swallows the back key while shown; everything else goes to the base element.</summary>
    public override bool OnEvent(Event evt)
    {
        if (evt.type == Event.BACK_PRESSED && (flags & SHOWN) != 0) return true;
        return base.OnEvent(evt);
    }

    /// <summary>Lets the hint appear with the fade timer during the second half of the fade out.</summary>
    public override void OnRender()
    {
        float fadeTimer = GUIManager.Instance().fadeTimer;
        if (!Standalone && fadeTimer < 0.5f) return;
        if (imageLoading == null) return;

        uint intensity = Standalone ? 255 : (uint)(((fadeTimer - 0.5f) * 2.0f) * 255.0f);
        uint color = unchecked(0x01010101U * intensity);
        imageLoading.SetColor(color, -1);
        imageTitle?.SetColor(color, -1);
        tip.SetColor(color);

        ecGraphics graphics = ecGraphics.Instance();
        if (Standalone) graphics.RenderRect(0, 0, graphics.screenW, graphics.screenH, 0xff17120cu);
        imageTitle?.Render(0, 0);
        ecTextDrawScaled(tip, graphics.widthMode == 3 ? 50 : (graphics.screenW - 480) * .5f + 30,
            graphics.widthMode == 3 ? 370 : 150, 0, .65f);
        if (graphics.widthMode == 3)
            imageLoading.Render(850.0f, 730.0f);
        else
            imageLoading.Render(graphics.screenW - 86.0f, 300.0f);
        if (Standalone) {
            message.SetColor(0xffd9e6efu);
            message.DrawText(graphics.widthMode == 3 ? 50 : 30, graphics.screenH - (graphics.widthMode == 3 ? 65 : 36), 0);
        }
    }
}
