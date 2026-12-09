using System.Reflection;
using Microsoft.Xna.Framework;
using Myra.Graphics2D.UI;

namespace WC2.MyraXml;

/// <summary>Feed the host's admitted pointer events into Myra's native input
/// traversal on every platform. Desktop.Render polls TouchPanel on Android,
/// ignoring MouseInfoGetter and losing quick host down/up pairs between frames.
/// This is the input/render sequence of Myra 1.6.8, with polling replaced by the
/// host sample. Keep the small non-public API bridge here when updating Myra.
/// Delegates are resolved once; no private fields or synthetic clicks are used.</summary>
internal sealed class HostPointerInput
{
    private static Action<Desktop, T> Setter<T>(string name) =>
        typeof(Desktop).GetProperty(name).GetSetMethod(true).CreateDelegate<Action<Desktop, T>>();
    private static readonly Action<Desktop, Point> setPreviousMouse = Setter<Point>(nameof(Desktop.PreviousMousePosition));
    private static readonly Action<Desktop, Point?> setPreviousTouch = Setter<Point?>(nameof(Desktop.PreviousTouchPosition));
    private static readonly Action<Desktop, Point> setMouse = Setter<Point>(nameof(Desktop.MousePosition));
    private static readonly Action<Desktop, Point?> setTouch = Setter<Point?>(nameof(Desktop.TouchPosition));
    private static readonly Action<Widget, InputContext> processInput = typeof(Widget)
        .GetMethod("ProcessInput", BindingFlags.Instance | BindingFlags.NonPublic)
        .CreateDelegate<Action<Widget, InputContext>>();
    private static readonly Action processEvents = typeof(Desktop).Assembly
        .GetType("Myra.Graphics2D.UI.InputEventsManager", true).GetMethod("ProcessEvents", BindingFlags.Static | BindingFlags.Public)
        .CreateDelegate<Action>();
    private readonly InputContext context = new();

    internal void Render(Desktop desktop, MouseInfo sample)
    {
        desktop.UpdateLayout();
        setPreviousMouse(desktop, desktop.MousePosition);
        setPreviousTouch(desktop, desktop.TouchPosition);
        setMouse(desktop, sample.Position);
        setTouch(desktop, sample.IsLeftButtonDown ? sample.Position : null);
        context.Reset();
        // ShowModal adds a top-level widget outside Root. Route the admitted
        // sample to that modal so file dialogs work without leaking to the map.
        var modal=desktop.Widgets.LastOrDefault(w=>w.Visible&&w.IsModal);
        if(modal!=null)processInput(modal,context);
        else if (desktop.Root != null) processInput(desktop.Root, context);
        processEvents();
        desktop.UpdateLayout();
        desktop.RenderVisual();
    }
}
