namespace WC2;

public sealed partial class CGameState
{
    private readonly AutomaticNotificationQueue automaticNotices = new();
    private bool CanAdvanceBehindCommanderNotice => guiDialogue?.IsShown == true
        && automaticNotices.CanAdvance(g_GameManager.GetCurCountry(), g_GameManager.currentTurnNumMinusOne,
            g_GameManager.localHost && (g_GameManager.AIAction || g_GameManager.GetCurCountry()?.ai == true));

    /// <summary>Only pure commander return/retreat messages use this interface.
    /// Defeat/result checks and story dialogues retain their mandatory barriers.</summary>
    public void ShowCommanderNotification(string text, string commander, bool left)
    {
        if (guiDialogue == null) return;
        if (guiDialogue.IsShown && !automaticNotices.Active)
        {
            // An existing story message cannot be replaced by a commander notice.
            // Keep it mandatory and queue this notice behind it.
            automaticNotices.Enqueue(new(null, null, false, false), g_GameManager.GetCurCountry(), g_GameManager.currentTurnNumMinusOne);
        }
        if (automaticNotices.Enqueue(new(text, commander, left, true),
            g_GameManager.GetCurCountry(), g_GameManager.currentTurnNumMinusOne))
        {
            guiDialogue.ShowDlg(text, commander, left);
            if (!guiDialogue.IsShown) automaticNotices.Clear();
        }
    }

    private bool NextAutomaticNotice()
    {
        while (automaticNotices.Acknowledge(out var notice))
        {
            guiDialogue?.ShowDlg(notice.Text, notice.Commander, notice.Left);
            if (guiDialogue?.IsShown == true) return true;
        }
        return false;
    }
}
