using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Myra;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.Styles;
using WC2.MyraXml;

namespace WC2;

/// <summary>Runs with a real graphics device. Events go through Desktop.Render,
/// never through direct calls to a button's click/touch methods.</summary>
internal static class NativeContainerSelfTest
{
    private sealed class Receiver : GUIElement
    {
        internal readonly Dictionary<GUIElement, string> Ids = new();
        internal readonly List<string> Clicks = new();
        public override bool OnEvent(Event evt)
        {
            if (evt.type != Event.GUI || evt.info.gui.type != Event.Info.GUIInfo.BUTTON) return false;
            Clicks.Add(Ids[evt.info.gui.ptr]); return true;
        }
    }

    internal static void Run()
    {
        var g = ecGraphics.Instance(); var device = g.device; g.Flush();
        var previousTargets = device.GetRenderTargets(); var viewport = device.Viewport;
        var previousMouse = MyraEnvironment.MouseInfoGetter;
        string output = Path.GetFullPath("tools/map/review/myra-containers"); Directory.CreateDirectory(output);
        using var target = new RenderTarget2D(device, viewport.Width, viewport.Height);
        using var desktop = new Desktop();
        using var contentDrag = new ContentDragScroll(desktop);
        var receiver = new Receiver();
        var buttons = new List<RoutedLegacyButton>();
        MouseInfo mouse = new() { Position = new Point(-100, -100) };
        int checks = 0, failures = 0;
        void Check(bool pass, string reason)
        {
            checks++; if (!pass) failures++;
            Log((pass ? "PASS " : "FAIL ") + "native containers: " + reason);
        }
        Point Physical(float x, float y) => new((int)(g.offsetX + x * g.layoutToScreenMultiplier[0]), (int)(g.offsetY + y * g.layoutToScreenMultiplier[1]));
        void Frame(float? x = null, float? y = null, bool? down = null)
        {
            if (x.HasValue) mouse.Position = Physical(x.Value, y.Value);
            if (down.HasValue) mouse.IsLeftButtonDown = down.Value;
            g.RenderBegin();
            g.RenderRect(0, 0, g.screenW, g.screenH, 0xffb4d5e7); g.Flush();
            desktop.Render(); contentDrag.AfterRender(); g.RenderEnd();
        }
        void Click(float x, float y)
        {
            Frame(x, y, false); Frame(x, y, true); Frame(x, y, false);
        }
        Color[] Pixels() { var data = new Color[target.Width * target.Height]; target.GetData(data); return data; }
        void Shot(string name) { using var stream = File.Create(Path.Combine(output, name + ".png")); target.SaveAsPng(stream, target.Width, target.Height); }
        int Changed(Color[] a, Color[] b, Rectangle logical)
        {
            var start = Physical(logical.X, logical.Y); var end = Physical(logical.Right, logical.Bottom); int count = 0;
            for (int y = Math.Max(0, start.Y); y < Math.Min(target.Height, end.Y); y++)
            for (int x = Math.Max(0, start.X); x < Math.Min(target.Width, end.X); x++)
                if (a[y * target.Width + x] != b[y * target.Width + x]) count++;
            return count;
        }
        try
        {
            device.SetRenderTarget(target);
            MyraEnvironment.MouseInfoGetter = () => mouse;
            var assembly = typeof(RoutedLegacyButton).Assembly;
            Project.ExtraWidgetAssembliesAndNamespaces.TryGetValue(assembly, out var spaces);
            Project.ExtraWidgetAssembliesAndNamespaces[assembly] = (spaces ?? Array.Empty<string>()).Append(typeof(RoutedLegacyButton).Namespace).Distinct().ToArray();
            var registered = Project.LoadFromXml("<Project><OverflowPanel Id=\"registered\" /></Project>", null, Stylesheet.Current);
            Check(registered.Root is OverflowPanel, "overflow adapter can be declared in native XML");
            var project = Project.LoadFromXml(File.ReadAllText(GetPath("ui/native-container-demo.xmmp")), null, Stylesheet.Current);
            foreach (var entry in project.ObjectsNodes)
                if (entry.Item1 is RoutedLegacyButton button)
                {
                    button.Initialize(receiver); buttons.Add(button); receiver.Ids.Add(button.Original, button.Id);
                }
            desktop.Root = project.Root;
            desktop.TransformOrigin = Vector2.Zero;
            desktop.Scale = new Vector2(g.layoutToScreenMultiplier[0], g.layoutToScreenMultiplier[1]);
            desktop.BoundsFetcher = () => new Rectangle((int)(g.offsetX / desktop.Scale.X), (int)(g.offsetY / desktop.Scale.Y), g.screenW, g.screenH);
            T Find<T>(string id) where T : Widget => desktop.Root.FindChildById<T>(id);
            Frame(); Shot("01-nested");
            Check(buttons.All(b => b.Original.imageNotPresed != null && b.Original.imageText != null), "original atlas images loaded");
            Check(receiver.childCount == 0 && buttons.All(b => b.Original.parent == null), "visuals never enter the old input tree");

            Click(140, 50);
            Check(receiver.Clicks.SequenceEqual(new[] { "outside" }), "nested child receives click inside parent"); receiver.Clicks.Clear();
            Click(210, 50);
            Check(receiver.Clicks.Count == 0, "baseline: stock Panel rejects out-of-parent click despite drawing it"); receiver.Clicks.Clear();
            var overflow = Find<Panel>("overflow"); var outside = Find<RoutedLegacyButton>("outside");
            outside.Visible = false; Frame(); var without = Pixels(); outside.Visible = true; Frame();
            Check(Changed(without, Pixels(), new Rectangle(185, 40, 35, 25)) > 0, "unclipped overflow is actually drawn");
            var rootPanel = (Panel)desktop.Root;
            var corrected = new OverflowPanel { Left = 20, Top = 20, Width = 160, Height = 80,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                ClipToBounds = false, Background = overflow.Background };
            overflow.Widgets.Remove(outside); corrected.Widgets.Add(outside);
            rootPanel.Widgets.Remove(overflow); rootPanel.Widgets.Add(corrected); overflow = corrected; Frame();
            Click(210, 50);
            Check(receiver.Clicks.SequenceEqual(new[] { "outside" }), "adapter: unclipped overflow receives click outside parent"); receiver.Clicks.Clear();
            overflow.ClipToBounds = true;
            outside.Visible = false; Frame(); without = Pixels(); outside.Visible = true; Frame();
            Check(Changed(without, Pixels(), new Rectangle(185, 40, 35, 25)) == 0, "clipped overflow leaves zero stray pixels");
            Click(210, 50); Check(receiver.Clicks.Count == 0, "clipped overflow cannot receive clicks");
            Check(outside.LastClip.Right <= Physical(180, 0).X, "legacy drawing uses native parent scissor");
            Shot("02-clipped");
            // An unclipped inner container must never escape an outer clip.
            overflow.ClipToBounds = false;
            var outerClip = new Panel { Left = 20, Top = 20, Width = 160, Height = 80,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, ClipToBounds = true };
            rootPanel.Widgets.Remove(overflow); overflow.Left = overflow.Top = 0;
            outerClip.Widgets.Add(overflow); rootPanel.Widgets.Add(outerClip); Frame(); Click(210, 50);
            Check(receiver.Clicks.Count == 0 && outside.LastClip.Right <= Physical(180, 0).X,
                "unclipped inner adapter respects clipping ancestors for input and drawing");
            outerClip.ClipToBounds = false; Frame();

            var scroll = Find<ScrollViewer>("scroll");
            Click(60, 140); Check(receiver.Clicks.SequenceEqual(new[] { "row0" }), "scroll content click before scrolling"); receiver.Clicks.Clear();
            Frame(60, 140, false); mouse.Wheel -= 120; Frame();
            Check(scroll.ScrollPosition.Y > 0, "real mouse wheel scrolls native viewer");
            scroll.ScrollPosition = new Point(0, 60); Frame();
            var row0 = Find<RoutedLegacyButton>("row0"); var row1 = Find<RoutedLegacyButton>("row1");
            Check(Math.Abs(row1.Original.rect.y - 120) < 2, "scroll moves original drawing to correct position");
            Click(60, 140); Check(receiver.Clicks.SequenceEqual(new[] { "row1" }), "same position targets new row after scroll"); receiver.Clicks.Clear();
            row0.Visible = false; Frame(); without = Pixels(); row0.Visible = true; Frame();
            Check(Changed(without, Pixels(), new Rectangle(25, 75, 100, 35)) == 0, "scrolled-out row does not leak pixels above viewport");
            Click(60, 85); Check(receiver.Clicks.Count == 0, "scrolled-out row does not steal outside click");
            Shot("03-scrolled");

            scroll.ScrollPosition = Point.Zero; Frame(60, 200, false); Frame(60, 200, true);
            Frame(60, 175, true); Frame(60, 145, true); Frame(60, 130, true); Frame(60, 130, false);
            Check(scroll.ScrollPosition.Y > 0, "pointer drag scrolls when begun over a row button");
            Check(receiver.Clicks.Count == 0, "dragging content does not deploy/click a row button"); receiver.Clicks.Clear();
            scroll.ScrollPosition = Point.Zero; Frame(60, 140, false); Frame(60, 140, true);
            Frame(60, 125, true); Frame(60, 125, false);
            Check(scroll.ScrollPosition.Y > 0 && receiver.Clicks.Count == 0,
                "short drag ending inside the same moving row suppresses click"); receiver.Clicks.Clear();
            scroll.ScrollPosition = Point.Zero; Frame(); Click(60, 140);
            Check(receiver.Clicks.SequenceEqual(new[] { "row0" }), "tap after content drag still clicks exactly once"); receiver.Clicks.Clear();

            Click(350, 150); Check(receiver.Clicks.SequenceEqual(new[] { "firstPage" }), "first page click"); receiver.Clicks.Clear();
            Find<Panel>("page0").Visible = false; Find<Panel>("page1").Visible = true; Frame();
            Click(350, 150); Check(receiver.Clicks.SequenceEqual(new[] { "secondPage" }), "page switch removes old hit targets"); receiver.Clicks.Clear();
            Find<Panel>("pages").Enabled = false; Frame(); Click(350, 150);
            Check(receiver.Clicks.Count == 0, "disabled parent blocks nested child");
            Find<Panel>("pages").Enabled = true;
            var modal = new Panel { Left = 380, Top = 20, Width = 140, Height = 70,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                IsModal = true, Background = new Myra.Graphics2D.Brushes.SolidBrush(new Color(85, 45, 25)) };
            desktop.Widgets.Add(modal); Frame(); Check(desktop.HasModalWidget, "native modal layer active");
            Click(350, 150); Check(receiver.Clicks.Count == 0, "modal blocks underlying button even outside modal rectangle");
            Click(210, 50); Check(receiver.Clicks.Count == 0, "overflow adapter cannot bypass modal input blocking");
            desktop.Widgets.Remove(modal); Frame(); Click(350, 150);
            Check(receiver.Clicks.SequenceEqual(new[] { "secondPage" }), "closing modal restores underlying click"); receiver.Clicks.Clear();
            Shot("04-paged");

            // Compare actual GPU pixels against original GUIButton drawing in isolation.
            var savedRoot = desktop.Root;
            var solo = new Panel();
            var leaf = new RoutedLegacyButton { Id = "parity", Left = 20, Top = 20, Width = 107, Height = 40,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                NormalImage = "button_mainmenu.png", PressedImage = "button_mainmenu.png", TextImage = "m_buttontext_options.png" };
            leaf.Initialize(receiver); buttons.Add(leaf); receiver.Ids.Add(leaf.Original, leaf.Id);
            solo.Widgets.Add(leaf); desktop.Root = solo;
            foreach (bool pressed in new[] { false, true })
            {
                leaf.IsPressed = pressed; Frame(550, 300, false); var nativePixels = Pixels();
                g.RenderBegin(); g.RenderRect(0, 0, g.screenW, g.screenH, 0xffb4d5e7);
                leaf.Original.OnRender(); g.RenderEnd();
                Check(nativePixels.SequenceEqual(Pixels()), "original render parity, pressed=" + pressed);
            }
            desktop.Root = savedRoot;
        }
        finally
        {
            g.Flush(); MyraEnvironment.MouseInfoGetter = previousMouse;
            desktop.Root = null;
            foreach (var button in buttons) button.ReleaseSkin(); receiver.Dispose();
            device.SetRenderTargets(previousTargets); device.Viewport = viewport;
        }
        Log($"Native containers: {checks} checks, {failures} failed");
    }
}
