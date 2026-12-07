using Microsoft.Xna.Framework;
using Myra.Events;
using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>Opt-in content-drag policy over a native ScrollViewer. Myra 1.6.8
/// implements wheel and scrollbar dragging, not dragging on row buttons.
/// Coordinates and target selection come from the same native Desktop.</summary>
public sealed class ContentDragScroll : IDisposable
{
    private readonly Desktop desktop;
    private ScrollViewer viewer;
    private Point startPoint, startScroll;
    private bool dragging, released;
    private readonly List<(ButtonBase Button, bool ReadOnly)> buttons = new();
    public ContentDragScroll(Desktop desktop)
    {
        this.desktop = desktop;
        desktop.TouchDown += Down; desktop.TouchMoved += Move; desktop.TouchUp += Up;
    }
    private void Down(object sender, MyraEventArgs args)
    {
        Reset();
        if (desktop.HasModalWidget || desktop.TouchPosition == null) return;
        var point = desktop.TouchPosition.Value;
        for (var hit = desktop.Root?.HitTest(point); hit != null; hit = hit.Parent)
        {
            if (hit is not ScrollViewer candidate) continue;
            if (candidate.ScrollMaximum.Y <= 0 && candidate.ScrollMaximum.X <= 0) continue;
            viewer = candidate; startPoint = viewer.ToLocal(point); startScroll = viewer.ScrollPosition;
            break;
        }
    }
    private void Move(object sender, MyraEventArgs args)
    {
        if (viewer == null || desktop.TouchPosition == null || released) return;
        var point = viewer.ToLocal(desktop.TouchPosition.Value);
        var delta = point - startPoint;
        if (!dragging && Math.Abs(delta.X) + Math.Abs(delta.Y) < 6) return;
        if (!dragging)
        {
            dragging = true;
            void CancelButtons(Widget node)
            {
                if (node is ButtonBase button)
                {
                    buttons.Add((button, button.ReadOnly)); button.ReadOnly = true; button.IsPressed = false;
                }
                foreach (var child in node.GetChildren(false, null)) CancelButtons(child);
            }
            if (viewer.Content != null) CancelButtons(viewer.Content);
        }
        viewer.ScrollPosition = new Point(startScroll.X - delta.X, startScroll.Y - delta.Y);
    }
    private void Up(object sender, MyraEventArgs args) { released = true; }
    /// <summary>Keep click suppression in force until native release dispatch finishes.</summary>
    public void AfterRender() { if (released) Reset(); }
    private void Reset()
    {
        foreach (var (button, readOnly) in buttons) { button.ReadOnly = readOnly; button.IsPressed = false; }
        buttons.Clear(); viewer = null; dragging = released = false;
    }
    public void Dispose()
    {
        desktop.TouchDown -= Down; desktop.TouchMoved -= Move; desktop.TouchUp -= Up; Reset();
    }
}
