namespace WC2;

public sealed partial class CGameState
{
    private readonly PlayerMovementOrder playerMovement = new();
    private PlayerMovementUndo movementUndo
    {
        get => g_GameManager.MovementUndo;
        set => g_GameManager.MovementUndo = value;
    }
    private bool captureNextMovement;
    public GUIMovementUndoButton MovementUndoButton { get; private set; }

    private void InitMovementUndoButton()
    {
        var graphics = ecGraphics.Instance();
        float height = graphics.widthMode == 3 ? 38 : 30;
        MovementUndoButton = new GUIMovementUndoButton();
        MovementUndoButton.Init(new GUIRect((graphics.screenW - height * 2.4f) * .5f,
            graphics.screenH - height, height * 2.4f, height));
        GUIManager.Instance().AddChild(MovementUndoButton, true);
    }

    private void UpdateMovementUndoButton()
    {
        if (MovementUndoButton == null) return;
        if (movementUndo != null && !movementUndo.IsValid(g_Scene, g_GameManager))
            movementUndo = null;
        bool show = movementUndo != null && !playerMovement.IsActive && g_GameManager.IsManipulate()
            && !g_Scene.areaList.Any(UnitMovementRange.IsBusy)
            && !guiPauseBox.IsShown && !guiBuyCard.IsShown && !guiBegin.IsShown
            && guiOptions?.IsShown != true && guiSave?.IsShown != true
            && guiWarning?.IsShown != true && guiDialogue?.IsShown != true
            && guiDefeated?.IsShown != true && guiResult?.IsShown != true;
        if (show)
        {
            if (!MovementUndoButton.IsShown)
            {
                GUIManager.Instance().MoveToFront(MovementUndoButton);
                // The confirmation dialog owns the modal input layer. Undo remains
                // available at the bottom, but must not sit above the native dialog.
                if (guiAttackBox.IsShown)
                    GUIManager.Instance().MoveToFront(guiAttackBox);
            }
            MovementUndoButton.Show();
        }
        else MovementUndoButton.Hide();
    }

    /// <summary>Undo exactly one completed route, including movement before attack confirmation.</summary>
    public bool UndoPlayerMovement()
    {
        if (playerMovement.IsActive || movementUndo == null || !g_GameManager.IsManipulate())
            return false;
        int source = movementUndo.Source;
        if (!movementUndo.Restore(g_Scene, g_GameManager)) return false;
        movementUndo = null;
        guiAttackBox.Hide();
        guiDefeated?.HideDefeated();
        UnselectArea();
        SelectArea(source);
        UpdateMovementUndoButton();
        return true;
    }

    private void AdvancePlayerMovement()
    {
        if (g_GameManager.result || g_GameManager.AIAction || g_GameManager.GetNumCountries() == 0)
        {
            playerMovement.Cancel();
            return;
        }
        playerMovement.Advance(g_Scene, g_GameManager.GetCurCountry(),
            g_GameManager.currentTurnNumMinusOne, action =>
            {
                if (captureNextMovement)
                {
                    movementUndo = new PlayerMovementUndo(g_Scene, g_GameManager,
                        g_GameManager.GetCurCountry(), action.startAreaId);
                    captureNextMovement = false;
                }
                g_GameManager.GetCurCountry().Action(action);
                movementUndo?.AcceptMove(g_GameManager.ActionRevision);
            },
            (source, target) =>
            {
                guiAttackBox.SetAttack(source, target);
                GUIManager.Instance().MoveToFront(guiAttackBox);
                guiAttackBox.Show();
            });
    }
}
