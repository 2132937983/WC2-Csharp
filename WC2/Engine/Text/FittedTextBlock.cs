using System.Globalization;

namespace WC2;

/// <summary>Bounded bitmap-font label. Prefer wrapping to shrinking; truncate
/// only after the minimum readable size is reached. Source text stays separate.</summary>
internal static class FittedTextBlock
{
    internal static float Fit(ecText text, string source, float width, float height, float maximumScale = .75f)
    {
        if (text.font == null || width <= 0 || height <= 0) { text.SetText(source); return maximumScale; }
        const float minimumScale = .45f;
        for (float scale = maximumScale; scale >= minimumScale - .001f; scale -= .05f)
        {
            text.SetText(Wrap(text.font, source ?? "", width / scale));
            if (text.GetHeight() * scale <= height && text.GetStringWidth(0, true) * scale <= width + .01f) return scale;
        }
        var lines = Wrap(text.font, source ?? "", width / minimumScale).Split('\n');
        int count = Math.Max(1, (int)(height / (text.font.fontHeight * minimumScale)));
        var visible = lines.Take(count).ToArray();
        if (lines.Length > count)
        {
            string last = visible[^1].TrimEnd();
            while (last.Length > 0 && Measure(text.font, last + "...") * minimumScale > width)
                last = RemoveLastElement(last);
            visible[^1] = last + "...";
        }
        text.SetText(string.Join('\n', visible));
        return minimumScale;
    }

    private static string RemoveLastElement(string text)
    {
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        return starts.Length == 0 ? "" : text[..starts[^1]];
    }
    private static float Measure(ecUniFont font, string text) => text.EnumerateRunes().Sum(rune => font.GetCharImage((uint)rune.Value)?.w ?? 0);
    private static string Wrap(ecUniFont font, string text, float width)
    {
        var result = new List<string>();
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            string line = "";
            var elements = StringInfo.GetTextElementEnumerator(paragraph);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                if (line.Length > 0 && Measure(font, line + element) > width)
                {
                    int space = line.LastIndexOf(' ');
                    if (space > 0 && !string.IsNullOrWhiteSpace(element))
                    {
                        result.Add(line[..space].TrimEnd()); line = line[(space + 1)..];
                    }
                    else { result.Add(line.TrimEnd()); line = ""; }
                    if (line.Length > 0 && Measure(font, line + element) > width)
                    { result.Add(line.TrimEnd()); line = ""; }
                }
                if (line.Length > 0 || !string.IsNullOrWhiteSpace(element)) line += element;
            }
            result.Add(line.TrimEnd());
        }
        return string.Join('\n', result);
    }
}
