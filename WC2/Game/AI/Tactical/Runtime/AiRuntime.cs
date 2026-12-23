using System.Xml.Linq;
using WC2.AI;

namespace WC2;

public sealed partial class CCountry
{
    /// <summary>Algorithm selection is independent of ai (human/computer ownership).</summary>
    public AiSelection Ai { get; internal set; } = AiSelection.Legacy;
    internal AiSelection ScenarioAi { get; set; }
    public AiBudgetState AiBudget { get; internal set; } = new();
    public AiCampaignState AiCampaign { get; internal set; } = new();
}

public sealed partial class CGameManager
{
    private TacticalAiController tacticalAi;
    private (CCountry Country, AiSelection Selection)? hostedAiOverride;
    internal AiExecutionSettings AiExecution { get; set; } = new();
    internal int AiExecutionPeakSteps { get; set; }
    public bool TacticalAiWaiting { get; private set; }
    internal bool TacticalAiCanPump => !TacticalAiWaiting || tacticalAi?.CanPump == true;
    public long TacticalAiActions { get; private set; }
    public string TacticalAiStatus => tacticalAi?.Status ?? "idle";
    public int TacticalAiProgress => tacticalAi?.Progress(GetCurCountry(), currentTurnNumMinusOne) ?? 0;
    internal bool TacticalContinuousAction => tacticalAi?.Continuing == true;
    internal void FlushTacticalAiBudget() => tacticalAi?.FlushBudget();

    internal void CancelTacticalAi()
    {
        tacticalAi?.Reset();
        TacticalAiWaiting = false;
    }

    private ActionNode SelectAiAction(CCountry country)
    {
        ApplyAllAiMode();
        // Hosted human countries are AI-controlled for this turn, so they
        // must use the same global selector as computer countries. Previously
        // this path read the authored country AI directly and ignored the
        // ordinary/advanced choice in the settings.
        AiSelection selected = country.Ai;
        if (AIAction && !country.ai && g_GameSettings.allAiMode is 0 or 1)
        {
            var authored = country.ScenarioAi ?? country.Ai;
            var policy = authored.Policy;
            if (g_GameSettings.allAiMode == 1 && policy.CombatDepth == 0)
                policy = policy with { CombatDepth = new AiPolicy().CombatDepth };
            selected = g_GameSettings.allAiMode == 0
                ? new("legacy", authored.Policy)
                : new("tactical-v6", policy);
            if (country.Ai != selected)
            {
                CancelTacticalAi();
                hostedAiOverride ??= (country, country.Ai);
                country.Ai = selected;
            }
        }
        if (!selected.Tactical)
        {
            CancelTacticalAi();
            return CActionAI.Instance().setCpuDriverbyId(currentCountryIndex, x38);
        }
        tacticalAi ??= new(this, g_Scene);
        var poll = tacticalAi.Poll(country);
        TacticalAiWaiting = poll.Pending;
        if (poll.Action != null) TacticalAiActions++;
        return poll.Action;
    }

    internal void RestoreHostedAiOverride()
    {
        if (hostedAiOverride is not { } saved) return;
        if (saved.Country != null) saved.Country.Ai = saved.Selection;
        hostedAiOverride = null;
    }

    internal void LoadAiConfiguration(string path)
    {
        var xml = XDocument.Load(GetPath(path));
        foreach (var country in allCountry)
        {
            var node = xml.Root.Elements("list").Where(e => (string)e.Attribute("name") == "country")
                .Elements("country").FirstOrDefault(e => (string)e.Attribute("id") == country.id);
            country.Ai = AiSelection.Read(node, xml.Root, path);
            country.ScenarioAi = country.Ai;
            country.IsSpectator = (string)node?.Attribute("spectator") is "1" or "true";
            country.AiBudget = new();
            country.AiCampaign = new();
        }
        belligerentCountry.RemoveAll(c => c.IsSpectator);
        ApplyAllAiMode();
    }

    /// <summary>Global user choice overrides computer countries on either side.
    /// Leave human/hosted-player and spectator policy untouched. An in-flight
    /// real action finishes normally; only unsubmitted planning is discarded.</summary>
    internal void ApplyAllAiMode()
    {
        int mode = g_GameSettings.allAiMode;
        bool changed = false;
        foreach (var country in allCountry)
        {
            if (!country.ai || country.IsSpectator) continue;
            country.ScenarioAi ??= country.Ai;
            var authored = country.ScenarioAi;
            var policy = authored.Policy;
            if (mode == 1 && policy.CombatDepth == 0)
                policy = policy with { CombatDepth = new AiPolicy().CombatDepth };
            AiSelection selection = mode switch
            {
                0 => new("legacy", authored.Policy),
                1 => new("tactical-v6", policy),
                _ => authored
            };
            if (country.Ai == selection) continue;
            if (!changed) { CancelTacticalAi(); changed = true; }
            country.Ai = selection;
        }
    }
}
