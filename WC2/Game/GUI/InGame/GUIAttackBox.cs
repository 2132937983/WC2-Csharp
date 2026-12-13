using WC2.MyraXml;

namespace WC2;

/// <summary>Confirmation box shown before an attack is launched (GUIAttackBox.cpp).</summary>
public sealed class GUIAttackBox : GUIElement
{
    internal NativeBoundView NativeView { get; private set; }
    private readonly GUIElement startFlagSlot = new();
    private readonly GUIElement targetFlagSlot = new();
    private readonly GUIElement versusSlot = new();
    private readonly GUIElement startArmySlot = new();
    private readonly GUIElement targetArmySlot = new();
    private int previewDistance = -1;
    private ecImage attackArrow, projectileArrow;
    public GUIButtonEx buttonOk;
    public GUIButton buttonCancel;
    public ecImage imageAttackBoard;
    public ecImage imageStartCountry;
    public ecImage imageTargetCountry;
    public int startAreaId;
    public int targetAreaId;

    public GUIAttackBox() { }

    /// <summary>Releases the images; the native view owns both detached button visuals.</summary>
    public override void Dispose()
    {
        if (IsDisposed) return;
        imageAttackBoard = null;
        imageStartCountry = null;
        imageTargetCountry = null;
        attackArrow = projectileArrow = null;
        base.Dispose();
        NativeView = null;
        buttonOk = null;
        buttonCancel = null;
    }

    /// <summary>Initializes the board, the two flag placeholders and the OK / cancel buttons.</summary>
    public void Init(in GUIRect rectIn)
    {
        rect = rectIn;

        imageAttackBoard = new ecImage(s_TextureRes.GetImage("attack_board.png"));
        imageStartCountry = new ecImage(g_GameRes.GetFlagImage("flag_de.png"));
        imageTargetCountry = new ecImage(g_GameRes.GetFlagImage("flag_de.png"));
        // Private sprite state, borrowed atlas textures: map rendering may tint its
        // own arrow vertices, so the dialog must not reuse those mutable instances.
        attackArrow = CopyArrow(g_GameRes.imageArrowRed);
        projectileArrow = CopyArrow(g_GameRes.imageArrowYellow);

        var okButton = new GUIButtonEx();
        buttonOk = okButton;
        var buttonRect = new GUIRect(179.0f, 143.0f, 64.0f, 32.0f);
        okButton.Init("green_normal.png", "green_normal.png", buttonRect, null);
        okButton.SetImageText("buttontext_ok.png", "buttontext_ok_press.png");
        if (ecGraphics.Instance().widthMode == 3)
        {
            okButton.imagePos[0] = 11.0f;
            okButton.imagePos[1] = -5.0f;
        }
        else
        {
            okButton.imagePos[0] = 13.0f;
            okButton.imagePos[1] = 0.0f;
        }
        AddChild(okButton, true);

        buttonRect = new GUIRect(13.0f, 143.0f, 64.0f, 32.0f);
        buttonCancel = GUIManager.Instance().AddButton("buttontext_cancel.png", "buttontext_cancel_press.png", buttonRect, this, null);
        buttonCancel.SetBackground("gray_normal.png");

        NativeView = new NativeBoundView(this, "attack-confirmation");
        NativeView.Bind("ok", buttonOk);
        NativeView.Bind("cancel", buttonCancel);
        NativeView.Layout("startFlag", startFlagSlot);
        NativeView.Layout("targetFlag", targetFlagSlot);
        NativeView.Layout("versus", versusSlot);
        NativeView.Layout("startArmy", startArmySlot);
        NativeView.Layout("targetArmy", targetArmySlot);
        AddChild(NativeView, false);
        NativeView.Synchronize();
    }

    /// <summary>Button, touch and back key handling of the attack box.</summary>
    public override bool OnEvent(Event evt)
    {
        if (evt.type == Event.TOUCH)
        {
            // Myra receives control touches through the child surface. Background
            // touches are swallowed here so they cannot operate the underlying map.
            return true;
        }

        if (evt.type == Event.BACK_PRESSED && (flags & SHOWN) != 0)
        {
            OnEvent(Event.Button(buttonCancel));
            return true;
        }

        if (evt.type == Event.GUI &&
            evt.info.gui.type == Event.Info.GUIInfo.BUTTON &&
            !ReferenceEquals(evt.info.gui.ptr, buttonOk) &&
            ReferenceEquals(evt.info.gui.ptr, buttonCancel))
        {
            Hide();
        }

        return base.OnEvent(evt);
    }

    /// <summary>Draws the box, the flags of both sides and the info of the leading units.</summary>
    public override void OnRender()
    {
        NativeView.Synchronize();
        GetAbsRect(out var absRect);

        imageAttackBoard.Render(absRect.x, absRect.y);
        imageStartCountry.Render(absRect.x + startFlagSlot.rect.x, absRect.y + startFlagSlot.rect.y);

        CArea startArea = g_Scene.GetArea(startAreaId);
        CArmy startArmy = startArea?.GetArmy(0);
        if (startArmy != null)
        {
            int startLevel = startArmy.level;
            if ((startArmy.cards & (1 << (int)ARMY_CARD.COMMANDER)) != 0)
                startLevel = startArmy.country.GetCommanderLevel();

            CCountry startCountry = startArea.country;
            g_GameRes.RenderUIAttackArmy(
                startCountry.name,
                absRect.x + startArmySlot.rect.x,
                absRect.y + startArmySlot.rect.y,
                startArmy.basicAbilities.id,
                startArmy.hp,
                startArmy.GetMaxStrength(),
                startArmy.movement,
                startArmy.cards,
                startLevel,
                startCountry.alliance,
                startCountry.ai);
        }

        imageTargetCountry.Render(absRect.x + targetFlagSlot.rect.x, absRect.y + targetFlagSlot.rect.y);

        CArea targetArea = g_Scene.GetArea(targetAreaId);
        CArmy targetArmy = targetArea?.GetArmy(0);
        if (targetArmy != null)
        {
            int targetLevel = targetArmy.level;
            if ((targetArmy.cards & (1 << (int)ARMY_CARD.COMMANDER)) != 0)
                targetLevel = targetArmy.country.GetCommanderLevel();

            CCountry targetCountry = targetArea.country;
            g_GameRes.RenderUIDefendArmy(
                targetCountry.name,
                absRect.x + targetArmySlot.rect.x,
                absRect.y + targetArmySlot.rect.y,
                targetArmy.basicAbilities.id,
                targetArmy.hp,
                targetArmy.GetMaxStrength(),
                targetArmy.movement,
                targetArmy.cards,
                targetLevel,
                targetCountry.alliance,
                targetCountry.ai);
        }

        var sourceFlag = FlagBounds(startFlagSlot.rect, imageStartCountry);
        var targetFlag = FlagBounds(targetFlagSlot.rect, imageTargetCountry);
        foreach (var arrow in AttackConfirmationArrows.Build(startArea, targetArea,
                     sourceFlag, targetFlag, versusSlot.rect, previewDistance))
            AttackConfirmationArrows.Draw(arrow, absRect.x, absRect.y, attackArrow, projectileArrow);
    }

    private static ecImage CopyArrow(ecImage image) => image == null ? null
        : new ecImage(image.texture, image.textureRect);

    // Atlas flags have a hotspot; arrow tips must meet the visible flag corners,
    // rather than treating the flag's placement point as its top-left corner.
    private static GUIRect FlagBounds(GUIRect slot, ecImage flag) => new(
        slot.x - flag.textureRect.refx, slot.y - flag.textureRect.refy, flag.width, flag.height);

    /// <summary>Sets the start and target of the attack and refreshes both flags.</summary>
    public void SetAttack(int startAreaIdIn, int targetAreaIdIn)
    {
        startAreaId = startAreaIdIn;
        targetAreaId = targetAreaIdIn;

        CArea startArea = g_Scene.GetArea(startAreaIdIn);
        CArea targetArea = g_Scene.GetArea(targetAreaIdIn);
        // A modal preview does not change the map topology. Resolve the graph once
        // per target, rather than traversing a large custom map every render frame.
        previewDistance = g_Scene.GetTopologicalDistance(startAreaIdIn, targetAreaIdIn);
        NativeView.CancelTouch(-1);

        string flagName = Sprintf("flag_%s.png", startArea.country.name);
        imageStartCountry.Init(g_GameRes.GetFlagImage(flagName));

        flagName = Sprintf("flag_%s.png", targetArea.country.name);
        imageTargetCountry.Init(g_GameRes.GetFlagImage(flagName));
    }
}
