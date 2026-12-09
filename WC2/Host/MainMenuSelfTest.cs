using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WC2;

/// <summary>Compare the migrated strip with the saved original menu shape,
/// rendering real original buttons against native XML leaves on the GPU.</summary>
internal static class MainMenuSelfTest
{
    internal static void Run()
    {
        var state = (CMenuState)CStateManager.Instance().GetStatePtr(MENU);
        var menu = state.guiMainMenu;
        var graphics = ecGraphics.Instance(); var device = graphics.device; graphics.Flush();
        bool tablet = graphics.widthMode == 3;
        var reference = new Depr.GUIMainMenuDepr();
        reference.guiMainButton = new GUIImage { rect = menu.guiMainButton.rect };
        var oldButtons = new List<GUIButton>();
        string[] ids = { "campaign", "conquest", "tutorial", "commander", "options", "editor", "quit" };
        string[] art = { "campaign", "conquest", "tutorials", "commander", "options", "editor", "quitgame" };
        for (int i = 0; i < ids.Length; i++)
        {
            var button = new GUIButton();
            button.Init("button_mainmenu.png", "button_mainmenu.png",
                new GUIRect(0, (tablet ? 203 : 61) + i * (tablet ? 80 : 37), tablet ? 214 : 107, tablet ? 66 : 33), null);
            button.SetTextImage("m_buttontext_" + art[i] + ".png"); button.greyEnable = true;
            reference.guiMainButton.AddChild(button); oldButtons.Add(button);
        }
        var previous = device.GetRenderTargets(); var viewport = device.Viewport;
        using var original = new RenderTarget2D(device, viewport.Width, viewport.Height);
        using var migrated = new RenderTarget2D(device, viewport.Width, viewport.Height);
        int checks = 0;
        void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("Native menu check failed: " + reason);
            checks++;
        }
        void Draw(RenderTarget2D target, bool old)
        {
            device.SetRenderTarget(target); graphics.RenderBegin();
            graphics.RenderRect(0, 0, graphics.screenW, graphics.screenH, 0xffb4d5e7);
            if (old) reference.guiMainButton.Render(); else menu.guiMainButton.Render();
            graphics.RenderEnd();
        }
        try
        {
            Check(menu.lastPressed == 0, "menu finished sliding");
            Check(menu.guiMainButton.childCount == 1 && menu.guiMainButton.firstChild == menu.nativeEntries,
                "entry strip has one native surface and no legacy touch buttons");
            Check(menu.buttonCampaign == menu.nativeEntries.Button("campaign") &&
                menu.buttonOptions == menu.nativeEntries.Button("options"), "existing gameplay references use native payloads");
            foreach (var id in ids)
                Check(menu.nativeEntries.Button(id).parent == null, "detached original payload: " + id);
            for (int variant = -1; variant < ids.Length; variant++)
            {
                for (int i = 0; i < ids.Length; i++)
                {
                    oldButtons[i].iPressedDown = i == variant ? 1 : 0;
                    menu.nativeEntries.Control(ids[i]).IsPressed = i == variant;
                }
                Draw(original, true); Draw(migrated, false);
                var a = new Color[original.Width * original.Height]; var b = new Color[a.Length];
                original.GetData(a); migrated.GetData(b);
                int changed = a.Zip(b).Count(pair => pair.First != pair.Second);
                if (changed != 0)
                {
                    string folder = Path.GetFullPath("tools/map/review/main-menu"); Directory.CreateDirectory(folder);
                    using (var stream = File.Create(Path.Combine(folder, "parity-original.png"))) original.SaveAsPng(stream, original.Width, original.Height);
                    using (var stream = File.Create(Path.Combine(folder, "parity-native.png"))) migrated.SaveAsPng(stream, migrated.Width, migrated.Height);
                    Log("Main menu parity original/native rectangles: " + string.Join("; ", ids.Select((id, i) => oldButtons[i].GetAbsRect() + "/" + menu.nativeEntries.Button(id).GetAbsRect())));
                }
                Check(changed == 0, "original menu strip pixel parity variant " + variant + ": " + changed);
            }
            foreach (var id in ids) menu.nativeEntries.Control(id).IsPressed = false;
            var options = menu.nativeEntries.Control("options");
            int downs = 0, ups = 0, clicks = 0;
            void Down(object sender, Myra.Events.MyraEventArgs args) => downs++;
            void Up(object sender, Myra.Events.MyraEventArgs args) => ups++;
            void Click(object sender, Myra.Events.MyraEventArgs args) => clicks++;
            options.TouchDown += Down; options.TouchUp += Up; options.Click += Click;
            try
            {
                var position = menu.nativeEntries.Button("options").rect;
                float x = position.x + position.w / 2, y = position.y + position.h / 2;
                bool Touch(Event.Info.TouchInfo.TOUCH_TYPE type) => menu.nativeEntries.OnEvent(Event.Touch(type, x, y, 77));
                Check(Touch(Event.Info.TouchInfo.BEGIN) && Touch(Event.Info.TouchInfo.END), "host queue accepts fast down/up pair");
                Draw(migrated, false);
                Check(downs == 1 && ups == 1 && clicks == 1, "native Myra touch and click events survive one-frame tap without hardware polling");
                menu.nativeEntries.CancelTouch(-1);
                Touch(Event.Info.TouchInfo.BEGIN); Draw(migrated, false);
                Check(downs == 2 && options.IsPressed, "held host touch enters native pressed state");
                menu.nativeEntries.CancelTouch(77); Draw(migrated, false);
                Check(!options.IsPressed && clicks == 1, "system cancellation releases native touch without click");
            }
            finally
            {
                options.TouchDown -= Down; options.TouchUp -= Up; options.Click -= Click;
                menu.nativeEntries.CancelTouch(-1);
            }
        }
        finally
        {
            foreach (var id in ids) menu.nativeEntries.Control(id).IsPressed = false;
            // Only dispose the test strip: reference.Dispose would unload the live shared atlases.
            reference.guiMainButton.Dispose();
            graphics.Flush(); device.SetRenderTargets(previous); device.Viewport = viewport;
        }
        Log($"PASS native main menu: {checks} checks, 8 visual variants, 0 changed pixels ({(tablet ? "tablet" : "phone")})");
    }
}
