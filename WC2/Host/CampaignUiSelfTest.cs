using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WC2;

internal static class CampaignUiSelfTest
{
    private static GUIMainMenu Menu => ((CMenuState)CStateManager.Instance().GetStatePtr(MENU)).guiMainMenu;
    internal static Vector2 Center(string id)
    {
        var view = Menu.nativeCampaign; view.Synchronize(); var control = view.Control(id);
        var point = control.ToGlobal(new Vector2(control.Bounds.Width / 2f, control.Bounds.Height / 2f));
        ecGraphics.Instance().WindowToLogical(point.X, point.Y, out float x, out float y); return new(x, y);
    }
    internal static void Run()
    {
        var menu = Menu; var g = ecGraphics.Instance(); var device = g.device; g.Flush();
        bool wide = g.widthMode == 3; float center = wide ? 0 : menu.xCenter;
        var oldPage = new GUIElement { rect = menu.guiSelCampaigns.rect };
        var reference = new List<GUIButton>();
        string[] art = { "axis", "allies", "wto", "nato" };
        for (int i = 0; i < 4; i++)
        {
            var button = new GUIButton();
            button.Init("button_" + art[i] + ".png", "button_" + art[i] + ".png",
                new GUIRect(wide ? (i % 2 == 0 ? 80 : 530) : center + (i % 2 == 0 ? 24 : 249),
                    (wide ? 328 : 113) + i / 2 * (wide ? 154 : 77), wide ? 410 : 205, wide ? 138 : 69), null);
            button.SetTextImage("m_buttontext_" + art[i] + ".png"); button.greyEnable = true;
            oldPage.AddChild(button); reference.Add(button);
        }
        var load = new GUIButton(); load.Init("m_buttontext_load.png", "m_buttontext_load_press.png",
            wide ? new(448, 688, 128, 64) : new(center + 208, 280, 64, 32), null);
        load.SetBackground(wide ? "blue_big.png" : "blue_normal.png"); oldPage.AddChild(load); reference.Add(load);
        var back = new GUIButton(); back.Init("buttontext_back.png", "buttontext_back_press.png",
            wide ? new(0, 730, 40, 38) : new(0, 290, 32, 30), null);
        back.SetBackground("buttonboard_gray.png"); oldPage.AddChild(back); reference.Add(back);
        var ids = new[] { "chapter0", "chapter1", "chapter2", "chapter3", "load", "back" };
        var previous = device.GetRenderTargets(); var viewport = device.Viewport;
        using var original = new RenderTarget2D(device, viewport.Width, viewport.Height);
        using var native = new RenderTarget2D(device, viewport.Width, viewport.Height);
        int checks = 0;
        void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("Campaign UI check failed: " + reason);
            checks++;
        }
        void Draw(RenderTarget2D target, bool old)
        {
            device.SetRenderTarget(target); g.RenderBegin(); g.RenderRect(0, 0, g.screenW, g.screenH, 0xffb4d5e7);
            if (old) oldPage.Render(); else menu.guiSelCampaigns.Render();
            g.RenderEnd();
        }
        try
        {
            Check(menu.guiSelCampaigns.IsShown && menu.lastPressed == 0, "campaign finished sliding");
            Check(menu.guiSelCampaigns.childCount == 1 && menu.buttonCampaigns.All(b => b.parent == null), "native surface owns all chapter input");
            for (int variant = -1; variant < 7; variant++)
            {
                for (int i = 0; i < 6; i++) { reference[i].iPressedDown = i == variant ? 1 : 0; menu.nativeCampaign.Control(ids[i]).IsPressed = i == variant; }
                var lockMarks = new List<GUIImage>();
                if (variant == 6)
                    foreach (int i in new[] { 2, 3 })
                        foreach (var button in new[] { reference[i], menu.buttonCampaigns[i] })
                        {
                            var mark = new GUIImage(); mark.Init("mark_locked.png", wide ? new(300, 70, 1, 1) : new(150, 35, 1, 1));
                            Check(mark.image != null, "original chapter lock atlas exists");
                            button.AddChild(mark); button.greyValue = .7f; lockMarks.Add(mark);
                        }
                Draw(original, true); Draw(native, false);
                var a = new Color[original.Width * original.Height]; var b = new Color[a.Length]; original.GetData(a); native.GetData(b);
                int changed = a.Zip(b).Count(pair => pair.First != pair.Second);
                if (changed > 0)
                {
                    string path = Path.GetFullPath("tools/map/review/campaign-ui"); Directory.CreateDirectory(path);
                    using (var f = File.Create(Path.Combine(path, "old.png"))) original.SaveAsPng(f, original.Width, original.Height);
                    using (var f = File.Create(Path.Combine(path, "new.png"))) native.SaveAsPng(f, native.Width, native.Height);
                    Log("Campaign rectangles " + string.Join(";", reference.Select((button, i) => button.rect + "/" + menu.nativeCampaign.Button(ids[i]).rect)));
                }
                foreach (var mark in lockMarks) { if (mark.parent is GUIButton button) button.greyValue = 1; mark.Dispose(); }
                Check(changed == 0, "visual " + variant + ": " + changed + " changed pixels");
            }
            foreach (var id in ids) menu.nativeCampaign.Control(id).IsPressed = false;
            int clicks = 0; var first = menu.nativeCampaign.Control("chapter0");
            void Click(object sender, Myra.Events.MyraEventArgs args) => clicks++;
            first.Click += Click;
            try
            {
                var point = Center("chapter0");
                bool Touch(Event.Info.TouchInfo.TOUCH_TYPE kind) => menu.nativeCampaign.OnEvent(Event.Touch(kind, point.X, point.Y, 77));
                Touch(Event.Info.TouchInfo.BEGIN); Touch(Event.Info.TouchInfo.END); Draw(native, false);
                Check(clicks == 1, "one-frame host tap reaches native chapter exactly once"); menu.nativeCampaign.CancelTouch(-1);
                var warning = new GUILockedWarning(); warning.Init(wide ? new(0, 0, 444, 252) : new(0, 0, 222, 126));
                GUIManager.Instance().AddChild(warning, false); warning.Center();
                try { Check(!Touch(Event.Info.TouchInfo.BEGIN), "legacy locked warning blocks native chapters"); }
                finally { warning.Dispose(); }
                int last = menu.lastPressed; menu.lastPressed = 4;
                try { Check(!Touch(Event.Info.TouchInfo.BEGIN), "slide-out refuses input"); }
                finally { menu.lastPressed = last; }
            }
            finally { first.Click -= Click; menu.nativeCampaign.CancelTouch(-1); }
        }
        finally
        {
            foreach (var id in ids) menu.nativeCampaign.Control(id).IsPressed = false;
            oldPage.Dispose(); g.Flush(); device.SetRenderTargets(previous); device.Viewport = viewport;
        }
        Log($"PASS native campaign: {checks} checks, 8 visual variants, 0 changed pixels ({(wide ? "tablet" : "phone")})");
    }

    internal static void SaveNames()
    {
        var g = ecGraphics.Instance(); bool wide = g.widthMode == 3; float factor = wide ? 2 : 1;
        var page = new GUISave(); page.Init(new GUIRect(0, 0, g.screenW, g.screenH), (int)CGameManager.CONQUEST, true);
        const string key = "conquest name 11";
        bool had = g_StringTable.table.TryGetValue(key, out string prior);
        var previous = g.device.GetRenderTargets(); var viewport = g.device.Viewport;
        using var target = new RenderTarget2D(g.device, viewport.Width, viewport.Height); int checks = 0;
        try
        {
            foreach (var name in new[] { "Operation Overlord - Normandy and the Liberation of Western Europe 1944", "D-Day / Normandy", "世界大战：诺曼底登陆与西欧解放的漫长征服战役", new string('W', 700) })
            {
                g_StringTable.table[key] = name;
                foreach (int index in new[] { 0, 6 })
                {
                    var slot = page.saveItem[index]; slot.SetInfo("gb", (int)CGameManager.CONQUEST, 0, 10, 2026, 12, 7, 12, 30, index == 6); slot.SetEnable(true);
                    if (slot.textName.GetStringWidth(0, true) * slot.NameScale > slot.NameBounds.w + .1f || slot.textName.GetHeight() * slot.NameScale > slot.NameBounds.h + .1f)
                        throw new InvalidOperationException("Save name exceeds its box: " + index);
                    if (slot.FullName != name) throw new InvalidOperationException("Truncation changed the full name"); checks++;
                }
            }
            g_StringTable.table.Remove(key);
            page.saveItem[6].SetInfo("gb", (int)CGameManager.CONQUEST, 0, 10, 2026, 12, 7, 12, 30, true);
            if (string.IsNullOrWhiteSpace(page.saveItem[6].textName.Text)) throw new InvalidOperationException("Missing conquest name still blank"); checks++;
            g_StringTable.table[key] = "Operation Overlord - Normandy and the Liberation of Western Europe 1944";
            foreach (int index in new[] { 0, 6 }) page.saveItem[index].SetInfo("gb", (int)CGameManager.CONQUEST, 0, 10, 2026, 12, 7, 12, 30, index == 6);
            g.device.SetRenderTarget(target); g.RenderBegin(); page.Render(); g.RenderEnd();
            string folder = Path.GetFullPath("tools/map/review/campaign-ui"); Directory.CreateDirectory(folder);
            using var stream = File.Create(Path.Combine(folder, wide ? "save-names-tablet.png" : "save-names-phone.png")); target.SaveAsPng(stream, target.Width, target.Height);
        }
        finally
        {
            if (had) g_StringTable.table[key] = prior; else g_StringTable.table.Remove(key);
            page.Dispose(); g.Flush(); g.device.SetRenderTargets(previous); g.device.Viewport = viewport;
        }
        Log($"PASS save name layout: {checks} checks ({(wide ? "tablet" : "phone")})");
    }
}
