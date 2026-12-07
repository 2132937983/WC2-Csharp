using Myra.Graphics2D.UI.Styles;
using WC2.MyraXml;

namespace WC2;

internal static class LegacyXmlSelfTest
{
    private static GUIElement demo;
    private sealed class Backdrop : GUIElement
    {
        public override void OnRender() => ecGraphics.Instance().RenderRect(0, 0, rect.w, rect.h, 0xffb4d5e7);
    }
    private static string Xml => File.ReadAllText(GetPath("ui/legacy-xml-demo.xmmp"));

    internal static void Run()
    {
        ecGame.ConfigurePaths(null, null);
        ecGraphics.Instance().Init(568, 320, 0, 1136, 640);
        var skin = new Stylesheet();
        var xml = Xml;
        var view = new LegacyXmlView(xml, skin);
        int checks = 0;
        void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("Myra XML adapter: " + reason);
            checks++;
        }
        try
        {
            view.Arrange(568, 320);
            var start = view.Button("start"); var options = view.Button("options");
            Check(view.LayoutNode("start").GetType() == typeof(LegacyButton), "native loader registered custom type");
            Check(start.GetType() == typeof(GUIButton) && start is GUIElement, "original GUIButton/GUIElement inheritance");
            Check(start.parent == view, "original GUI tree owns input/rendering");
            Check(start.rect.x == 437 && start.rect.y == 114 && start.rect.w == 107 && start.rect.h == 40, "native right/center layout");
            Check(options.rect.y - start.rect.y == 52, "native stack spacing");
            Check(view.LayoutNode("start").NormalImage == "button_mainmenu.png" && start.greyEnable && !start.soundBtn, "native XML custom properties");
            var trace = new List<string>(); view.Clicked += trace.Add;
            bool Touch(Event.Info.TouchInfo.TOUCH_TYPE type, float x, float y) => view.PostEvent(Event.Touch(type, x, y, 1));
            var begin = Event.Info.TouchInfo.BEGIN; var move = Event.Info.TouchInfo.MOVE; var end = Event.Info.TouchInfo.END;
            Check(Touch(begin, 450, 130) && start.iPressedDown == 1, "original pressed state");
            Touch(end, 450, 130); Check(trace.SequenceEqual(new[] { "start" }) && start.iPressedDown == 0, "synchronous legacy click");
            Touch(begin, 450, 130); Touch(move, 300, 130); Touch(move, 450, 130); Touch(end, 450, 130);
            Check(trace.Count == 1, "original leave-out cancellation");
            Touch(begin, 450, 180); Touch(end, 450, 180);
            Check(trace.SequenceEqual(new[] { "start", "options" }), "second XML button binding");
            view.Arrange(800, 500);
            Check(start.rect.x == 669 && start.rect.y == 204 && options.rect.y == 256, "native resize layout");
            Touch(begin, 450, 130); Touch(end, 450, 130); Check(trace.Count == 2, "old hit region removed after resize");
            // Test in the original phone viewport for the legacy on-screen check.
            view.Arrange(568, 320);
            var menu = view.LayoutNode("start").Parent;
            menu.Enabled = false; view.Arrange(568, 320);
            Touch(begin, 450, 130); Touch(end, 450, 130);
            Check(trace.Count == 2 && !start.IsEnabled, "disabled layout ancestor");
            menu.Enabled = true; menu.Visible = false; view.Arrange(568, 320);
            Touch(begin, 450, 130); Touch(end, 450, 130);
            Check(trace.Count == 2 && !start.IsShown, "hidden layout ancestor");
            menu.Visible = true; view.Arrange(568, 320);
            Touch(begin, 450, 130); Touch(end, 450, 130); Check(trace.Count == 3, "show and enable restored");

            var edited = new LegacyXmlView(xml.Replace("Spacing=\"12\"", "Spacing=\"28\""), skin);
            try
            {
                edited.Arrange(568, 320);
                Check(edited.Button("options").rect.y - edited.Button("start").rect.y == 68, "XML-only layout edit");
            }
            finally { edited.Dispose(); }
        }
        finally { view.Dispose(); }
        Console.WriteLine($"Myra native XML + original controls: {checks} checks passed.");
    }

    internal static void ShowDemo(bool show)
    {
        demo?.Dispose(); demo = null;
        if (!show) return;
        var graphics = ecGraphics.Instance();
        var view = new LegacyXmlView(Xml, new Stylesheet(), g_Font1);
        view.Arrange((int)graphics.screenW, (int)graphics.screenH);
        if (view.Button("start").imageNotPresed == null || view.Button("options").imagePressed == null)
            throw new InvalidOperationException("Legacy XML demo atlas assets missing");
        view.Clicked += id => Log("PASS native XML legacy click " + id);
        demo = new Backdrop { rect = new(0, 0, graphics.screenW, graphics.screenH) };
        demo.AddChild(view); GUIManager.Instance().AddChild(demo, false);
        Log("PASS native XML legacy demo loaded");
    }
}
