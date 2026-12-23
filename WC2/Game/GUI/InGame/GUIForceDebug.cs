namespace WC2;

/// <summary>Opt-in v6 force inspector. It is intentionally a plain text panel;
/// ArmyInfo can later host the same rows without changing the data provider.</summary>
public sealed class GUIForceDebug : GUIElement
{
    private readonly ecLabelText text = new();
    private IReadOnlyList<string> displayedRows;
    private string last;

    public void Init(in GUIRect rectIn)
    {
        rect = rectIn;
            // Keep the wrapping width in logical coordinates. The old panel
            // cap made phone layouts wrap a line well before the visible edge.
            text.Init("Arial", 10, 11, (int)Math.Max(1, rect.w - 8), (int)rect.h);
        text.SetColor(0xFFF4E7C5u);
    }

    public override void OnRender()
    {
        if (!g_GameSettings.AiForceDebugEnabled) return;
        if (g_Scene?.GetSelectedArea() is not { armyCount: > 0 }) return;
        var rows = g_Scene.ForceOverlayInfo();
        if (rows.Count == 0) return;
        if (!ReferenceEquals(rows, displayedRows))
        {
            displayedRows = rows;
            string next = string.Join("\n", rows.Take(28));
            if (next != last) { last = next; text.SetText(next); }
        }
        GetAbsRect(out var abs);
        ecGraphics.Instance().RenderRect(abs.x - 4, abs.y - 4, abs.w + 8,
            Math.Min(abs.h, rows.Count * 14 + 8), 0x60202020u);
        text.DrawText(abs.x, abs.y);
    }
}
