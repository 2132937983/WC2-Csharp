using Microsoft.Xna.Framework;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.Styles;

namespace WC2.MyraXml;

/// <summary>Shared native XML/layout/input surface. The old tree only
/// admits gestures into this surface (so legacy modals/fades still block it).
/// The actual leaf hit testing, press state and dispatch belong to Myra.
/// Original GUIButtons remain detached visual/event identities.</summary>
public class NativeXmlSurface : GUIElement, IGUITouchCapture
{
    private readonly Desktop desktop;
    private readonly GUIElement receiver;
    private readonly Func<bool> inputAllowed;
    private readonly bool useParentBounds;
    private readonly string clickLog;
    private readonly Dictionary<string, INativeControl> buttons = new();
    private readonly Queue<Myra.Graphics2D.UI.MouseInfo> input = new();
    private readonly Queue<Event> clicks = new();
    private Myra.Graphics2D.UI.MouseInfo mouse = new() { Position = new Point(-10000, -10000) };
    private int pointer = -1;
    private Widget pressedButton;
    private bool dragOutside;
    private bool rejectGesture;
    private bool cancelledUntilNextBegin = true;
    private readonly HostPointerInput hostInput = new();

    public NativeXmlSurface(GUIElement receiver, string xmlPath, Func<bool> inputAllowed, bool useParentBounds = true, string clickLog = "Native UI click: ")
    {
        this.receiver = receiver; this.inputAllowed = inputAllowed;
        this.useParentBounds = useParentBounds; this.clickLog = clickLog;
        var assembly = typeof(RoutedLegacyButton).Assembly;
        Project.ExtraWidgetAssembliesAndNamespaces.TryGetValue(assembly, out var spaces);
        Project.ExtraWidgetAssembliesAndNamespaces[assembly] = (spaces ?? Array.Empty<string>())
            .Append(typeof(RoutedLegacyButton).Namespace).Distinct().ToArray();
        var project = Project.LoadFromXml(File.ReadAllText(GetPath(xmlPath)), null, new Stylesheet());
        foreach (var entry in project.ObjectsNodes)
            if (entry.Item1 is Widget node && entry.Item1 is INativeControl button)
            {
                if (string.IsNullOrEmpty(node.Id) || !buttons.TryAdd(node.Id, button))
                    throw new InvalidDataException("Native buttons require unique XML Ids");
                button.Initialize(this);
            }
        desktop = new Desktop { Root = project.Root, TransformOrigin = Vector2.Zero };
        desktop.BoundsFetcher = () => {
            var g = ecGraphics.Instance();
            // Desktop uses this location as a physical translation; Scale only
            // applies to the local layout, not this viewport origin.
            return new Rectangle((int)g.offsetX, (int)g.offsetY, g.screenW, g.screenH);
        };
    }

    public GUIButton Button(string id) => (GUIButton)buttons[id].Identity;
    internal void Register(string id, INativeControl control)
    {
        buttons.Add(id, control);
        control.Initialize(this);
    }
    internal RoutedLegacyButton Control(string id) => (RoutedLegacyButton)buttons[id];
    internal T Find<T>(string id) where T : Widget => desktop.Root.FindChildById<T>(id);
    internal Widget RootWidget => desktop.Root;
    protected bool CanInput()
    {
        if (IsDisposed || receiver.IsDisposed) return false;
        if (GUIManager.Instance().fading != 0 || !inputAllowed()) return false;
        for (var p = parent; p != null; p = p.parent)
        {
            if ((p.flags & (ACTIVE | SHOWN | ENABLED)) != (ACTIVE | SHOWN | ENABLED)) return false;
            // Legacy overlay siblings are above the menu and own the input.
            if (p.parent is GUIManager)
                for (var upper = p.parent.firstChild; upper != null && upper != p; upper = upper.nextSibling)
                    if ((upper.flags & (ACTIVE | SHOWN)) == (ACTIVE | SHOWN)) return false;
        }
        return true;
    }
    private Point Physical(float x, float y)
    {
        var g = ecGraphics.Instance();
        return new Point((int)MathF.Round(g.offsetX + x * g.layoutToScreenMultiplier[0]),
            (int)MathF.Round(g.offsetY + y * g.layoutToScreenMultiplier[1]));
    }
    internal virtual void Synchronize()
    {
        var g = ecGraphics.Instance();
        desktop.Scale = new Vector2(g.layoutToScreenMultiplier[0], g.layoutToScreenMultiplier[1]);
        var boundsOwner = useParentBounds ? parent : this;
        boundsOwner.GetAbsRect(out var position);
        desktop.Root.Left = (int)MathF.Round(position.x);
        desktop.Root.Top = (int)MathF.Round(position.y);
        desktop.Root.Width = Math.Max(0, (int)boundsOwner.rect.w);
        desktop.Root.Height = Math.Max(0, (int)boundsOwner.rect.h);
        desktop.Root.HorizontalAlignment = HorizontalAlignment.Left;
        desktop.Root.VerticalAlignment = VerticalAlignment.Top;
        desktop.UpdateLayout();
    }

    public override bool OnEvent(Event evt)
    {
        if (evt.type == Event.GUI)
        {
            // A callback must not destroy menu resources inside Desktop.Render.
            if (CanInput() && !cancelledUntilNextBegin) clicks.Enqueue(evt);
            return true;
        }
        if (evt.type != Event.TOUCH) return false;
        if (GUIButton.ProbeMode) return false; // Native checks have a dedicated suite.
        if (!CanInput()) { CancelTouch(pointer); return false; }
        var touch = evt.info.touch;
        if (touch.type == Event.Info.TouchInfo.BEGIN)
        {
            if (pointer != -1) return true;
            if (!IsOnScreen(touch.pos[0], touch.pos[1])) return false;
            Synchronize();
            var hit = desktop.Root.HitTest(Physical(touch.pos[0], touch.pos[1]));
            while (hit != null && hit is not INativeControl) hit = hit.Parent;
            if (hit is not INativeControl control) return false;
            dragOutside = control.DragOutside;
            pointer = touch.index; pressedButton = hit; rejectGesture = false; cancelledUntilNextBegin = false;
        }
        else if (pointer != touch.index) return false;

        if (touch.type == Event.Info.TouchInfo.MOVE && !dragOutside && pressedButton != null &&
            !pressedButton.ContainsGlobalPoint(Physical(touch.pos[0], touch.pos[1]))) rejectGesture = true;
        var sample = new Myra.Graphics2D.UI.MouseInfo {
            Position = rejectGesture ? new Point(-10000, -10000) : Physical(touch.pos[0], touch.pos[1]),
            IsLeftButtonDown = touch.type != Event.Info.TouchInfo.END
        };
        input.Enqueue(sample);
        if (touch.type == Event.Info.TouchInfo.END) { pointer = -1; pressedButton = null; }
        return true;
    }

    public virtual void CancelTouch(int index)
    {
        if (index != pointer && index != -1) return;
        foreach (var button in buttons.Values) button.CancelGesture();
        input.Clear(); clicks.Clear(); pointer = -1; pressedButton = null; rejectGesture = false; cancelledUntilNextBegin = true;
        mouse = new() { Position = new Point(-10000, -10000) };
    }
    public override void OnUpdate(float dt)
    {
        if (!CanInput()) { CancelTouch(-1); return; }
        while (clicks.Count > 0)
        {
            var evt = clicks.Dequeue();
            var identity = evt.info.gui.ptr;
            if (evt.info.gui.type == Event.Info.GUIInfo.BUTTON && identity is GUIButton button && button.soundBtn) GUIButton.PlayClickSound?.Invoke();
            string id = buttons.First(pair => pair.Value.Identity == identity).Key;
            Dispatch(evt);
            if (evt.info.gui.type == Event.Info.GUIInfo.BUTTON) Log(clickLog + id);
            if (!CanInput()) { CancelTouch(-1); break; }
        }
    }
    protected virtual void Dispatch(Event evt) => receiver.OnEvent(evt);
    public override void OnRender()
    {
        Synchronize();
        bool interactive = CanInput();
        if (!interactive) CancelTouch(-1);
        foreach (var button in buttons.Values) button.SetInputEnabled(interactive);
        var g = ecGraphics.Instance(); g.Flush();
        // Do not call Desktop.Render: Android would poll raw TouchPanel again
        // and ignore this host queue. Native traversal/events are shared below.
        if (input.Count == 0) hostInput.Render(desktop, mouse);
        while (input.Count > 0) { mouse = input.Dequeue(); hostInput.Render(desktop, mouse); }
    }
    public override void Dispose()
    {
        if (IsDisposed) return;
        CancelTouch(-1); desktop.Dispose();
        foreach (var button in buttons.Values) button.ReleaseVisual();
        base.Dispose();
    }
}
