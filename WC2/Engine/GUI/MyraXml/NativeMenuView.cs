namespace WC2.MyraXml;

/// <summary>Main entry strip specialization of the shared host-input surface.</summary>
public sealed class NativeMenuView : NativeXmlSurface
{
    public NativeMenuView(GUIMainMenu menu, string xmlPath)
        : base(menu, xmlPath, () => menu.lastPressed == 0, true, "Native main menu click: ") { }
}
