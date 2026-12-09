using Microsoft.Xna.Framework;
using Myra.Graphics2D;
using Myra.Graphics2D.UI.Styles;

namespace WC2.MyraXml;

/// <summary>Native Myra input/render-tree leaf, retaining the
/// original GUIButton only as its visual and GUI-event payload. It is never
/// inserted into the old touch tree. No changes to existing GUI controls.</summary>
public sealed class RoutedLegacyButton : Myra.Graphics2D.UI.Button, INativeControl
{
    private GUIButton skin;
    private GUIElement eventReceiver;
    private bool ownsSkin;
    private bool cancelled;
    public string NormalImage { get; set; }
    public string PressedImage { get; set; }
    public string TextImage { get; set; }
    public string Caption { get; set; }
    public bool StretchImage { get; set; }
    public string BackgroundImage { get; set; }
    public bool GreyPressed { get; set; } = true;
    /// <summary>Atlas anchor correction in logical units for fractional legacy origins.</summary>
    public float VisualOffsetX { get; set; }
    public float VisualOffsetY { get; set; }
    internal GUIButton Original => skin;
    internal Rectangle LastClip { get; private set; }
    GUIElement INativeControl.Identity => skin;
    bool INativeControl.DragOutside => false;
    void INativeControl.Initialize(GUIElement receiver) => Initialize(receiver);
    void INativeControl.CancelGesture() => CancelGesture();
    void INativeControl.SetInputEnabled(bool enabled) => ReadOnly = !enabled;
    void INativeControl.ReleaseVisual() => ReleaseSkin();

    private static Stylesheet EmptySkin()
    {
        var result = new Stylesheet();
        result.ButtonStyles[Stylesheet.DefaultStyleName] = new ButtonStyle();
        return result;
    }
    public RoutedLegacyButton() : base(EmptySkin())
    {
        Click += (_, _) => { if (skin != null && !cancelled) eventReceiver?.OnEvent(Event.Button(skin)); };
    }

    public override void OnTouchDown() { cancelled = false; base.OnTouchDown(); }
    public override void OnTouchLeft() { if (IsPressed) cancelled = true; base.OnTouchLeft(); }
    public override void OnTouchUp()
    {
        bool readOnly = ReadOnly;
        if (cancelled) ReadOnly = true;
        try { base.OnTouchUp(); }
        finally { ReadOnly = readOnly; cancelled = false; IsPressed = false; }
    }
    internal void CancelGesture() { cancelled = true; IsPressed = false; skin?.ResetPress(); }

    internal void Initialize(GUIElement receiver)
    {
        skin = new GUIButton();
        ownsSkin = true;
        skin.Init(NormalImage, PressedImage, new GUIRect(), null);
        if (!string.IsNullOrEmpty(Caption)) skin.SetText(Caption);
        if (!string.IsNullOrEmpty(TextImage)) skin.SetTextImage(TextImage);
        if (!string.IsNullOrEmpty(BackgroundImage)) skin.SetBackground(BackgroundImage);
        skin.greyEnable = GreyPressed;
        skin.stretchImage = StretchImage;
        skin.soundBtn = false;
        // An event destination, not a fake GUI parent (which would corrupt its
        // child list on Dispose). The visual stays out of the old GUI tree.
        eventReceiver = receiver;
    }

    /// <summary>Reuse a stable game button identity while XML slots change pages.</summary>
    internal void BindVisual(GUIButton visual, GUIElement receiver)
    {
        CancelGesture();
        if (ownsSkin) skin?.Dispose();
        skin = visual; ownsSkin = false; eventReceiver = receiver;
    }

    protected override void ProcessInput(Myra.Graphics2D.UI.InputContext context)
    {
        bool parentMouse = context.ParentContainsMouse, parentTouch = context.ParentContainsTouch;
        bool optIn = false;
        for (var p = Parent; p != null; p = p.Parent) optIn |= p is OverflowPanel;
        bool Allowed(Point point)
        {
            for (var p = Parent; p != null; p = p.Parent)
                if (!p.Visible || ((p.ClipToBounds || p.Parent == null) && !p.ContainsGlobalPoint(point))) return false;
            return true;
        }
        // Native input traversal has its own parent-bounds gate, independent of
        // HitTest. Relax only that gate for opt-in overflow, never modal handling
        // or a clipping ancestor. The native leaf still performs its own hit test.
        if (optIn && Desktop != null && !context.MouseOrTouchHandled)
        {
            if (!parentMouse) context.ParentContainsMouse = Allowed(Desktop.MousePosition);
            if (!parentTouch && Desktop.TouchPosition.HasValue) context.ParentContainsTouch = Allowed(Desktop.TouchPosition.Value);
        }
        try { base.ProcessInput(context); }
        finally { context.ParentContainsMouse = parentMouse; context.ParentContainsTouch = parentTouch; }
    }

    public override void InternalRender(RenderContext context)
    {
        if (skin == null) return;
        var graphics = ecGraphics.Instance();
        var clip = graphics.screenClip;
        var deviceClip = graphics.device.ScissorRectangle;
        // Myra is batched too. Preserve ordering on both sides of this renderer boundary.
        context.End();
        try
        {
            var origin = context.ToGlobal(Vector2.Zero);
            var opposite = context.ToGlobal(new Vector2(Bounds.Width, Bounds.Height));
            graphics.WindowToLogical(origin.X, origin.Y, out float x, out float y);
            skin.rect = new GUIRect(x + VisualOffsetX, y + VisualOffsetY,
                (opposite.X - origin.X) / graphics.layoutToScreenMultiplier[0],
                (opposite.Y - origin.Y) / graphics.layoutToScreenMultiplier[1]);
            bool enabled = true;
            for (Myra.Graphics2D.UI.Widget p = this; p != null; p = p.Parent) enabled &= p.Enabled;
            skin.SetEnable(enabled);
            skin.iPressedDown = IsPressed ? 1 : 0;
            skin.alpha = context.Opacity;
            graphics.screenClip = Rectangle.Intersect(clip, context.Scissor);
            LastClip = graphics.screenClip;
            // Visual children (e.g. chapter lock marks) use the old renderer only;
            // they are never offered input by the legacy event tree.
            if (LastClip.Width > 0 && LastClip.Height > 0) { skin.Render(); graphics.Flush(); }
        }
        finally
        {
            graphics.screenClip = clip;
            graphics.device.ScissorRectangle = deviceClip;
            context.Begin();
        }
    }

    internal void ReleaseSkin() { if (ownsSkin) skin?.Dispose(); skin = null; eventReceiver = null; ownsSkin = false; }
}
