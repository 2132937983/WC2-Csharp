using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>Native row widgets with original inertia/bounce policy. A drag
/// cancels the native tap before release; row hit testing and clipping are Myra's.</summary>
public sealed class NativeSelectionList : NativeXmlSurface
{
    private readonly GUIElement owner;
    private readonly GUIElement[] items;
    private readonly Action<Event> scroll;
    private readonly Func<bool> moved;
    private readonly Action reset;
    private readonly NativeListLayout layout;
    private int tracking = -1;
    internal Func<bool> InputAllowed = () => true;

    internal NativeSelectionList(GUIElement owner, IEnumerable<GUIElement> items,
        Action<Event> scroll, Func<bool> moved, Action reset)
        : base(owner, $"ui/selection-list-{(ecGraphics.Instance().widthMode == 3 ? "tablet" : "phone")}.xmmp",
            () => true, false, "Native selection row: ")
    {
        this.owner = owner; this.items = items.ToArray(); this.scroll = scroll;
        this.moved = moved; this.reset = reset;
        layout = (NativeListLayout)RootWidget;
        if (owner is GUICountryList) layout.SelectedOffset = layout.CountrySelectedOffset;
        for (int i = 0; i < this.items.Length; i++)
        {
            var row = new RoutedLegacyButton { Id = "row" + i, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top };
            layout.Widgets.Add(row); Register(row.Id, row);
            row.BindVisual(new EntryVisual(this.items[i]), this);
        }
    }

    internal float RowHeight => layout.RowHeight;
    internal float RowSpacing => layout.RowSpacing;
    internal float SelectedOffset => layout.SelectedOffset;

    internal override void Synchronize()
    {
        rect = new GUIRect(-layout.SelectedOffset, 0, owner.rect.w + layout.SelectedOffset, owner.rect.h);
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i]; var row = Control("row" + i);
            row.Left = (int)MathF.Round(layout.SelectedOffset + item.rect.x);
            row.Top = (int)MathF.Round(item.rect.y);
            row.VisualOffsetX = layout.SelectedOffset + item.rect.x - row.Left;
            row.VisualOffsetY = item.rect.y - row.Top;
            row.Width = (int)owner.rect.w; row.Height = (int)layout.RowHeight;
            row.Enabled = item.IsEnabled && item is not GUIBattleItem { locked: true };
            row.Visible = item.IsShown;
            row.ZIndex = item is GUIBattleItem { selected: true } or GUICountryItem { selected: true } ? 1 : -i - 1;
        }
        base.Synchronize();
    }

    public override bool OnEvent(Event evt)
    {
        if (evt.type != Event.TOUCH) return base.OnEvent(evt);
        if (!InputAllowed() || !CanInput()) { CancelTouch(-1); return false; }
        var touch = evt.info.touch;
        if (touch.type == Event.Info.TouchInfo.BEGIN)
        {
            Synchronize();
            if (tracking != -1 || !CheckInRect(touch.pos[0], touch.pos[1])) return false;
            tracking = touch.index;
        }
        else if (tracking != touch.index) return false;
        scroll(evt);
        if (moved()) base.CancelTouch(-1);
        else base.OnEvent(evt);
        if (touch.type == Event.Info.TouchInfo.END) tracking = -1;
        return true;
    }

    public override void OnUpdate(float dt)
    {
        if (!InputAllowed()) CancelTouch(-1);
        base.OnUpdate(dt);
    }

    public override void CancelTouch(int index)
    {
        if (index != -1 && index != tracking) return;
        tracking = -1; reset?.Invoke(); base.CancelTouch(-1);
    }

    internal GUIElement ItemFor(GUIElement identity) => identity is EntryVisual entry ? entry.Item : null;

    public override void Dispose()
    {
        if (IsDisposed) return;
        // Bound visuals are ours, while the list owns the original entry images.
        var skins = Enumerable.Range(0, items.Length).Select(i => Button("row" + i)).ToArray();
        base.Dispose();
        foreach (var skin in skins) skin.Dispose();
    }

    private sealed class EntryVisual : GUIButton
    {
        internal readonly GUIElement Item;
        internal EntryVisual(GUIElement item) { Item = item; soundBtn = true; }
        public override void OnRender()
        {
            var saved = Item.rect;
            Item.rect = rect;
            if (Item is GUIBattleItem battle) battle.touched = iPressedDown != 0;
            if (Item is GUICountryItem country) country.touched = iPressedDown != 0;
            try { Item.Render(); }
            finally { Item.rect = saved; }
        }
    }
}

/// <summary>XML row metrics shared by battle/country lists; the selected entry
/// may expand left, while the viewport clips rows vertically.</summary>
public sealed class NativeListLayout : LegacyOrderPanel
{
    public float RowHeight { get; set; }
    public float RowSpacing { get; set; }
    public float SelectedOffset { get; set; }
    public float CountrySelectedOffset { get; set; }
}
