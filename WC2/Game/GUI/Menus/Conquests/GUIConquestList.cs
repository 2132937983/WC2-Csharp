using Myra.Graphics2D.UI;
using WC2.MyraXml;

namespace WC2;

/// <summary>Conquest data and paging policy over native Myra XML slots. Original
/// GUIButtons are stable event identities/visuals, never old-tree touch targets.</summary>
public sealed class GUIConquestList : GUIElement
{
    public List<GUIButton> buttons = new();
    public int conquestCount;
    public bool wideLayout;
    public float itemHeight, rowSpacing;
    public int itemsPerPage = 8;
    private int currentPage;
    private NativeXmlSurface surface;
    private GUIButtonEx previousPageButton, nextPageButton;
    internal NativeXmlSurface NativeSurface => surface;

    public void Init(in GUIRect rectIn, int count, bool wide)
    {
        if (surface != null) throw new InvalidOperationException("Conquest list already initialized");
        wideLayout = wide; conquestCount = Math.Max(0, count);
        surface = new NativeXmlSurface(this, wide ? "ui/conquest-list-tablet.xmmp" : "ui/conquest-list-phone.xmmp",
            InputAllowed, true, "Native conquest click: ");
        var content = surface.RootWidget.FindChildById<Panel>("content");
        var first = surface.Control("slot0"); var third = surface.Control("slot2");
        itemHeight = first.Height.Value; rowSpacing = third.Top - first.Top;
        string background = s_TextureRes.GetImage("green_normal.png") != null ? "green_normal.png" :
            s_TextureRes.GetImage("buttonboard_green.png") != null ? "buttonboard_green.png" : null;
        var attr = background == null ? null : s_TextureRes.GetImage(background);
        float gap = wide ? 4 : 2, inset = attr == null ? 0 : attr.w + gap;
        rect = new GUIRect(rectIn.x - inset, rectIn.y, rectIn.w + inset * 2,
            Math.Max(rectIn.h, content.Height.Value));
        // HD atlases can expose half-unit arrow widths. Balance rounding against
        // the rounded outer origin so entry columns retain their integer anchors.
        content.Left = (int)MathF.Round(rectIn.x - MathF.Round(rect.x));
        content.Width = (int)rectIn.w;
        AddChild(surface);
        for (int i = 0; i < conquestCount; i++)
        {
            string image = Sprintf("button_conquest%d.png", i + 1);
            if (s_TextureRes.GetImage(image) == null) image = "button_conquest1.png";
            var button = new GUIButton();
            button.Init(image, image, new GUIRect(), null); button.greyEnable = true;
            buttons.Add(button);
        }
        if (attr != null && s_TextureRes.GetImage("buttontext_prev.png") != null && s_TextureRes.GetImage("buttontext_next.png") != null)
        {
            GUIButtonEx Arrow(string id, string caption)
            {
                var button = new GUIButtonEx();
                button.Init(background, background, new GUIRect(), null);
                button.SetImageText("buttontext_" + caption + ".png", "buttontext_" + caption + "_press.png");
                float shift = wide ? 2 : 1;
                if (button.imageNotPressed != null) button.imageNotPressed.textureRect.refx += shift;
                if (button.imagePressed != null) button.imagePressed.textureRect.refx += shift;
                var control = surface.Control(id);
                control.Width = (int)attr.w; control.Height = (int)attr.h;
                control.BindVisual(button, surface);
                return button;
            }
            previousPageButton = Arrow("previous", "prev"); nextPageButton = Arrow("next", "next");
            // Native layout coordinates are integral; retain the half-unit
            // original left-arrow artwork origin without shifting the columns.
            surface.Control("previous").VisualOffsetX = rect.x - MathF.Round(rect.x);
        }
        SetPage(0);
        Log($"Conquest list: native Myra XML, {conquestCount} scenarios / {GetPageCount()} pages");
    }
    private bool InputAllowed()
    {
        for (var p = parent; p != null; p = p.parent)
            if (p is GUIMainMenu menu) return menu.lastPressed == 0;
        return true;
    }
    public void SetPage(int page)
    {
        currentPage = Math.Clamp(page, 0, Math.Max(0, GetPageCount() - 1));
        surface.CancelTouch(-1);
        for (int i = 0; i < buttons.Count; i++)
        {
            bool visible = i / itemsPerPage == currentPage;
            if (visible) buttons[i].Show(); else buttons[i].Hide();
            buttons[i].ResetPress();
        }
        for (int slot = 0; slot < itemsPerPage; slot++)
        {
            int index = currentPage * itemsPerPage + slot;
            var control = surface.Control("slot" + slot);
            control.Visible = index < buttons.Count;
            if (control.Visible) control.BindVisual(buttons[index], surface);
        }
        surface.Control("previous").Visible = previousPageButton != null && currentPage > 0;
        surface.Control("next").Visible = nextPageButton != null && currentPage + 1 < GetPageCount();
    }
    public bool HandlePageButton(GUIElement element)
    {
        if (element == null) return false;
        if (element == previousPageButton) { SetPage(currentPage - 1); Log("Native conquest page: " + (currentPage + 1)); return true; }
        if (element == nextPageButton) { SetPage(currentPage + 1); Log("Native conquest page: " + (currentPage + 1)); return true; }
        return false;
    }
    public int GetCurrentPage() => currentPage;
    public int GetPageCount() => (conquestCount + itemsPerPage - 1) / itemsPerPage;
    public int GetConquestCount() => conquestCount;
    public GUIButton GetButton(int id) => id >= 0 && id < buttons.Count ? buttons[id] : null;
    public int GetConquestId(GUIElement element) => element is GUIButton button ? buttons.IndexOf(button) : -1;
    public override bool OnEvent(Event evt)
    {
        if (evt.type == Event.GUI && evt.info.gui.type == Event.Info.GUIInfo.BUTTON && HandlePageButton(evt.info.gui.ptr)) return true;
        return base.OnEvent(evt);
    }
    public override void Dispose()
    {
        if (IsDisposed) return;
        base.Dispose();
        foreach (var button in buttons) button.Dispose();
        previousPageButton?.Dispose(); nextPageButton?.Dispose();
    }
}
