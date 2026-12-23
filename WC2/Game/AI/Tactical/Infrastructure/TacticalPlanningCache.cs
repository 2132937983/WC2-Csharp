namespace WC2.AI;

/// <summary>
/// Immutable worker-side results for the current country's turn. A sector keeps
/// its proposals only while its full tactical influence area, strategic fields,
/// defeat opportunities and relevant purchase budget are unchanged.
/// </summary>
internal sealed class TacticalPlanningCache(Dictionary<string, TacticalSectorPlan> sectors,
    Dictionary<(int Area, long Unit), TacticalThreatProjection> threats = null, TacticalTopologyIndex topology = null,
    TacticalLandingAccess landingAccess = null)
{
    internal TacticalForceOrganization Organization { get; init; }
    internal TacticalTopologyIndex Topology { get; } = topology;
    internal TacticalLandingAccess LandingAccess { get; } = landingAccess;
    internal bool TryGet(string key, out TacticalSectorPlan plan) => sectors.TryGetValue(key, out plan);
    internal bool TryThreat(int area, long unit, out TacticalThreatProjection projection)
    {
        projection = null;
        return threats?.TryGetValue((area, unit), out projection) == true;
    }
}

internal sealed class TacticalSectorPlan
{
    internal TacticalProposal[] Proposals { get; }
    private readonly TacticalSnapshot board;
    private readonly int groupCount;
    private readonly int[] dependencies;
    private readonly int[] topology;
    private readonly double[] pressure;
    private readonly int[] distance;
    private readonly double[] reinforcement;
    private readonly string defeatState;
    private readonly TacticalCard[] recruits;
    private readonly AiBudgetState budget;
    private readonly long[] supportMoved;
    private readonly long[] garrisonReserved;
    private readonly (int Area, TacticalUnit Unit)[] jointSupport;
    private readonly int[] jointTargets;

    internal TacticalSectorPlan(TacticalSnapshot board, int[] members, int groupCount,
        double[] pressure, int[] distance, double[] reinforcement, string defeatState,
        AiBudgetState budget, TacticalProposal[] proposals, TacticalReadSet reads, TacticalSupportIndex supportIndex = null)
    {
        this.board = board;
        this.groupCount = groupCount;
        this.pressure = pressure;
        this.distance = distance;
        this.reinforcement = reinforcement;
        this.defeatState = defeatState;
        this.budget = budget.Copy();
        recruits = RelevantRecruits(board, members);
        supportMoved = RelevantSupport(board, members);
        garrisonReserved = RelevantGarrison(board, members);
        jointTargets = reads.JointTargets.Order().ToArray();
        jointSupport = jointTargets.Length == 0 ? [] : (supportIndex ?? new(board)).Query(jointTargets);
        dependencies = reads.Areas.Order().ToArray();
        topology = reads.Topology.Except(reads.Areas).Order().ToArray();
        Proposals = proposals;
    }

    internal bool Matches(TacticalSnapshot current, int[] members, int groups,
        double[] danger, int[] enemyDistance, double[] demand, string defeat, AiBudgetState spending,
        TacticalSupportIndex supportIndex = null)
    {
        if (current.Country != board.Country || current.Turn != board.Turn || current.Policy != board.Policy
            || current.PostAttackPlanning != board.PostAttackPlanning
            || current.PersistentPlanning != board.PersistentPlanning
            || current.AdaptivePlanning != board.AdaptivePlanning
            || current.OrganizedPlanning != board.OrganizedPlanning
            || current.Organization?.Signature != board.Organization?.Signature
            || current.CompetingBudgets != board.CompetingBudgets
            || current.RecoveryReserve?.Signature != board.RecoveryReserve?.Signature
            || current.Operational?.Signature != board.Operational?.Signature
            || current.Campaign?.Signature != board.Campaign?.Signature
            || current.Maritime?.Signature != board.Maritime?.Signature
            || current.LandingAccess?.Signature != board.LandingAccess?.Signature
            || current.Objectives?.Signature != board.Objectives?.Signature
            || current.Areas.Length != board.Areas.Length || groups != groupCount || defeat != defeatState
            || !current.Countries.SequenceEqual(board.Countries)
            || current.WeaponRates.Count != board.WeaponRates.Count
            || current.WeaponRates.Any(p => !board.WeaponRates.TryGetValue(p.Key, out ushort rate) || rate != p.Value)) return false;
        if (!RelevantRecruits(current, members).SequenceEqual(recruits)) return false;
        if (!RelevantSupport(current, members).SequenceEqual(supportMoved)) return false;
        if (!RelevantGarrison(current, members).SequenceEqual(garrisonReserved)) return false;
        if (jointTargets.Length > 0 && !(supportIndex ?? new(current)).Query(jointTargets).SequenceEqual(jointSupport)) return false;
        if (recruits.Length > 0 && (current.Money != board.Money || current.Industry != board.Industry
            || spending.Turn != budget.Turn || spending.OpeningMoney != budget.OpeningMoney
            || spending.OpeningIndustry != budget.OpeningIndustry
            || !spending.MoneySpent.SequenceEqual(budget.MoneySpent)
            || !spending.IndustrySpent.SequenceEqual(budget.IndustrySpent)
            || spending.Strikes.Count != budget.Strikes.Count
            || spending.Strikes.Any(p => budget.Strikes.GetValueOrDefault(p.Key, -1) != p.Value))) return false;
        foreach (int id in dependencies)
            if (!ReferenceEquals(current.Areas[id], board.Areas[id]) || danger[id] != pressure[id]
                || enemyDistance[id] != distance[id] || demand[id] != reinforcement[id]) return false;
        foreach (int id in topology)
        {
            var now = current.Areas[id];
            var old = board.Areas[id];
            if (now.Enabled != old.Enabled || now.Sea != old.Sea || now.X != old.X || now.Y != old.Y
                || !now.Neighbors.SequenceEqual(old.Neighbors)) return false;
        }
        return true;
    }

    private static TacticalCard[] RelevantRecruits(TacticalSnapshot s, int[] members)
    {
        var owned = members.ToHashSet();
        return s.Cards.Concat(s.TransportCards ?? []).Where(c => s.AdaptivePlanning && s.Policy.CombatDepth > 0
            && (c.Category == AiSpend.Strike || c.HealingProfile != null) || owned.Contains(c.Area) && (c.Recruit != null
            && s.Policy.CombatDepth > 0 && s.Policy.CombatRecruitCandidates > 0
            || c.Category == AiSpend.Enhancement && c.Buff == (int)CARRIER))
            .Concat(s.AdaptivePlanning && s.Policy.CombatDepth > 0
                ? (s.Expeditions?.Airports ?? []).SelectMany(p => new[] { p.Build, p.Operation }) : [])
            .ToArray();
    }

    private static long[] RelevantSupport(TacticalSnapshot board, int[] members)
    {
        if (board.SupportMoved == null || board.SupportMoved.Length == 0) return [];
        var keys = members.SelectMany(id => board.Areas[id].Units).Select(u => u.Key).ToHashSet();
        return board.SupportMoved.Where(keys.Contains).Order().ToArray();
    }

    private static long[] RelevantGarrison(TacticalSnapshot board, int[] members)
    {
        var keys = members.SelectMany(id => board.Areas[id].Units).Select(u => u.Key).ToHashSet();
        return (board.GarrisonReserved ?? []).Where(keys.Contains).Order().ToArray();
    }

    internal static string DefeatState(TacticalSnapshot board) => string.Join(";", board.Countries.Select(c =>
    {
        var areas = board.Areas.Where(a => a.Owner == c.Id).ToArray();
        return $"{c.Id}:{Math.Min(2, areas.Count(a => !a.Sea))}:{Math.Min(2, areas.Count(a => !a.Sea && a.Type != NORMAL))}:{Math.Min(2, areas.Count(a => a.Units.Length > 0))}";
    }));
}
