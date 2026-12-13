using Myra.Graphics2D;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.Styles;

namespace WC2.MyraXml;

/// <summary>Native touch button with the original recessed options-track art
/// and game font. Shared by a dropdown's closed field and its choice rows.</summary>
public sealed class LegacyChoiceButton : Myra.Graphics2D.UI.Button, INativeControl
{
    public string Text { get; set; } = "";
    public string TrackImage { get; set; } = "options_slider_track.png";
    public float FontSize { get; set; } = 16;
    public bool ShowArrow { get; set; }
    public bool Selected { get; set; }
    private GUIButton identity;
    private GUIElement receiver;
    private ecImage track;
    private readonly ecText text = new();
    private bool cancelled;
    public GUIElement Identity => identity;
    public bool DragOutside => false;

    private static Stylesheet Skin()
    {
        var style = new Stylesheet();
        style.ButtonStyles[Stylesheet.DefaultStyleName] = new ButtonStyle();
        return style;
    }
    public LegacyChoiceButton() : base(Skin()) => Click += (_, _) =>
    {
        if (!cancelled) receiver?.OnEvent(Event.Button(identity));
    };
    public void Initialize(GUIElement receiver)
    {
        this.receiver = receiver;
        identity = new GUIButton(); identity.Init(null, null, new GUIRect(), null); identity.soundBtn = true;
        text.Init(g_FontHt);
    }
    public override void OnTouchDown() { cancelled = false; base.OnTouchDown(); }
    public override void OnTouchLeft() { if (IsPressed) cancelled = true; base.OnTouchLeft(); }
    public override void OnTouchUp()
    {
        bool saved = ReadOnly;
        if (cancelled) ReadOnly = true;
        try { base.OnTouchUp(); }
        finally { ReadOnly = saved; cancelled = false; IsPressed = false; }
    }
    public void CancelGesture() { cancelled = true; IsPressed = false; }
    public void SetInputEnabled(bool enabled) => ReadOnly = !enabled;
    public void ReleaseVisual() { identity?.Dispose(); identity = null; receiver = null; track = null; }
    public override void InternalRender(RenderContext context)
    {
        if (track == null && GUIElement.s_TextureRes.GetImage(TrackImage) is { } attr)
        { track = new ecImage(attr); track.SetHotSpot(0, 0); }
        LegacyVisual.Draw(this, context, (r, opacity) =>
        {
            var g = ecGraphics.Instance();
            g.RenderRect(r.x, r.y, r.w, r.h, 0xff32404c);
            g.RenderRect(r.x + 1, r.y + 1, r.w - 2, r.h - 2, IsPressed ? 0xff7692a3u : 0xffa6c7d6u);
            track?.SetAlpha(opacity * .3f, -1);
            track?.Render(r.x + 1, r.y + 1, r.w - 2, r.h - 2);
            text.SetText(Text);
            float scale = FontSize / Math.Max(1, text.font?.fontHeight ?? 16);
            var ink = text.GetInkBounds();
            float arrow = ShowArrow ? r.h * .75f : 0;
            scale = Math.Min(scale, (r.w - arrow - 12) / Math.Max(1, ink.w));
            text.SetColor(Selected ? 0xff315a31u : 0xff33313eu); text.SetAlpha(opacity * (IsPressed ? .75f : 1));
            ecTextDrawScaled(text, r.x + (r.w - arrow - ink.w * scale) * .5f - ink.x * scale,
                r.y + (r.h - ink.h * scale) * .5f - ink.y * scale, TextAlign.LEFT_ALIGNED, scale);
            if (ShowArrow)
                for (int i = 0; i < 4; i++)
                {
                    float step = Math.Max(1, r.h / 18);
                    g.RenderRect(r.x + r.w - r.h * .48f + i * step,
                        r.y + r.h * .43f + i * step, (7 - 2 * i) * step, step, 0xff33313e);
                }
        });
    }
}
