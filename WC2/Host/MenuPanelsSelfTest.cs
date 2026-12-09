using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WC2.MyraXml;

namespace WC2;

/// <summary>Production page input and original GPU paint comparisons. Commander
/// upgrades use an isolated profile and restore every changed global field.</summary>
internal static class MenuPanelsSelfTest
{
    private static CMenuState Menu => (CMenuState)CStateManager.Instance().GetStatePtr(MENU);
    internal static Vector2 Center(string page, string id)
    {
        NativeXmlSurface view = page switch {
            "main" => Menu.guiMainMenu.nativeEntries,
            "commander" => Menu.guiCommander.NativeView,
            "battle" => Menu.guiSelBattle.NativeView,
            "country" => Menu.guiSelCountry.NativeView,
            "battle-list" => Menu.guiSelBattle.guiBattleList.NativeSurface,
            "country-list" => Menu.guiSelCountry.guiCountryList.NativeSurface,
            "battle-intro" => Menu.guiSelBattle.guiBattleIntro.NativeView,
            "conquest-intro" => Menu.guiSelCountry.guiConquestIntro.NativeView,
            "country-intro" => Menu.guiSelCountry.guiCountryIntro.NativeView,
            _ => throw new ArgumentException(page) };
        return Center(view, id);
    }
    private static Vector2 Center(NativeXmlSurface view, string id)
    {
        view.Synchronize(); var row = view.Control(id);
        var point = row.ToGlobal(new Vector2(row.Bounds.Width / 2f, row.Bounds.Height / 2f));
        ecGraphics.Instance().WindowToLogical(point.X, point.Y, out float x, out float y);
        return new(x, y);
    }
    internal static void Run(string kind)
    {
        var g = ecGraphics.Instance(); var device = g.device; g.Flush();
        var previous = device.GetRenderTargets(); var viewport = device.Viewport;
        using var before = new RenderTarget2D(device, viewport.Width, viewport.Height);
        using var after = new RenderTarget2D(device, viewport.Width, viewport.Height);
        GUIRect screen = new(0, 0, g.screenW, g.screenH);
        GUIElement old = null, page = null; int checks = 0, visuals = 0;
        string docs = DocumentFilePath;
        int level = g_Commander.level, medal = g_Commander.medal;
        bool canSave = g_Commander.canSave; int[] warMedals = g_Commander.warMedal.ToArray();
        void Check(bool ok, string text)
        {
            if (!ok) throw new InvalidOperationException("Menu panels check failed: " + kind + " / " + text);
            checks++;
        }
        void Draw(GUIElement root, RenderTarget2D target)
        {
            device.SetRenderTarget(target); g.RenderBegin();
            g.RenderRect(0, 0, g.screenW, g.screenH, 0xffb4d5e7);
            root.Render(); g.RenderEnd();
        }
        void Compare(string label)
        {
            Draw(old, before); Draw(page, after);
            var a = new Color[before.Width * before.Height]; var b = new Color[a.Length];
            before.GetData(a); after.GetData(b); int changed = a.Zip(b).Count(p => p.First != p.Second);
            if (changed != 0)
            {
                if (page is GUISelBattle battle)
                    Log("Native battle clip: " + battle.guiBattleList.NativeSurface.Control("row0").LastClip);
                if (page is GUISelCountry country)
                    Log("Native country clip: " + country.guiCountryList.NativeSurface.Control("row0").LastClip);
                string folder = Path.GetFullPath("tools/map/review/menu-panels"); Directory.CreateDirectory(folder);
                using (var f = File.Create(Path.Combine(folder, kind + "-old.png"))) before.SaveAsPng(f, before.Width, before.Height);
                using (var f = File.Create(Path.Combine(folder, kind + "-new.png"))) after.SaveAsPng(f, after.Width, after.Height);
            }
            Check(changed == 0, label + ": " + changed + " changed pixels"); visuals++;
        }
        void Tap(NativeXmlSurface view, string id)
        {
            var p = Center(view, id);
            view.OnEvent(Event.Touch(Event.Info.TouchInfo.BEGIN, p.X, p.Y, 77));
            view.OnEvent(Event.Touch(Event.Info.TouchInfo.END, p.X, p.Y, 77));
            Draw(page, after); view.OnUpdate(0);
        }
        void Cancel(NativeXmlSurface view, string id)
        {
            var p = Center(view, id);
            view.OnEvent(Event.Touch(Event.Info.TouchInfo.BEGIN, p.X, p.Y, 77));
            Draw(page, after); view.CancelTouch(77);
            view.OnEvent(Event.Touch(Event.Info.TouchInfo.END, p.X, p.Y, 77));
            Draw(page, after); view.OnUpdate(0);
        }
        void CheckBuyMedals(NativeBoundView view)
        {
            var sink = new EventSink(); sink.AddChild(page);
            try
            {
                Tap(view, "buyMedals");
                Check(sink.BuyRequests == 1, "native buy button retains GUIMedal OTHER/13 routing");
            }
            finally { sink.RemoveChild(page); sink.Dispose(); }
        }
        try
        {
            if (kind == "commander")
            {
                var a = new Depr.GUICommanderDepr(); old = a; a.Init(screen);
                var b = new GUICommander(); page = b; b.Init(screen);
                Compare("initial");
                CheckBuyMedals(b.NativeView);
                Check(b.buttonBack.parent == null && b.guiWarMedal.All(m => m.parent == null), "native input owns detached buttons");
                for (int i = 0; i < 7; i++)
                {
                    a.SelectedMedal(i); b.SelectedMedal(i); Compare("selection " + i);
                }
                b.SelectedMedal(6); Cancel(b.NativeView, "medal0");
                Check(b.warMedal == 6, "cancelled medal tap preserves selection");
                Tap(b.NativeView, "medal0"); Check(b.warMedal == 0, "native war medal selection");
                Tap(b.NativeView, "rank"); Check(b.warMedal == 6, "native rank selection");
                SetDocumentPath(Path.GetFullPath("tools/map/review/menu-panels/commander-" + Guid.NewGuid().ToString("N")));
                Directory.CreateDirectory(DocumentFilePath);
                g_Commander.canSave = true; g_Commander.level = 0; g_Commander.medal = 100;
                Array.Clear(g_Commander.warMedal); b.SelectedMedal(6);
                Tap(b.NativeView, "upgrade"); Check(g_Commander.level == 1 && g_Commander.medal == 95, "actual rank upgrade and cost");
                b.SelectedMedal(0); int cost = g_Commander.GetNeedUpgradeMedal((WARMEDAL_ID)0);
                int money = g_Commander.medal;
                Tap(b.NativeView, "upgrade"); Check(g_Commander.warMedal[0] == 1 && g_Commander.medal == money - cost, "actual medal upgrade and cost");
                // Save() is deliberately deferred to the normal frame loop;
                // exercise its production serializer without advancing that loop.
                g_Commander.NewSave();
                var restored = new CCommander(); restored.Load();
                Check(restored.level == g_Commander.level && restored.medal == g_Commander.medal &&
                    restored.warMedal[0] == 1, "isolated commander profile roundtrip");
                g_Commander.level = 14; b.SelectedMedal(6); b.NativeView.Synchronize();
                Check(!b.NativeView.Control("upgrade").Visible, "max rank hides native upgrade button");
            }
            else if (kind == "battle")
            {
                var a = new Depr.GUISelBattleDepr(); old = a; a.Init(screen, 0, 0);
                var b = new GUISelBattle(); page = b; b.Init(screen, 0, 0);
                ClipReference(a.guiBattleList, a.guiBattleList.selectedOffset);
                Compare("battle list initial");
                CheckBuyMedals(b.NativeView);
                var list = b.guiBattleList; var view = list.NativeSurface;
                Check(list.battleItem.All(item => item.parent == null), "native battle rows own input");
                // Select a visible different row through the native pointer path.
                list.ResetSelect(); list.SetSelect(0); a.guiBattleList.ResetSelect(); a.guiBattleList.SetSelect(0);
                list.hBottomGap = a.guiBattleList.hBottomGap = 0;
                list.OnUpdate(0); a.guiBattleList.OnUpdate(0); Compare("battle first selection");
                Tap(view, "row1"); Check(list.selectedLevel == 1 && b.level == 1, "native row updates selected battle and preview");
                Cancel(view, "row0"); Check(list.selectedLevel == 1, "cancelled battle tap");
                list.battleItem[0].locked = true;
                Tap(view, "row0"); Check(list.selectedLevel == 1, "locked row refuses selection");
                list.battleItem[0].locked = false;
                Drag(view, page, Draw, after);
                Check(list.selectedLevel == 1 && list.hBottomGap < 0, "drag scrolls without selecting");
                list.ResetTouchState(); list.hBottomGap = 0; list.OnUpdate(0);
                Tap(b.NativeView, "intro"); Check(b.guiBattleIntro?.IsShown == true, "native intro opens");
                int selected = list.selectedLevel; Tap(view, "row0");
                Check(list.selectedLevel == selected, "intro blocks underlying native list");
                Tap(b.guiBattleIntro.NativeView, "ok"); Check(!b.guiBattleIntro.IsShown, "native intro OK closes");
            }
            else if (kind == "country")
            {
                // Use the small document map; legacy-map selection is covered by navigation.
                var a = new Depr.GUISelCountryDepr(); old = a; a.Init(screen, 10);
                var b = new GUISelCountry(); page = b; b.Init(screen, 10);
                ClipReference(a.guiCountryList, a.guiCountryList.selectedOffset);
                Compare("country list initial");
                CheckBuyMedals(b.NativeView);
                var list = b.guiCountryList; var view = list.NativeSurface;
                Check(list.countryItem.Count >= 2 && list.countryItem.All(item => item.parent == null), "native rows preserve scenario IDs");
                Tap(view, "row1"); Check(list.select == 1 && list.GetSelCountryID() == list.countryItem[1].id, "native country selection");
                Cancel(view, "row0"); Check(list.select == 1, "cancelled country tap");
                Drag(view, page, Draw, after);
                Check(list.select == 1, "country drag never selects");
                list.ResetTouchState(); list.y = 0; list.OnUpdate(0);
                Tap(b.NativeView, "intro"); Check(b.guiConquestIntro?.IsShown == true, "native conquest intro opens");
                Tap(view, "row0"); Check(list.select == 1, "conquest intro blocks list");
                Tap(b.guiConquestIntro.NativeView, "ok"); Check(!b.guiConquestIntro.IsShown, "conquest intro OK");
                Tap(b.NativeView, "countryIntro"); Check(b.guiCountryIntro?.IsShown == true && b.guiCountryIntro.countryId == list.GetSelCountryID(), "country intro follows selected scenario ID");
                Tap(b.guiCountryIntro.NativeView, "ok"); Check(!b.guiCountryIntro.IsShown, "country intro OK");
                list.SelectAndEnsureVisible(0); list.OnUpdate(1);
                Check(list.select == 0 && list.GetSelCountryID() == list.countryItem[0].id, "map-driven country selection API retained");
            }
            else throw new ArgumentException(kind);
            Log($"PASS native menu panels: {kind}, {checks} checks, {visuals} original paint variants");
        }
        finally
        {
            old?.Dispose(); page?.Dispose();
            g_Commander.level = level; g_Commander.medal = medal; g_Commander.canSave = canSave;
            Array.Copy(warMedals, g_Commander.warMedal, warMedals.Length); SetDocumentPath(docs);
            device.SetRenderTargets(previous); device.Viewport = viewport;
        }
    }
    private static void Drag(NativeSelectionList view, GUIElement page,
        Action<GUIElement, RenderTarget2D> draw, RenderTarget2D target)
    {
        var p = Center(view, "row1");
        view.OnEvent(Event.Touch(Event.Info.TouchInfo.BEGIN, p.X, p.Y, 77)); draw(page, target);
        view.OnEvent(Event.Touch(Event.Info.TouchInfo.MOVE, p.X, p.Y - 35, 77)); draw(page, target);
        view.OnEvent(Event.Touch(Event.Info.TouchInfo.END, p.X, p.Y - 35, 77)); draw(page, target); view.OnUpdate(0);
    }
    private static void ClipReference(GUIElement list, float offset)
    {
        var parent = list.parent;
        var wrapper = new ReferenceViewport { rect = parent.rect, List = list, Offset = offset };
        var children = parent.Children().ToArray();
        foreach (var child in children) parent.RemoveChild(child);
        foreach (var child in children)
        {
            if (child == list) { wrapper.AddChild(list); parent.AddChild(wrapper); }
            else parent.AddChild(child);
        }
    }
    private sealed class ReferenceViewport : GUIElement
    {
        internal GUIElement List; internal float Offset;
        public override void Render()
        {
            var g = ecGraphics.Instance(); var saved = g.screenClip; List.GetAbsRect(out var r);
            float sx = g.layoutToScreenMultiplier[0], sy = g.layoutToScreenMultiplier[1];
            // Match Myra's physical viewport conversion (truncate, not round).
            var bounds = new Rectangle((int)(g.offsetX + (r.x - Offset) * sx),
                (int)(g.offsetY + r.y * sy), (int)((r.w + Offset) * sx), (int)(r.h * sy));
            g.Flush(); g.screenClip = Rectangle.Intersect(saved, bounds);
            try { base.Render(); g.Flush(); } finally { g.screenClip = saved; }
        }
    }
    private sealed class EventSink : GUIElement
    {
        internal int BuyRequests;
        public override bool OnEvent(Event evt)
        {
            if (evt.type == Event.GUI && evt.info.gui.type == Event.Info.GUIInfo.OTHER && evt.info.gui.info == 13)
                BuyRequests++;
            return true;
        }
    }
}
