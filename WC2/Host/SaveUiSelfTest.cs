using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WC2;

internal static class SaveUiSelfTest
{
    internal static void Run()
    {
        var game = g_GameManager;
        if (game.gameMode != CGameManager.CONQUEST && game.gameMode != CGameManager.CAMPAIGN)
            throw new InvalidOperationException("Start an actual campaign/conquest battle before testing saves");
        if (game.allCountry.Count == 0 || g_Scene.areaCount == 0) throw new InvalidOperationException("No running battle to save");
        var g = ecGraphics.Instance(); var device = g.device; g.Flush();
        string originalDocs = DocumentFilePath, originalLoad = game.loadFileName;
        bool originalNew = game.isNewGame;
        string prefix = game.gameMode == CGameManager.CONQUEST ? "conquest" : "game";
        string folder = Path.GetFullPath("tools/map/review/save-ui"); Directory.CreateDirectory(folder);
        string profile = Path.Combine(folder, prefix + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(profile);
        SetDocumentPath(profile);
        var previous = device.GetRenderTargets(); var viewport = device.Viewport;
        using var oldTarget = new RenderTarget2D(device, viewport.Width, viewport.Height);
        using var newTarget = new RenderTarget2D(device, viewport.Width, viewport.Height);
        GUIRect screen = new(0, 0, g.screenW, g.screenH);
        var pages = new List<GUIElement>(); int checks = 0, visuals = 0;
        void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("Save UI check failed: " + reason);
            checks++;
        }
        GUI SavePage<GUI>(bool load) where GUI : GUIElement, new()
        {
            var page = new GUI(); pages.Add(page);
            if (page is GUISave newer) newer.Init(screen, (int)game.gameMode, load);
            if (page is Depr.GUISaveDepr older) older.Init(screen, (int)game.gameMode, load);
            return page;
        }
        void Draw(GUIElement page, RenderTarget2D target)
        {
            device.SetRenderTarget(target); g.RenderBegin(); page.Render(); g.RenderEnd();
        }
        Vector2 Center(GUISave page, string id)
        {
            page.NativeSurface.Synchronize(); var control = page.NativeSurface.Control(id);
            var point = control.ToGlobal(new Vector2(control.Bounds.Width / 2f, control.Bounds.Height / 2f));
            g.WindowToLogical(point.X, point.Y, out float x, out float y); return new(x, y);
        }
        void Tap(GUISave page, string id)
        {
            var p = Center(page, id);
            page.NativeSurface.OnEvent(Event.Touch(Event.Info.TouchInfo.BEGIN, p.X, p.Y, 77));
            page.NativeSurface.OnEvent(Event.Touch(Event.Info.TouchInfo.END, p.X, p.Y, 77));
            Draw(page, newTarget); page.NativeSurface.OnUpdate(0);
        }
        try
        {
            var empty = SavePage<GUISave>(true);
            Check(empty.saveItem.All(item => !item.IsEnabled), "load mode disables all empty slots");
            Tap(empty, "slot0"); Check(empty.selectedItem == -1, "disabled empty slot cannot be selected");
            var saving = SavePage<GUISave>(false);
            Draw(saving, newTarget);
            Check(saving.childCount == 1 && saving.saveItem.All(item => item.parent == null), "native surface owns slot input");
            Check(saving.saveItem.Take(6).All(item => item.IsEnabled) && !saving.saveItem[6].IsEnabled, "manual slots writable, autosave protected");
            Tap(saving, "slot6"); Check(saving.selectedItem == -1, "autosave slot cannot be manually overwritten");
            Tap(saving, "slot0"); Check(saving.selectedItem == 0 && saving.saveItem[0].selected, "native click selects manual slot");
            Tap(saving, "back"); Check(!File.Exists(Path.Combine(profile, prefix + "0.sav")), "Back creates no save file");
            Tap(saving, "ok");
            string manual = prefix + "0.sav", automatic = prefix + "6.sav";
            Check(File.Exists(Path.Combine(profile, manual)), "OK wrote an actual running-game manual save");
            game.SaveGame(automatic);
            Check(File.Exists(Path.Combine(profile, automatic)), "engine wrote an actual autosave-format file");
            var manualHeader = new SaveHeader(); var autoHeader = new SaveHeader();
            Check(game.GetSaveHeader(manual, manualHeader) && game.GetSaveHeader(automatic, autoHeader), "both save headers parse through production reader");
            Check(new FileInfo(Path.Combine(profile, manual)).Length > 188 && manualHeader.areaCount > 0 && manualHeader.countryCount > 0,
                "save includes countries and areas, not a synthetic header");
            var loading = SavePage<GUISave>(true); var reference = SavePage<Depr.GUISaveDepr>(true);
            Check(loading.saveItem[0].IsEnabled && loading.saveItem[6].IsEnabled && !loading.saveItem[1].IsEnabled, "only actual saved slots load");
            Check(!string.IsNullOrWhiteSpace(loading.saveItem[0].textName.Text) && loading.saveItem[0].FullName == loading.saveItem[6].FullName,
                "manual and autosave show the same actual level name");
            for (int selected = -1; selected < 7; selected += selected < 0 ? 1 : 6)
            {
                loading.SelItem(selected); reference.SelItem(selected);
                for (int phase = 0; phase < 2; phase++)
                {
                    if (phase == 1) { loading.OnUpdate(.3f); foreach (var item in reference.saveItem) item.OnUpdate(.3f); }
                    Draw(reference, oldTarget); Draw(loading, newTarget);
                    var a = new Color[oldTarget.Width * oldTarget.Height]; var b = new Color[a.Length]; oldTarget.GetData(a); newTarget.GetData(b);
                    int changed = a.Zip(b).Count(pair => pair.First != pair.Second);
                    if (changed > 0)
                    {
                        using (var f = File.Create(Path.Combine(folder, "old.png"))) oldTarget.SaveAsPng(f, oldTarget.Width, oldTarget.Height);
                        using (var f = File.Create(Path.Combine(folder, "new.png"))) newTarget.SaveAsPng(f, newTarget.Width, newTarget.Height);
                        Log("Save rectangles " + string.Join(";", reference.saveItem.Select((item, i) => item.GetAbsRect() + "/" + loading.saveItem[i].rect)));
                    }
                    Check(changed == 0, $"selection {selected}, flash {phase}: {changed} changed pixels"); visuals++;
                }
            }
            var first = loading.NativeSurface.Control("slot0");
            var point = Center(loading, "slot0");
            loading.NativeSurface.OnEvent(Event.Touch(Event.Info.TouchInfo.BEGIN, point.X, point.Y, 77)); Draw(loading, newTarget);
            loading.NativeSurface.CancelTouch(77); Draw(loading, newTarget); loading.NativeSurface.OnUpdate(0);
            Check(!first.IsPressed && loading.selectedItem == 6, "system cancellation does not change selected save");
            Tap(loading, "slot0"); Tap(loading, "slot6");
            Check(loading.selectedItem == 6 && loading.saveItem.Count(item => item.selected) == 1, "selection remains exclusive across manual/auto");
            int countries = game.allCountry.Count, areas = g_Scene.areaCount, turn = game.currentTurnNumMinusOne;
            string firstCountry = game.allCountry[0].name;
            int firstMoney = game.allCountry[0].money, armyCount = g_Scene.areaList.Sum(area => area.armyCount);
            Tap(loading, "ok"); Check(game.loadFileName == automatic, "load selection passes the actual auto file to game loader");
            game.currentTurnNumMinusOne += 123;
            game.allCountry[0].money += 789;
            game.RealLoadGame(automatic);
            Check(game.currentTurnNumMinusOne == turn && game.allCountry.Count == countries && g_Scene.areaCount == areas && game.allCountry[0].name == firstCountry &&
                game.allCountry[0].money == firstMoney && g_Scene.areaList.Sum(area => area.armyCount) == armyCount,
                "full autosave restores real turn, countries and area state");
            game.LoadGame(manual); game.currentTurnNumMinusOne += 456; game.RealLoadGame(manual);
            Check(game.currentTurnNumMinusOne == turn && game.allCountry.Count == countries && g_Scene.areaCount == areas && game.allCountry[0].money == firstMoney,
                "full manual save restores real game state");
            Log($"PASS actual save roundtrip: {prefix}, {countries} countries / {areas} areas, isolated files at {profile}");
        }
        finally
        {
            foreach (var page in pages) page.Dispose();
            game.loadFileName = originalLoad; game.isNewGame = originalNew; SetDocumentPath(originalDocs);
            g.Flush(); device.SetRenderTargets(previous); device.Viewport = viewport;
        }
        Log($"PASS native save UI: {checks} checks, {visuals} original paint variants, {prefix}");
    }
}
