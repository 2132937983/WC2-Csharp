using Microsoft.Xna.Framework;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.Styles;

namespace WC2.MyraXml;

/// <summary>Small proof of concept: Myra owns XML parsing and layout; the
/// original GUI tree owns all rendering and input. There is no Myra Desktop.
/// Supports layout containers and LegacyButton leaves, not a full UI migration.
/// Clipping, transforms, scrolling and arbitrary native Myra controls require
/// additional adapters and are deliberately outside this experiment.</summary>
public sealed class LegacyXmlView : GUIElement
{
    private readonly Project project;
    private readonly List<(LegacyButton Node, GUIButton Button)> buttons = new();
    public event Action<string> Clicked;

    public LegacyXmlView(string xml, Stylesheet stylesheet, ecUniFont font = null)
    {
        var assembly = typeof(LegacyButton).Assembly;
        Project.ExtraWidgetAssembliesAndNamespaces.TryGetValue(assembly, out var existing);
        Project.ExtraWidgetAssembliesAndNamespaces[assembly] = (existing ?? Array.Empty<string>())
            .Append(typeof(LegacyButton).Namespace).Distinct().ToArray();
        // Native Myra loader resolves our registered type and its public properties.
        project = Project.LoadFromXml(xml, null, stylesheet);
        foreach (var entry in project.ObjectsNodes)
        {
            if (entry.Item1 is not LegacyButton node) continue;
            if (string.IsNullOrEmpty(node.Id) || buttons.Any(pair => pair.Node.Id == node.Id))
                throw new ArgumentException("Every LegacyButton needs a unique Id");
            var button = new GUIButton();
            button.Init(node.NormalImage, node.PressedImage, new GUIRect(), font);
            if (!string.IsNullOrEmpty(node.BackgroundImage)) button.SetBackground(node.BackgroundImage);
            if (!string.IsNullOrEmpty(node.Text)) button.SetText(node.Text);
            if (!string.IsNullOrEmpty(node.TextImage)) button.SetTextImage(node.TextImage);
            button.greyEnable = node.GreyPressed;
            button.soundBtn = node.Sound;
            buttons.Add((node, button));
            AddChild(button, false);
        }
    }

    public GUIButton Button(string id) => buttons.First(pair => pair.Node.Id == id).Button;
    public LegacyButton LayoutNode(string id) => buttons.First(pair => pair.Node.Id == id).Node;

    public void Arrange(int width, int height)
    {
        rect.w = width; rect.h = height;
        project.Root.Arrange(new Rectangle(0, 0, width, height));
        foreach (var (node, button) in buttons)
        {
            // Bounds are local to each widget. ToGlobal includes all nested layout offsets.
            var position = node.ToGlobal(Vector2.Zero);
            button.rect = new GUIRect(position.X, position.Y, node.Bounds.Width, node.Bounds.Height);
            bool visible = true, enabled = true;
            float opacity = 1;
            for (Widget ancestor = node; ancestor != null; ancestor = ancestor.Parent)
            {
                visible &= ancestor.Visible; enabled &= ancestor.Enabled; opacity *= ancestor.Opacity;
            }
            if (visible) button.Show(); else button.Hide();
            button.SetVisible(visible); button.SetEnable(enabled); button.alpha = opacity;
            if (!visible || !enabled) button.ResetPress();
        }
    }

    public override bool OnEvent(Event evt)
    {
        if (evt.type == Event.GUI && evt.info.gui.type == Event.Info.GUIInfo.BUTTON)
        {
            foreach (var (node, button) in buttons)
                if (ReferenceEquals(evt.info.gui.ptr, button)) { Clicked?.Invoke(node.Id); return true; }
        }
        return base.OnEvent(evt);
    }
}
