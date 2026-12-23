using WC2.MyraXml;

namespace WC2;

/// <summary>Native Myra XML settings view. Only OK commits the draft values;
/// Back delegates to the owning menu/game state without modifying settings.</summary>
public sealed class GUIOptions : GUIElement
{
    public GUIButton buttonBack, buttonOk;
    public GUIScrollBar scrollMusicVolume, scrollSEVolume;
    public GUILevelSel selSpeed;
    public ecTexture textureCommonbg, textureBoardOptions;
    public ecImage imageCommonbg, imageBoardOptions;
    public float width;
    internal NativeXmlSurface NativeSurface { get; private set; }
    internal int Page { get; private set; }
    private LegacyVolumeSlider music, sound;
    private LegacySpeedSlider speed;
    private LegacyCheckBox animation, preview, hosting, movement, forceDebug, skipAiNotices;
    private LegacyChoiceButton aiMode, scenarioAi, ordinaryAi, advancedAi;
    private Myra.Graphics2D.UI.Widget aiPopup;
    private GUIButton aiDismiss;
    private int selectedAiMode;
    private GUIButtonEx previous, next;

    public void Init(in GUIRect rectIn)
    {
        rect = rectIn; var graphics = ecGraphics.Instance(); bool tablet = graphics.widthMode == 3;
        width = tablet ? 0 : (graphics.screenW - 480f) * .5f;
        string background = tablet ? "commonbg_iPad.png" : graphics.screenW <= 480 ? "commonbg.png" : graphics.screenW <= 568 ? "commonbg-568h.png" : "commonbg-640h.png";
        textureCommonbg = graphics.LoadTexture(background);
        imageCommonbg = new ecImage(textureCommonbg, 0, 0, rect.w, rect.h);
        textureBoardOptions = graphics.LoadWEBPTexture(tablet ? "options_board_sides@2x.webp" : "options_board_sides.webp");
        imageBoardOptions = new ecImage(textureBoardOptions, 0, 0, tablet ? 1024 : 512, tablet ? 530 : 279);
        NativeSurface = new NativeXmlSurface(this, tablet ? "ui/options-tablet.xmmp" : "ui/options-phone.xmmp", () => true, true, "Native options control: ");
        AddChild(NativeSurface);
        buttonBack = NativeSurface.Button("back"); buttonBack.soundBtn = true;
        buttonOk = NativeSurface.Button("ok"); buttonOk.soundBtn = true;
        music = NativeSurface.Find<LegacyVolumeSlider>("musicVolume"); sound = NativeSurface.Find<LegacyVolumeSlider>("soundVolume");
        speed = NativeSurface.Find<LegacySpeedSlider>("gameSpeed");
        animation = NativeSurface.Find<LegacyCheckBox>("battleAnimation"); preview = NativeSurface.Find<LegacyCheckBox>("newConquestLoading"); hosting = NativeSurface.Find<LegacyCheckBox>("aiHosting");
        movement = NativeSurface.Find<LegacyCheckBox>("enhancedMovement");
        movement.IsChecked = g_GameSettings.enhancedMovement;
        forceDebug = NativeSurface.Find<LegacyCheckBox>("aiForceDebug");
        forceDebug.IsChecked = g_GameSettings.aiForceDebug;
        skipAiNotices = NativeSurface.Find<LegacyCheckBox>("skipAiNotices");
        skipAiNotices.IsChecked = g_GameSettings.skipAiNotices;
        aiMode = NativeSurface.Find<LegacyChoiceButton>("aiMode");
        advancedAi = NativeSurface.Find<LegacyChoiceButton>("advancedAi");
        scenarioAi = NativeSurface.Find<LegacyChoiceButton>("scenarioAi");
        ordinaryAi = NativeSurface.Find<LegacyChoiceButton>("ordinaryAi");
        aiPopup = NativeSurface.RootWidget.FindChildById("aiPopup");
        aiDismiss = NativeSurface.Button("aiDismiss");
        var dismissControl = NativeSurface.Control("aiDismiss");
        dismissControl.Width = (int)rect.w; dismissControl.Height = (int)rect.h;
        dismissControl.HorizontalAlignment = Myra.Graphics2D.UI.HorizontalAlignment.Left;
        dismissControl.VerticalAlignment = Myra.Graphics2D.UI.VerticalAlignment.Top;
        SelectAiMode(g_GameSettings.allAiMode);
        scrollMusicVolume = music.Original; scrollSEVolume = sound.Original; selSpeed = speed.Original;
        music.Value = g_GameSettings.musicVolume; sound.Value = g_GameSettings.seVolume;
        speed.Value = Math.Clamp(g_GameSettings.speed, 0, 4) + .5f;
        animation.IsChecked = g_GameSettings.battleAnimation; preview.IsChecked = g_GameSettings.useNewConquestLoading; hosting.IsChecked = g_GameSettings.aiHosting;
        string bg = s_TextureRes.GetImage("green_normal.png") != null ? "green_normal.png" : "buttonboard_green.png";
        var attr = s_TextureRes.GetImage(bg);
        GUIButtonEx Arrow(string id, string caption)
        {
            var visual = new GUIButtonEx(); visual.Init(bg, bg, new GUIRect(), null);
            visual.SetImageText("buttontext_" + caption + ".png", "buttontext_" + caption + "_press.png");
            var control = NativeSurface.Control(id); control.Width = (int)attr.w; control.Height = (int)attr.h;
            control.VisualOffsetX = id == "next" ? (int)attr.w - attr.w : 0;
            control.VisualOffsetY = ((int)attr.h - attr.h) * .5f;
            control.BindVisual(visual, NativeSurface); return visual;
        }
        previous = Arrow("previous", "prev"); next = Arrow("next", "next"); SetPage(0);
        Log("Options: native Myra XML loaded");
    }
    internal void SetPage(int page)
    {
        if (aiPopup != null) aiPopup.Visible = false;
        Page = Math.Clamp(page, 0, 1); NativeSurface.CancelTouch(-1);
        NativeSurface.RootWidget.FindChildById("page0").Visible = Page == 0;
        NativeSurface.RootWidget.FindChildById("page1").Visible = Page == 1;
        NativeSurface.Control("previous").Visible = Page > 0; NativeSurface.Control("next").Visible = Page == 0;
    }
    private void SelectAiMode(int mode)
    {
        selectedAiMode = mode is 0 or 1 ? mode : -1;
        scenarioAi.Selected = selectedAiMode == -1;
        ordinaryAi.Selected = selectedAiMode == 0;
        advancedAi.Selected = selectedAiMode == 1;
        aiMode.Text = selectedAiMode switch { 0 => "普通AI", 1 => "高级AI", _ => "关卡配置" };
        aiPopup.Visible = false;
    }
    private void ToggleAiPopup()
    {
        if (aiPopup.Visible) { aiPopup.Visible = false; return; }
        NativeSurface.Synchronize();
        var point = aiMode.ToGlobal(new Microsoft.Xna.Framework.Vector2(0, aiMode.Bounds.Height));
        ecGraphics.Instance().WindowToLogical(point.X, point.Y, out float x, out float y);
        GetAbsRect(out var bounds);
        var choices = NativeSurface.RootWidget.FindChildById("aiChoices");
        choices.Left = (int)(x - bounds.x);
        choices.Top = (int)Math.Min(y - bounds.y + 2, rect.h - (choices.Height ?? 0) - 36);
        aiPopup.Visible = true;
    }
    public override bool OnEvent(Event evt)
    {
        if (evt.type == Event.TOUCH) return true;
        if (evt.type == Event.BACK_PRESSED) { if (IsShown) { if (aiPopup.Visible) aiPopup.Visible = false; else OnEvent(Event.Button(buttonBack)); return true; } return false; }
        if (evt.type == Event.GUI && evt.info.gui.type == Event.Info.GUIInfo.BUTTON)
        {
            var button = evt.info.gui.ptr;
            if (button == previous) { SetPage(Page - 1); return true; }
            if (button == next) { SetPage(Page + 1); return true; }
            if (button == aiMode.Identity) { ToggleAiPopup(); return true; }
            if (button == aiDismiss) { aiPopup.Visible = false; return true; }
            if (button == scenarioAi.Identity) { SelectAiMode(-1); return true; }
            if (button == ordinaryAi.Identity) { SelectAiMode(0); return true; }
            if (button == advancedAi.Identity) { SelectAiMode(1); return true; }
            if (button == buttonOk)
            {
                g_GameSettings.musicVolume = Math.Clamp(scrollMusicVolume.GetScrollPos(), 0, 100);
                g_GameSettings.seVolume = Math.Clamp(scrollSEVolume.GetScrollPos(), 0, 100);
                CCSoundBox.GetInstance().SetMusicVolume(g_GameSettings.musicVolume);
                CCSoundBox.GetInstance().SetSEVolume(g_GameSettings.seVolume);
                g_GameSettings.speed = Math.Clamp((int)speed.Value, 0, 4);
                g_GameSettings.battleAnimation = animation.IsChecked;
                g_GameSettings.useNewConquestLoading = preview.IsChecked;
                g_GameSettings.aiHosting = hosting.IsChecked;
                g_GameSettings.enhancedMovement = movement.IsChecked;
                g_GameSettings.aiForceDebug = forceDebug.IsChecked;
                g_GameSettings.skipAiNotices = skipAiNotices.IsChecked;
                g_GameSettings.allAiMode = selectedAiMode;
                g_GameManager.ApplyAllAiMode();
                g_Scene.ResetTarget();
                g_GameSettings.SaveSettings();
                Log("Options draft committed");
            }
            else if (button != buttonBack) return true;
        }
        return base.OnEvent(evt);
    }
    public override void OnRender()
    {
        imageCommonbg?.Render(0, 0);
        bool tablet = ecGraphics.Instance().widthMode == 3;
        imageBoardOptions?.Render(width, 0, tablet ? 1024 : 480, rect.h + (tablet ? 64 : 32));
    }
    public override void Dispose()
    {
        if (IsDisposed) return;
        base.Dispose(); previous?.Dispose(); next?.Dispose();
        ecGraphics.Instance().FreeTexture(textureCommonbg); ecGraphics.Instance().FreeTexture(textureBoardOptions);
        textureCommonbg = textureBoardOptions = null;
    }
}
