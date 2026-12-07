using Myra.Graphics2D;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.Styles;

namespace WC2.MyraXml;

public sealed class LegacyVolumeSlider : HorizontalSlider, INativeControl
{
    public int KnobWidth { get; set; } = 13;
    public int KnobHeight { get; set; } = 21;
    private GUIScrollBar skin;
    private GUIElement receiver;
    public GUIScrollBar Original => skin;
    public GUIElement Identity => skin;
    public bool DragOutside => true;
    private static Stylesheet Skin()
    {
        var result = new Stylesheet();
        result.HorizontalSliderStyles[Stylesheet.DefaultStyleName] = new SliderStyle { KnobStyle = new ImageButtonStyle() };
        return result;
    }
    public LegacyVolumeSlider() : base(Skin()) { Minimum = 0; Maximum = 100; WheelAdjustment = false; ValueChanged += (_, _) => SyncValue(); }
    public void Initialize(GUIElement receiver)
    {
        this.receiver = receiver;
        skin = new GUIScrollBar(); skin.Init(new GUIRect(0, 0, Width ?? 106, Height ?? 31), "slider.png", "slider.png", KnobWidth, KnobHeight, 0, 100, 1);
        ImageButton.Width = KnobWidth; ImageButton.Height = KnobHeight;
    }
    private void SyncValue()
    {
        if (skin == null) return;
        skin.xScroll = (skin.rect.w - KnobWidth) * Value / 100;
        skin.yScroll = (skin.rect.h - KnobHeight) * .5f;
        receiver?.OnEvent(Event.Gui(Event.Info.GUIInfo.SCROLL_BAR, skin, skin.GetScrollPos()));
    }
    public void CancelGesture() { ImageButton.IsPressed = false; IsPressed = false; if (skin != null) skin.touched = 0; }
    public void SetInputEnabled(bool enabled) => Enabled = enabled;
    public void ReleaseVisual() { skin?.Dispose(); skin = null; receiver = null; }
    public override void InternalRender(RenderContext context) => LegacyVisual.Draw(this, context, (rect, opacity) => {
        skin.rect = rect;
        skin.xScroll = (rect.w - KnobWidth) * Value / 100; skin.yScroll = (rect.h - KnobHeight) * .5f;
        skin.touched = ImageButton.IsPressed ? 1 : 0; skin.OnRender();
    });
}

public sealed class LegacyCheckBox : CheckButton, INativeControl
{
    public string CheckImage { get; set; } = "buttontext_ok.png";
    public float CheckX { get; set; } = -6;
    public float CheckY { get; set; } = -5;
    private GUIButtonEx skin;
    private GUIElement receiver;
    private bool cancelled;
    private bool holding;
    public GUIElement Identity => skin;
    public bool DragOutside => false;
    private static Stylesheet Skin()
    {
        var result = new Stylesheet(); result.CheckBoxStyles[Stylesheet.DefaultStyleName] = new CheckButtonStyle(); return result;
    }
    public LegacyCheckBox() : base(Skin()) { Click += (_, _) => receiver?.OnEvent(Event.Button(skin)); }
    public void Initialize(GUIElement receiver)
    {
        this.receiver = receiver; skin = new GUIButtonEx(); skin.Init(null, null, new GUIRect(), null);
        skin.SetImageText(CheckImage, CheckImage); skin.imagePos[0] = CheckX; skin.imagePos[1] = CheckY; skin.soundBtn = true;
    }
    public override void OnTouchDown() { cancelled = false; base.OnTouchDown(); }
    // Myra CheckButton stores its checked value in IsPressed and toggles on
    // down by default. Preserve that state across cancellation/page changes,
    // and defer the native user toggle until a valid release like WC2.
    protected override void InternalOnTouchDown() { holding = true; }
    protected override void InternalOnTouchUp() { base.InternalOnTouchDown(); }
    public override void OnTouchLeft() { if (holding) cancelled = true; base.OnTouchLeft(); }
    public override void OnTouchUp()
    {
        bool readOnly = ReadOnly; if (cancelled) ReadOnly = true;
        try { base.OnTouchUp(); } finally { ReadOnly = readOnly; holding = false; cancelled = false; }
    }
    public void CancelGesture() { cancelled = true; holding = false; }
    public void SetInputEnabled(bool enabled) => ReadOnly = !enabled;
    public void ReleaseVisual() { skin?.Dispose(); skin = null; receiver = null; }
    public override void InternalRender(RenderContext context)
    {
        if (IsChecked) LegacyVisual.Draw(this, context, (rect, opacity) => { skin.rect = rect; skin.iPressedDown = holding ? 1 : 0; skin.alpha = opacity; skin.OnRender(); });
    }
}

/// <summary>Native slider hit/drag behavior with the original five-step fill art.</summary>
public sealed class LegacySpeedSlider : HorizontalSlider, INativeControl
{
    private readonly GUILevelSel skin = new();
    public GUILevelSel Original => skin;
    public GUIElement Identity => skin;
    public bool DragOutside => true;
    private static Stylesheet Skin()
    {
        var result = new Stylesheet(); result.HorizontalSliderStyles[Stylesheet.DefaultStyleName] = new SliderStyle { KnobStyle = new ImageButtonStyle() }; return result;
    }
    public LegacySpeedSlider() : base(Skin()) { Minimum = 0; Maximum = 4.999f; WheelAdjustment = false; ValueChanged += (_, _) => skin.currentLevel = Math.Clamp((int)Value, 0, 4); }
    public void Initialize(GUIElement receiver) { skin.Init(new GUIRect(), 5); ImageButton.Width = 0; ImageButton.Height = 0; }
    public void CancelGesture() { ImageButton.IsPressed = false; IsPressed = false; }
    public void SetInputEnabled(bool enabled) => Enabled = enabled;
    public void ReleaseVisual() => skin.Dispose();
    public override void InternalRender(RenderContext context) => LegacyVisual.Draw(this, context, (rect, opacity) => { skin.rect = rect; skin.OnRender(); });
}
