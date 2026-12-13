using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WC2;

/// <summary>Runs inside an isolated Playground after opening a real attack preview.
/// Exercises native Myra input without forwarding a test OK to game combat.</summary>
internal static class AttackBoxUiSelfTest
{
    private sealed class EventSink : GUIElement
    {
        public int Clicks;
        public GUIElement Last;
        public override bool OnEvent(Event evt)
        {
            if (evt.type != Event.GUI) return false;
            Clicks++;
            Last = evt.info.gui.ptr;
            return true;
        }
    }

    internal static void Run()
    {
        var live = ((CGameState)CStateManager.Instance().currentState).guiAttackBox;
        if (!live.IsShown) throw new InvalidOperationException("Open an attack preview before checking its UI");
        var source = g_Scene.GetArea(live.startAreaId).GetArmy(0).basicAbilities.combat;
        var defender = g_Scene.GetArea(live.targetAreaId).GetArmy(0).basicAbilities.combat;
        var savedAttack = source.attack;
        var savedCounter = defender.counter;
        var graphics = ecGraphics.Instance();
        graphics.Flush();
        var device = graphics.device;
        var previous = device.GetRenderTargets();
        var viewport = device.Viewport;
        using var target = new RenderTarget2D(device, viewport.Width, viewport.Height);
        var host = new EventSink { rect = new(0, 0, graphics.screenW, graphics.screenH) };
        var box = new GUIAttackBox();
        box.Init(live.rect);
        host.AddChild(box);
        string folder = Path.GetFullPath("tmp/attack-box-ui/" + (graphics.widthMode == 3 ? "tablet" : "phone"));
        Directory.CreateDirectory(folder);
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Attack box: " + message);
            checks++;
            Log("PASS attack box " + message);
        }
        void Draw(string screenshot = null)
        {
            device.SetRenderTarget(target);
            graphics.RenderBegin();
            graphics.RenderRect(0, 0, graphics.screenW, graphics.screenH, 0xFF687A79u);
            host.Render();
            graphics.RenderEnd();
            if (screenshot != null)
            {
                using var stream = File.Create(Path.Combine(folder, screenshot + ".png"));
                target.SaveAsPng(stream, target.Width, target.Height);
            }
        }
        Vector2 Point(string id)
        {
            box.NativeView.Synchronize();
            var control = box.NativeView.Control(id);
            var point = control.ToGlobal(new Vector2(control.Bounds.Width * .5f, control.Bounds.Height * .5f));
            graphics.WindowToLogical(point.X, point.Y, out float x, out float y);
            return new(x, y);
        }
        void Touch(Event.Info.TouchInfo.TOUCH_TYPE type, Vector2 point) =>
            box.NativeView.OnEvent(Event.Touch(type, point.X, point.Y, 77));
        void Tap(string id)
        {
            var p = Point(id);
            Touch(Event.Info.TouchInfo.BEGIN, p);
            Touch(Event.Info.TouchInfo.END, p);
            Draw();
            box.NativeView.OnUpdate(0);
        }
        try
        {
            // Unlike the isolated skin host, the actual game box shares GUIManager
            // with the movement-undo HUD. The confirmation must own the upper layer.
            live.NativeView.Synchronize();
            var ok = live.NativeView.Control("ok");
            var centre = ok.ToGlobal(new Vector2(ok.Bounds.Width * .5f, ok.Bounds.Height * .5f));
            graphics.WindowToLogical(centre.X, centre.Y, out float liveX, out float liveY);
            Check(ReferenceEquals(GUIManager.Instance().firstChild, live),
                "confirmation is above the movement-undo HUD in the actual GUI tree");
            Check(live.NativeView.OnEvent(Event.Touch(Event.Info.TouchInfo.BEGIN, liveX, liveY, 78)),
                "real game box accepts native input with the standard overlay gate");
            live.NativeView.CancelTouch(78);
            var blockingOverlay = new GUIElement { rect = live.GetAbsRect() };
            GUIManager.Instance().AddChild(blockingOverlay, false);
            try
            {
                Check(!live.NativeView.OnEvent(Event.Touch(Event.Info.TouchInfo.BEGIN, liveX, liveY, 78)),
                    "an overlapping upper modal still blocks confirmation input");
            }
            finally { blockingOverlay.Dispose(); }
            source.attack = savedAttack.Clone();
            defender.counter = savedCounter.Clone();
            source.attack.mode = defender.counter.mode = COMBAT_ATTACK_DIRECT;
            source.attack.engagementMode = defender.counter.engagementMode = COMBAT_ENGAGEMENT_CLOSE;
            defender.counter.range.minRange = 0;
            defender.counter.range.maxRange = 60000;
            defender.counter.range.maxInclusive = true;
            box.SetAttack(live.startAreaId, live.targetAreaId);
            Draw("close-counter");
            source.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
            defender.counter.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
            box.SetAttack(live.startAreaId, live.targetAreaId);
            Draw("direct-artillery");
            Check(box.childCount == 1 && box.buttonOk.parent == null && box.buttonCancel.parent == null,
                "only native surface owns button input; original skins are detached");
            Check(box.NativeView.Control("ok").LastClip.Width > 0, "native OK has a visible render clip");
            Tap("ok");
            Check(host.Clicks == 1 && host.Last == box.buttonOk, "native OK routes once without executing combat");
            var point = Point("ok");
            Touch(Event.Info.TouchInfo.BEGIN, point);
            Draw("ok-pressed");
            Touch(Event.Info.TouchInfo.MOVE, point + new Vector2(200, 100));
            Touch(Event.Info.TouchInfo.END, point + new Vector2(200, 100));
            Draw();
            box.NativeView.OnUpdate(0);
            Check(host.Clicks == 1, "dragging outside cancels the press");
            box.buttonOk.SetEnable(false);
            Tap("ok");
            Check(host.Clicks == 1, "disabled native OK cannot confirm");
            box.buttonOk.SetEnable(true);
            Tap("cancel");
            Check(!box.IsShown && host.Clicks == 2 && host.Last == box.buttonCancel, "native Cancel hides and routes once");
            box.Show();
            box.OnEvent(Event.Back());
            Check(!box.IsShown && host.Clicks == 3, "Back uses the same cancellation path");
            box.Show();
            Check(box.OnEvent(Event.Touch(Event.Info.TouchInfo.BEGIN, box.rect.x + 5, box.rect.y + 5, 77)),
                "modal background consumes map touches");

            source.attack.mode = COMBAT_ATTACK_PROJECTILE;
            source.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
            source.attack.range.maxRange = 60000;
            defender.counter.range.minRange = 65000;
            defender.counter.range.maxRange = 0;
            box.SetAttack(live.startAreaId, live.targetAreaId);
            Draw("ranged-no-counter");
            defender.counter.range.minRange = 0;
            defender.counter.range.maxRange = 60000;
            defender.counter.mode = COMBAT_ATTACK_PROJECTILE;
            box.SetAttack(live.startAreaId, live.targetAreaId);
            Draw("ranged-counter");
            source.attack.mode = COMBAT_ATTACK_AIRSTRIKE;
            box.SetAttack(live.startAreaId, live.targetAreaId);
            Draw("air-strike");
            Check(true, "captured close, ranged, ranged defence and air-strike layouts");

            var view = box.NativeView;
            var okSkin = box.buttonOk;
            var cancelSkin = box.buttonCancel;
            var sharedBoard = box.imageAttackBoard.texture;
            int sharedReferences = sharedBoard.refCount;
            host.Dispose();
            box.Dispose();
            Check(view.IsDisposed && okSkin.IsDisposed && cancelSkin.IsDisposed
                && view.Control("ok").Original == null && view.Control("cancel").Original == null
                && box.NativeView == null && box.childCount == 0,
                "disposing the box twice releases its native view, input skins and child tree");
            Check(sharedBoard.refCount == sharedReferences && sharedBoard.handle != null,
                "disposing a dialog does not free the shared board atlas");

            var undoTexture = graphics.LoadTexture(GetPath("ui/movement-undo.png"));
            int initialReferences = undoTexture.refCount;
            var undo = new GUIMovementUndoButton();
            try
            {
                undo.Init(new GUIRect(0, 0, 64, 30));
                Check(undoTexture.refCount == initialReferences + 1, "undo owns exactly one board texture reference");
                undo.Dispose();
                undo.Dispose();
                Check(undoTexture.refCount == initialReferences, "undo releases its board reference exactly once");
            }
            finally
            {
                undo.Dispose();
                graphics.FreeTexture(undoTexture);
            }
            Log($"Attack box native UI: {checks} checks passed; screenshots: {folder}");
        }
        finally
        {
            source.attack = savedAttack;
            defender.counter = savedCounter;
            host.Dispose();
            graphics.Flush();
            device.SetRenderTargets(previous);
            device.Viewport = viewport;
        }
    }
}
