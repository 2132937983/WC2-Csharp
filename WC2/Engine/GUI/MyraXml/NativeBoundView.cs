using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>XML layout/input for existing game button subclasses. The view owns
/// detached visuals, keeping their event identities and animation callbacks.</summary>
public sealed class NativeBoundView : NativeXmlSurface
{
    private readonly List<(string Id, GUIButton Visual)> visuals = new();
    private readonly List<(string Id, GUIElement Element)> layouts = new();
    private readonly Dictionary<GUIElement, GUIElement> targets = new();
    public NativeBoundView(GUIElement owner, string page, Func<bool> allowed = null)
        : base(owner, $"ui/{page}-{(ecGraphics.Instance().widthMode == 3 ? "tablet" : "phone")}.xmmp",
            allowed ?? (() => true), true, $"Native {page} control: ") { }

    public void Bind(string id, GUIButton visual, GUIElement eventTarget = null)
    {
        visual.parent?.RemoveChild(visual);
        Control(id).BindVisual(visual, this);
        // The old tree draws its first child last; Myra draws later widgets last.
        Control(id).ZIndex = -visuals.Count;
        visuals.Add((id, visual));
        if (eventTarget != null) targets.Add(visual, eventTarget);
    }

    public void Layout(string id, GUIElement element) => layouts.Add((id, element));

    protected override void Dispatch(Event evt)
    {
        if (evt.type == Event.GUI && targets.TryGetValue(evt.info.gui.ptr, out var target)) target.OnEvent(evt);
        else base.Dispatch(evt);
    }

    internal override void Synchronize()
    {
        foreach (var panel in Descendants(RootWidget).OfType<LegacyFractionPanel>())
            panel.Left = (int)MathF.Round((parent.rect.w - panel.BaseWidth) * panel.OffsetFactor);
        foreach (var (id, visual) in visuals)
        {
            Control(id).Visible = visual.IsShown && (visual.flags & ACTIVE) != 0;
            Control(id).Enabled = visual.IsEnabled;
        }
        base.Synchronize();
        parent.GetAbsRect(out var owner);
        foreach (var (id, element) in layouts)
        {
            var widget = Find<Widget>(id);
            var point = widget.ToGlobal(Microsoft.Xna.Framework.Vector2.Zero);
            ecGraphics.Instance().WindowToLogical(point.X, point.Y, out float x, out float y);
            element.rect = new GUIRect(x - owner.x, y - owner.y, widget.Bounds.Width, widget.Bounds.Height);
        }
    }

    private static IEnumerable<Widget> Descendants(Widget root)
    {
        yield return root;
        if (root is Container container)
            foreach (var child in container.Widgets)
                foreach (var descendant in Descendants(child)) yield return descendant;
    }

    public override void OnUpdate(float dt)
    {
        Synchronize();
        foreach (var (_, visual) in visuals) visual.Update(dt);
        base.OnUpdate(dt);
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        base.Dispose();
        foreach (var (_, visual) in visuals) visual.Dispose();
        visuals.Clear(); layouts.Clear(); targets.Clear();
    }
}

/// <summary>The commander's chest follows the original fractional widescreen anchor.</summary>
public sealed class LegacyFractionPanel : LegacyOrderPanel
{
    public float BaseWidth { get; set; } = 480;
    public float OffsetFactor { get; set; } = .625f;
}

/// <summary>Explicit visual order for atlas artwork whose shadows overlap.
/// Myra's Panel paint order otherwise follows insertion rather than ZIndex.</summary>
public class LegacyOrderPanel : Panel
{
    public override void InternalRender(Myra.Graphics2D.RenderContext context)
    {
        foreach (var child in Widgets.OrderBy(child => child.ZIndex)) child.Render(context);
    }
}
