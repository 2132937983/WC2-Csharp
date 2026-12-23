using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WC2.MyraXml;

namespace WC2;

internal static class OptionsUiSelfTest
{
    internal static GUIOptions Visible()
    {
        GUIOptions Find(GUIElement node)
        {
            if (!node.IsShown) return null;
            if (node is GUIOptions options) return options;
            for (var child = node.firstChild; child != null; child = child.nextSibling) { var found = Find(child); if (found != null) return found; }
            return null;
        }
        return Find(GUIManager.Instance()) ?? throw new InvalidOperationException("No visible options page");
    }
    internal static Vector2 Center(string id)
    {
        var view = Visible().NativeSurface; view.Synchronize();
        var widget = view.RootWidget.FindChildById(id); var point = widget.ToGlobal(new Vector2(widget.Bounds.Width / 2f, widget.Bounds.Height / 2f));
        ecGraphics.Instance().WindowToLogical(point.X, point.Y, out float x, out float y); return new(x, y);
    }
    internal static void Run()
    {
        var g = ecGraphics.Instance(); var device = g.device; g.Flush();
        var saved = new CGameSettings { musicVolume = g_GameSettings.musicVolume, seVolume = g_GameSettings.seVolume, speed = g_GameSettings.speed,
            battleAnimation = g_GameSettings.battleAnimation, useNewConquestLoading = g_GameSettings.useNewConquestLoading, aiHosting = g_GameSettings.aiHosting, enhancedMovement = g_GameSettings.enhancedMovement, allAiMode = g_GameSettings.allAiMode };
        string docs = DocumentFilePath, folder = Path.GetFullPath("tools/map/review/options-myra"); Directory.CreateDirectory(folder);
        string profile = Path.Combine(folder, "isolated-profile-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(profile); SetDocumentPath(profile);
        g_GameSettings.musicVolume = 50; g_GameSettings.seVolume = 50; g_GameSettings.speed = 2;
        g_GameSettings.battleAnimation = true; g_GameSettings.useNewConquestLoading = true; g_GameSettings.aiHosting = true; g_GameSettings.enhancedMovement = false;
        bool savedForceDebug = g_GameSettings.aiForceDebug;
        g_GameSettings.aiForceDebug = false;
        g_GameSettings.allAiMode = -1;
        var countryAi = g_GameManager.allCountry.Select(c => (Country: c, Selection: c.Ai, Scenario: c.ScenarioAi)).ToArray();
        var newer = new GUIOptions(); var older = new Depr.GUIOptionsDepr();
        GUIRect screen = new(0, 0, g.screenW, g.screenH);
        newer.Init(screen); older.Init(screen);
        var view = newer.NativeSurface;
        var previousTargets = device.GetRenderTargets(); var viewport = device.Viewport;
        using var oldTarget = new RenderTarget2D(device, viewport.Width, viewport.Height);
        using var newTarget = new RenderTarget2D(device, viewport.Width, viewport.Height);
        int checks = 0, visuals = 0;
        void Check(bool condition, string reason) { if (!condition) throw new InvalidOperationException("Options check failed: " + reason); checks++; }
        T Find<T>(string id) where T : Myra.Graphics2D.UI.Widget => view.Find<T>(id);
        Vector2 Point(string id, float ratio = .5f)
        {
            view.Synchronize(); var widget = view.RootWidget.FindChildById(id);
            var point = widget.ToGlobal(new Vector2(widget.Bounds.Width * ratio, widget.Bounds.Height / 2f));
            g.WindowToLogical(point.X, point.Y, out float x, out float y); return new(x, y);
        }
        void Draw(bool old)
        {
            device.SetRenderTarget(old ? oldTarget : newTarget); g.RenderBegin();
            if (old) older.Render(); else newer.Render();
            g.RenderEnd();
        }
        bool Touch(Event.Info.TouchInfo.TOUCH_TYPE type, Vector2 point, int index = 77) => view.OnEvent(Event.Touch(type, point.X, point.Y, index));
        void Tap(string id, float ratio = .5f)
        {
            var point = Point(id, ratio); Touch(Event.Info.TouchInfo.BEGIN, point); Touch(Event.Info.TouchInfo.END, point);
            Draw(false); view.OnUpdate(0);
        }
        var begin = Event.Info.TouchInfo.BEGIN; var move = Event.Info.TouchInfo.MOVE; var end = Event.Info.TouchInfo.END;
        try
        {
            var freshSettings = new CGameSettings(); freshSettings.LoadSettings();
            Check(!freshSettings.aiHosting, "a fresh profile starts with AI hosting disabled");
            Check(newer.childCount == 1 && newer.scrollMusicVolume.parent == null, "only native surface receives control touches");
            Check(Find<LegacyCheckBox>("battleAnimation").IsChecked && Find<LegacyCheckBox>("newConquestLoading").IsChecked, "saved checkbox values reach native controls");
            for (int page = 0; page < 2; page++)
            {
                newer.SetPage(page); older.pagedList.SetPage(page);
                Draw(true); Draw(false);
                var a = new Color[oldTarget.Width * oldTarget.Height]; var b = new Color[a.Length]; oldTarget.GetData(a); newTarget.GetData(b);
                int changed = a.Zip(b).Count(pair => pair.First != pair.Second);
                if (changed > 0)
                {
                    using (var stream = File.Create(Path.Combine(folder, "old.png"))) oldTarget.SaveAsPng(stream, oldTarget.Width, oldTarget.Height);
                    using (var stream = File.Create(Path.Combine(folder, "new.png"))) newTarget.SaveAsPng(stream, newTarget.Width, newTarget.Height);
                    Log($"Options parity page {page}: {changed} changed pixels, checked={Find<LegacyCheckBox>("battleAnimation").IsChecked}");
                }
                if (page == 0)
                {
                    Check(changed == 0, "first page preserves original rendering: " + changed + " changed pixels");
                    visuals++;
                }
                else Check(!Find<LegacyCheckBox>("enhancedMovement").IsChecked,
                    "second page adds enhanced movement as an unchecked opt-in");
            }
            newer.SetPage(0);
            var slider = Find<LegacyVolumeSlider>("musicVolume");
            Tap("musicVolume", .98f); Check(slider.Value == 100, "click track end sets 100: " + slider.Value);
            var p = Point("musicVolume"); Touch(begin, p); Draw(false);
            Touch(move, new Vector2(p.X - 500, p.Y + 70)); Draw(false);
            Check(slider.Value == 0, "captured slider drag outside track clamps to zero");
            Touch(end, new Vector2(p.X - 500, p.Y + 70)); Draw(false); view.OnUpdate(0);
            Tap("soundVolume", .75f); Check(Find<LegacyVolumeSlider>("soundVolume").Value > 70, "second slider independent");
            var animation = Find<LegacyCheckBox>("battleAnimation");
            Tap("battleAnimation"); Check(!animation.IsChecked, "native checkbox toggles once");
            p = Point("newConquestLoading"); Touch(begin, p); Draw(false);
            Touch(move, new Vector2(p.X - 200, p.Y)); Touch(move, p); Touch(end, p); Draw(false); view.OnUpdate(0);
            Check(Find<LegacyCheckBox>("newConquestLoading").IsChecked, "leave-out cancelled checkbox cannot toggle on reentry");
            Tap("gameSpeed", .98f); Check(newer.selSpeed.currentLevel == 4, "speed slider selects maximum step");
            Check(g_GameSettings.musicVolume == 50 && g_GameSettings.battleAnimation, "draft edits never change live settings");
            p = Point("musicVolume"); Touch(begin, p); Draw(false); view.CancelTouch(77); Draw(false);
            Check(!slider.ImageButton.IsPressed, "system cancellation releases volume knob");
            p = Point("musicVolume", .1f);
            Tap("next"); Check(newer.Page == 1, "native next arrow changes page");
            Check(!Touch(begin, p), "page-one slider hit disappears on page two");
            Tap("aiHosting"); Check(!Find<LegacyCheckBox>("aiHosting").IsChecked, "second page checkbox works");
            Check(!Find<LegacyCheckBox>("aiForceDebug").IsChecked, "cluster debug starts disabled on both touch layouts");
            Tap("aiForceDebug");
            Check(Find<LegacyCheckBox>("aiForceDebug").IsChecked && !g_GameSettings.aiForceDebug,
                "cluster debugging remains a draft until OK");
            Check(Find<LegacyChoiceButton>("scenarioAi").Selected
                && !Find<LegacyChoiceButton>("ordinaryAi").Selected && !Find<LegacyChoiceButton>("advancedAi").Selected,
                "AI selection initially follows scenario configuration");
            Check(!view.RootWidget.FindChildById("aiPopup").Visible,
                "AI options initially occupy one closed dropdown field");
            Tap("aiMode");
            Check(view.RootWidget.FindChildById("aiPopup").Visible,
                "AI dropdown opens its three options above underlying controls");
            Draw(false);
            using (var stream = File.Create(Path.Combine(folder, "ai-dropdown.png")))
                newTarget.SaveAsPng(stream, newTarget.Width, newTarget.Height);
            Tap("aiDismiss", .05f);
            Check(!view.RootWidget.FindChildById("aiPopup").Visible && Find<LegacyChoiceButton>("scenarioAi").Selected,
                "touching outside the dropdown closes it without changing the draft");
            Tap("aiMode"); Tap("ordinaryAi");
            Check(Find<LegacyChoiceButton>("ordinaryAi").Selected && !Find<LegacyChoiceButton>("scenarioAi").Selected,
                "ordinary AI selection is mutually exclusive with scenario configuration");
            Check(!view.RootWidget.FindChildById("aiPopup").Visible && Find<LegacyChoiceButton>("aiMode").Text == "普通AI",
                "choosing an item closes the list and updates the field caption");
            Tap("aiMode"); Tap("ordinaryAi");
            Check(Find<LegacyChoiceButton>("ordinaryAi").Selected,
                "tapping the selected AI choice cannot leave all choices empty");
            Tap("enhancedMovement");
            Check(Find<LegacyCheckBox>("enhancedMovement").IsChecked && !g_GameSettings.enhancedMovement,
                "enhanced movement checkbox edits a draft without changing the live mode");
            Tap("aiMode"); Tap("advancedAi");
            Check(Find<LegacyChoiceButton>("advancedAi").Selected && !Find<LegacyChoiceButton>("ordinaryAi").Selected
                && !Find<LegacyChoiceButton>("scenarioAi").Selected && g_GameSettings.allAiMode == -1,
                "all-country advanced AI selection remains a draft until OK");
            Tap("back");
            Check(!File.Exists(Path.Combine(profile, "settings.cfg")) && g_GameSettings.aiHosting
                && g_GameSettings.allAiMode == -1 && !g_GameSettings.aiForceDebug, "back does not write or apply draft");
            Tap("ok");
            var loaded = new CGameSettings(); loaded.LoadSettings();
            Check(loaded.aiForceDebug && g_GameSettings.aiForceDebug, "OK immediately enables and persists the Android-accessible cluster view");
            Check(File.Exists(Path.Combine(profile, "settings.cfg")) && loaded.musicVolume == g_GameSettings.musicVolume && !loaded.battleAnimation && !loaded.aiHosting && loaded.speed == 4 && loaded.enhancedMovement && loaded.allAiMode == 1,
                "OK persists draft values that reload from the settings file");
            string settingsPath = Path.Combine(profile, "settings.cfg");
            byte[] settings = File.ReadAllBytes(settingsPath);
            foreach (int size in new[] { 32, 40, 44 })
            {
                File.WriteAllBytes(settingsPath, settings.Take(size).ToArray());
                var legacy = new CGameSettings();
                legacy.LoadSettings();
                Check(legacy.enhancedMovement == (size >= 44) && legacy.allAiMode == -1
                    && legacy.musicVolume == loaded.musicVolume && !legacy.aiForceDebug,
                    "older " + size + "-byte settings preserve old movement data without forcing an AI override");
            }
            BitConverter.GetBytes(1).CopyTo(settings, 36);
            File.WriteAllBytes(settingsPath, settings);
            var savedHosting = new CGameSettings(); savedHosting.LoadSettings();
            Check(savedHosting.aiHosting, "an existing saved hosting preference overrides the fresh-install default");
        }
        finally
        {
            newer.Dispose(); older.Dispose(); SetDocumentPath(docs);
            g_GameSettings.musicVolume = saved.musicVolume; g_GameSettings.seVolume = saved.seVolume; g_GameSettings.speed = saved.speed;
            g_GameSettings.battleAnimation = saved.battleAnimation; g_GameSettings.useNewConquestLoading = saved.useNewConquestLoading; g_GameSettings.aiHosting = saved.aiHosting; g_GameSettings.enhancedMovement = saved.enhancedMovement;
            g_GameSettings.allAiMode = saved.allAiMode;
            g_GameSettings.aiForceDebug = savedForceDebug;
            foreach (var entry in countryAi) { entry.Country.Ai = entry.Selection; entry.Country.ScenarioAi = entry.Scenario; }
            CCSoundBox.GetInstance().SetMusicVolume(saved.musicVolume); CCSoundBox.GetInstance().SetSEVolume(saved.seVolume);
            g.Flush(); device.SetRenderTargets(previousTargets); device.Viewport = viewport;
        }
        Log($"PASS native options: {checks} checks, {visuals} original paint variants, isolated save/reload passed");
    }
}
