namespace WC2;

/// <summary>Cancellation hook for native UI surfaces outside the legacy button tree.</summary>
public interface IGUITouchCapture
{
    void CancelTouch(int index);
}
