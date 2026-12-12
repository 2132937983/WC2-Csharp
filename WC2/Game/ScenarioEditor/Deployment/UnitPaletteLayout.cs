namespace WC2.ScenarioEditor;

/// <summary>Packs variable-width models into pages, then distributes spare space within each page.</summary>
public static class UnitPaletteLayout
{
    public sealed record Page(int Start, float[] Widths);
    public static Page[] Pack(IReadOnlyList<float> naturalWidths, float available, int capacity = 12)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        available = Math.Max(1, available);
        var pages = new List<Page>();
        int start = 0;
        while (start < naturalWidths.Count)
        {
            var widths = new List<float>();
            float used = 0;
            while (start + widths.Count < naturalWidths.Count && widths.Count < capacity)
            {
                float width = Math.Clamp(naturalWidths[start + widths.Count], 1, available);
                if (widths.Count > 0 && used + width > available)
                    break;
                widths.Add(width);
                used += width;
            }

            float stretch = available / used;
            pages.Add(new(start, widths.Select(w => w * stretch).ToArray()));
            start += widths.Count;
        }

        return pages.Count == 0 ? new[]
        {
            new Page(0, Array.Empty<float>())
        }

        : pages.ToArray();
    }
}
