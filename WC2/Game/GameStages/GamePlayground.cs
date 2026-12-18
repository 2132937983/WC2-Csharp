namespace WC2;

public sealed partial class CGameManager
{
    public bool IsPlayground { get; private set; }
    // Ordinary conquests select one player; editor playtests retain every
    // authored player side, including conquest-mode saves and retries.
    internal bool UsesConquestPlayerOverride => gameMode == CONQUEST && !IsPlayground;

    /// <summary>Called only after an isolated input snapshot was created successfully.</summary>
    public void NewPlayground(string battle)
    {
        NewGame((int)CAMPAIGN, -1, 0, 0);
        IsPlayground = true; battleFileName = battle;
        victoryTurn = 100000; greatVictoryTurn = 10;
        selectNextBattle = false; randomRewardMedal = campaignRewardMedal = 0;
        Directory.CreateDirectory(GetDocumentPath("playground"));
    }

    public void LeavePlayground() { if (IsPlayground) selectNextBattle = false; IsPlayground = false; }

    internal static bool IsPlaygroundSave(string name) => name.Replace('\\', '/').StartsWith("playground/", StringComparison.Ordinal);
    internal string SaveSlotPath(string name) => IsPlayground && !IsPlaygroundSave(name) ? "playground/" + Path.GetFileName(name) : name;
}
