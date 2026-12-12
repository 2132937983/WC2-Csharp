using WC2.MyraXml;

namespace WC2;

/// <summary>Save / load page with seven slots (GUISave.cpp).</summary>
public sealed class GUISave : GUIElement
{
    internal NativeXmlSurface NativeSurface { get; private set; }
    public GUIButton buttonBack;
    public GUIButton buttonOk;
    public GUISaveItem[] saveItem = new GUISaveItem[7];
    public ecTexture textureCommonBg;
    public ecImage imageCommonBg;
    public int gameMode;
    public bool load;
    private bool playground;
    public int selectedItem;

    public GUISave() { }

    /// <summary>Releases the native child surface, detached slot visuals, background and flag atlas.</summary>
    public override void Dispose()
    {
        if (IsDisposed) return;
        base.Dispose();
        foreach (var item in saveItem) item?.Dispose();
        imageCommonBg = null;

        if (textureCommonBg != null)
        {
            ecGraphics.Instance().FreeTexture(textureCommonBg);
            textureCommonBg = null;
        }

        bool useHdFlags = ecGraphics.Instance().widthMode == 3 || g_contenscalefactor == 2.0f;
        s_TextureRes.UnloadRes(useHdFlags ? "flag_hd.xml" : "flag.xml");
    }

    /// <summary>Initializes the save or load page and reads the headers of the seven slots.</summary>
    public void Init(in GUIRect rectIn, int gameModeIn, bool isLoad)
    {
        ecGraphics graphics = ecGraphics.Instance();
        playground=g_GameManager.IsPlayground;
        bool wideLayout = graphics.widthMode == 3;
        bool useHdFlags = wideLayout || g_contenscalefactor == 2.0f;
        s_TextureRes.LoadRes(useHdFlags ? "flag_hd.xml" : "flag.xml", !wideLayout && useHdFlags);

        rect = rectIn;
        gameMode = gameModeIn;
        load = isLoad;

        string backgroundName;
        if (wideLayout) backgroundName = "commonbg_iPad.png";
        else if (graphics.screenW <= 480) backgroundName = "commonbg.png";
        else if (graphics.screenW <= 568) backgroundName = "commonbg-568h.png";
        else backgroundName = "commonbg-640h.png";

        textureCommonBg = graphics.LoadTexture(backgroundName);
        imageCommonBg = new ecImage(textureCommonBg, 0.0f, 0.0f, rect.w, rect.h);

        NativeSurface = new NativeXmlSurface(this, wideLayout ? "ui/save-tablet.xmmp" : "ui/save-phone.xmmp",
            () => true, true, "Native save control: ");
        AddChild(NativeSurface);
        buttonBack = NativeSurface.Button("back"); buttonBack.soundBtn = true;
        buttonOk = NativeSurface.Button("ok"); buttonOk.soundBtn = true;
        for (int index = 0; index < 7; index++)
        {
            var control = NativeSurface.Control("slot" + index);
            var itemRect = new GUIRect(0, 0, control.Width.Value, control.Height.Value);
            saveItem[index] = new GUISaveItem();
            saveItem[index].Init(itemRect, index == 6 ? "btnsaveback2.png" : "btnsaveback1.png");
            saveItem[index].SetEnable(false);
            control.BindVisual(saveItem[index], NativeSurface);
        }

        var saveHeader = new SaveHeader();
        for (int index = 0; index < 7; ++index)
        {
            string saveName = gameMode == (int)CGameManager.CONQUEST
                ? Sprintf("conquest%d.sav", index)
                : Sprintf("game%d.sav", index);

            if (!g_GameManager.GetSaveHeader(saveName, saveHeader)) continue;

            string countryName = saveHeader.playerCountryName[0];
            if (saveHeader.gameMode == (int)CGameManager.MULTIPLAYER)
                countryName = Sprintf("%dv%d", 1, 1);

            saveItem[index].SetInfo(countryName,
                                    saveHeader.gameMode,
                                    saveHeader.campaignSeriesId,
                                    saveHeader.campaignLevelId,
                                    saveHeader.year,
                                    saveHeader.month,
                                    saveHeader.day,
                                    saveHeader.hour,
                                    saveHeader.min,
                                    index == 6);
            saveItem[index].SetEnable(true);
        }

        if (!isLoad)
        {
            for (int index = 0; index < 6; ++index)
                saveItem[index].SetEnable(true);
            saveItem[6].SetEnable(false);
        }

        for (int index = 0; index < 7; index++) NativeSurface.Control("slot" + index).Enabled = saveItem[index].IsEnabled;
        selectedItem = -1;
        Log("Save/load: native Myra XML loaded");
    }

    /// <summary>Selects the slot and deselects the others; the selected item moves to the front so its highlight is not covered.</summary>
    public void SelItem(int index)
    {
        selectedItem = index;
        for (int itemIndex = 0; itemIndex < 7; ++itemIndex)
        {
            GUISaveItem item = saveItem[itemIndex];
            if (itemIndex == index)
            {
                item.selected = true;
                NativeSurface.Control("slot" + itemIndex).ZIndex = 1;
            }
            else
            {
                item.selected = false;
                NativeSurface.Control("slot" + itemIndex).ZIndex = 0;
            }
        }
    }

    /// <summary>Back, slot selection and OK of the save / load page.</summary>
    public override bool OnEvent(Event evt)
    {
        switch (evt.type)
        {
            case Event.TOUCH:
                base.OnEvent(evt);
                return true;

            case Event.BACK_PRESSED:
                if ((flags & SHOWN) != 0)
                {
                    OnEvent(Event.Button(buttonBack));
                    return true;
                }
                break;

            case Event.GUI:
                if (evt.info.gui.type == Event.Info.GUIInfo.BUTTON)
                {
                    for (int index = 0; index < 7; ++index)
                    {
                        if (ReferenceEquals(evt.info.gui.ptr, saveItem[index]))
                        {
                            SelItem(index);
                            break;
                        }
                    }

                    if (ReferenceEquals(evt.info.gui.ptr, buttonOk))
                    {
                        int maxSlot = load ? 6 : 5;
                        if (selectedItem < 0 || selectedItem > maxSlot) return true;

                        string saveName = gameMode == (int)CGameManager.CONQUEST
                            ? Sprintf("conquest%d.sav", selectedItem)
                            : Sprintf("game%d.sav", selectedItem);

                        if (load)
                        {
                            var saveHeader = new SaveHeader();
                            g_GameManager.GetSaveHeader(saveName, saveHeader);
                            g_GameManager.LoadGame(playground?"playground/"+saveName:saveName);
                        }
                        else
                        {
                            g_GameManager.SaveGame(saveName);
                        }
                    }
                }
                break;

            default:
                break;
        }

        return base.OnEvent(evt);
    }

    public override void OnUpdate(float dt)
    {
        foreach (var item in saveItem) item?.OnUpdate(dt);
    }

    /// <summary>Draws the full screen background.</summary>
    public override void OnRender()
    {
        for (int index = 0; index < saveItem.Length; index++)
            NativeSurface.Control("slot" + index).Enabled = saveItem[index].IsEnabled;
        imageCommonBg.Render(0.0f, 0.0f);
    }
}
