using Myra.Graphics2D.UI;
using WC2.MyraXml;

namespace WC2.ScenarioEditor;

/// <summary>Bounded, responsive picker grids. Sizes are logical pre-HD units;
/// every page reserves its footer, independently of the global confirmation button.</summary>
internal static class ScenarioConfigurationLayout
{
    internal const int Slots = 24;
    internal static int Unit => ecGraphics.Instance().widthMode == 3 ? 2 : 1;

    internal static void Place(Widget root, string id, int x, int y, int width, int height)
    {
        var w = ScenarioWidgets.Find<Widget>(root, id);
        int u = Unit;
        w.Left = x * u;
        w.Top = y * u;
        w.Width = width * u;
        w.Height = height * u;
    }

    internal static int Grid(Widget root, string prefix, int width, int height, int top, int rowHeight, string preview = null)
    {
        int columns = width >= 590 ? 4 : width >= 410 ? 3 : 2;
        int rows = Math.Clamp((height - top - 30) / rowHeight, 1, Slots / columns), count = rows * columns, cell = width / columns;
        for (int i = 0; i < Slots; i++)
        {
            int x = i % columns * cell, y = top + i / columns * rowHeight, icon = preview == null ? 0 : 32;
            Place(root, prefix + i, x + icon, y, cell - icon - 6, rowHeight - 3);
            if (preview != null)
                Place(root, preview + i, x, y, 30, rowHeight - 4);
        }

        return count;
    }

    internal static void Pager(Widget root, string previous, string page, string next, int width, int height, string back = null)
    {
        Place(root, previous, 0, height - 25, 30, 24);
        Place(root, page, 38, height - 21, Math.Max(80, width - 180), 18);
        Place(root, next, width - 32, height - 25, 30, 24);
        if (back != null)
            Place(root, back, width - 120, height - 25, 80, 22);
    }
}
