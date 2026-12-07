using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WC2;

internal static class ConquestListSelfTest
{
    internal static void Run()
    {
        var state = (CMenuState)CStateManager.Instance().GetStatePtr(MENU);
        var menu = state.guiMainMenu; var list = menu.conquestList;
        var g = ecGraphics.Instance(); var device = g.device; g.Flush();
        bool tablet = g.widthMode == 3;
        var reference = new Depr.GUIConquestListDepr();
        reference.Init(tablet ? new GUIRect(118, 100, 784, 450) : new GUIRect(menu.xCenter + 38, 37, 404, 183), list.conquestCount, tablet);
        reference.SetPos(list.rect.x, list.rect.y);
        var previous = device.GetRenderTargets(); var viewport = device.Viewport;
        using var oldTarget = new RenderTarget2D(device, viewport.Width, viewport.Height);
        using var newTarget = new RenderTarget2D(device, viewport.Width, viewport.Height);
        int checks = 0, visuals = 0, originalPage = list.GetCurrentPage();
        void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("Conquest list check failed: " + reason);
            checks++;
        }
        void Draw(RenderTarget2D target, bool old)
        {
            device.SetRenderTarget(target); g.RenderBegin();
            g.RenderRect(0, 0, g.screenW, g.screenH, 0xffb4d5e7);
            if (old) reference.Render(); else list.Render();
            g.RenderEnd();
        }
        try
        {
            Check(menu.lastPressed == 0 && menu.guiSelConquest.IsShown, "conquest page finished sliding");
            Check(list.childCount == 1 && list.buttons.All(button => button.parent == null), "one native input surface with detached stable identities");
            Check(list.GetPageCount() == reference.GetPageCount() && list.itemsPerPage == 8, "same scenario count and page capacity");
            var identities = list.buttons.ToArray();
            for (int page = 0; page < list.GetPageCount(); page++)
            {
                list.SetPage(page); reference.SetPage(page);
                for (int variant = -1; variant < 1; variant++)
                {
                    for (int i = 0; i < list.buttons.Count; i++) reference.buttons[i].iPressedDown = 0;
                    for (int slot = 0; slot < 8; slot++) list.NativeSurface.Control("slot" + slot).IsPressed = false;
                    if (variant == 0)
                    {
                        reference.buttons[page * 8].iPressedDown = 1;
                        list.NativeSurface.Control("slot0").IsPressed = true;
                    }
                    Draw(oldTarget, true); Draw(newTarget, false);
                    var a = new Color[oldTarget.Width * oldTarget.Height]; var b = new Color[a.Length];
                    oldTarget.GetData(a); newTarget.GetData(b);
                    int changed = a.Zip(b).Count(pair => pair.First != pair.Second);
                    if (changed != 0)
                    {
                        string folder = Path.GetFullPath("tools/map/review/conquest-list"); Directory.CreateDirectory(folder);
                        using (var f = File.Create(Path.Combine(folder, "old.png"))) oldTarget.SaveAsPng(f, oldTarget.Width, oldTarget.Height);
                        using (var f = File.Create(Path.Combine(folder, "new.png"))) newTarget.SaveAsPng(f, newTarget.Width, newTarget.Height);
                        Log("Conquest rectangles: " + string.Join(";", Enumerable.Range(page * 8, Math.Min(8, list.buttons.Count - page * 8)).Select(i => reference.buttons[i].GetAbsRect() + "/" + list.buttons[i].rect)));
                    }
                    Check(changed == 0, $"page {page + 1}, visual {variant}, {changed} changed pixels"); visuals++;
                }
                Check(Enumerable.Range(0, list.buttons.Count).All(i => list.GetButton(i) == identities[i] && list.GetConquestId(identities[i]) == i), "paging preserves scenario IDs");
                int count = Math.Min(8, list.buttons.Count - page * 8);
                Check(Enumerable.Range(0, 8).All(slot => list.NativeSurface.Control("slot" + slot).Visible == (slot < count)), "unused slots have no native hit target");
            }
            list.SetPage(int.MaxValue); Check(list.GetCurrentPage() == list.GetPageCount() - 1, "last-page clamp");
            list.SetPage(-1); Check(list.GetCurrentPage() == 0, "first-page clamp");
            var surface = list.NativeSurface;
            var slot0 = surface.Control("slot0");
            int clicked = 0, selected = -1;
            void Click(object sender, Myra.Events.MyraEventArgs args) { clicked++; selected = list.GetConquestId(slot0.Original); }
            slot0.Click += Click;
            try
            {
                bool Touch(string id, Event.Info.TouchInfo.TOUCH_TYPE type)
                {
                    var point = Center(id);
                    return surface.OnEvent(Event.Touch(type, point.X, point.Y, 77));
                }
                var begin = Event.Info.TouchInfo.BEGIN; var end = Event.Info.TouchInfo.END;
                Touch("slot0", begin); Draw(newTarget, false);
                Check(slot0.IsPressed, "native item enters pressed state");
                list.SetPage(1); Draw(newTarget, false); Touch("slot0", end); Draw(newTarget, false);
                Check(clicked == 0 && !slot0.IsPressed, "page switch during press cancels old item without clicking new item");
                Check(!Touch("slot7", begin), "empty last-page slot cannot capture touch");
                Touch("slot0", begin); Touch("slot0", end); Draw(newTarget, false);
                Check(clicked == 1 && selected == 8, "same position on next page dispatches conquest 9, not conquest 1");
                surface.CancelTouch(-1); clicked = 0;
                list.SetPage(0); Touch("slot0", begin); Touch("slot0", end);
                list.SetPage(1); Draw(newTarget, false);
                Check(clicked == 0, "switching pages discards queued old-page tap before dispatch");
                int last = menu.lastPressed; menu.lastPressed = 9;
                try { Check(!Touch("slot0", begin), "sliding-out page refuses new input"); }
                finally { menu.lastPressed = last; }
            }
            finally { slot0.Click -= Click; surface.CancelTouch(-1); }
        }
        finally
        {
            list.SetPage(originalPage); reference.Dispose();
            g.Flush(); device.SetRenderTargets(previous); device.Viewport = viewport;
        }
        Log($"PASS native conquest list: {checks} checks, {visuals} visual variants, 0 changed pixels ({(tablet ? "tablet" : "phone")})");
    }
    internal static Vector2 Center(string id)
    {
        var list = ((CMenuState)CStateManager.Instance().GetStatePtr(MENU)).guiMainMenu.conquestList;
        list.NativeSurface.Synchronize();
        var control = list.NativeSurface.Control(id);
        var p = control.ToGlobal(new Vector2(control.Bounds.Width / 2f, control.Bounds.Height / 2f));
        ecGraphics.Instance().WindowToLogical(p.X, p.Y, out float x, out float y);
        return new Vector2(x, y);
    }
}
