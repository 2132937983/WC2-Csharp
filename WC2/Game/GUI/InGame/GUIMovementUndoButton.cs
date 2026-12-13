namespace WC2;

/// <summary>Bottom-centred blue tab with three bordered sides; uses normal GUIButton input.</summary>
public sealed class GUIMovementUndoButton : GUIButton
{
    private ecTexture boardTexture;
    private ecImage board;

    public void Init(in GUIRect bounds)
    {
        base.Init("buttontext_back.png", "buttontext_back_press.png", bounds, null);
        boardTexture = ecGraphics.Instance().LoadTexture(GetPath("ui/movement-undo.png"));
        board = new ecImage(boardTexture, 0, 0, boardTexture.w, boardTexture.h);
        imageNotPresed?.SetHotSpot(0, 0);
        imagePressed?.SetHotSpot(0, 0);
        Hide();
    }

    public override void OnRender()
    {
        GetAbsRect(out var bounds);
        board.SetColor(Tint(iPressedDown == 1 ? 210 : 255));
        board.Render(bounds.x, bounds.y, bounds.w, bounds.h);
        var icon = iPressedDown == 1 ? imagePressed : imageNotPresed;
        if (icon == null) return;
        float height = bounds.h * (iPressedDown == 1 ? .48f : .56f);
        float width = height * icon.width / icon.height;
        icon.Render(bounds.x + (bounds.w - width) * .5f, bounds.y + (bounds.h - height) * .5f, width, height);
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        if (boardTexture != null) ecGraphics.Instance().FreeTexture(boardTexture);
        boardTexture = null;
        board = null;
        base.Dispose();
    }
}
