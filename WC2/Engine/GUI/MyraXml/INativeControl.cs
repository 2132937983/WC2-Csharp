namespace WC2.MyraXml;

/// <summary>Game event identity and lifecycle for a native XML control.</summary>
public interface INativeControl
{
    GUIElement Identity { get; }
    bool DragOutside { get; }
    void Initialize(GUIElement receiver);
    void CancelGesture();
    void SetInputEnabled(bool enabled);
    void ReleaseVisual();
}
