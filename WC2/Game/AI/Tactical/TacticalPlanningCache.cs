namespace WC2.AI;

/// <summary>
/// Immutable worker-side results for the current country's turn. A sector keeps
/// its proposals only while its full tactical influence area, strategic fields,
/// defeat opportunities and relevant purchase budget are unchanged.
/// </summary>
internal sealed class TacticalPlanningCache(Dictionary<string, TacticalSectorPlan> sectors,
    Dictionary<(int Area, int Unit), TacticalThreatProjection> threats = null)
{
    internal bool TryGet(string key, out TacticalSectorPlan plan) => sectors.TryGetValue(key, out plan);
    internal bool TryThreat(int area, int unit, out TacticalThreatProjection projection)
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
    private readonly int[] supportMoved;
    private readonly int[] garrisonReserved;
    private readonly (int Area, TacticalUnit Unit)[] jointSupport;
    private readonly int[] jointTargets;

    internal TacticalSectorPlan(TacticalSnapshot board, int[] members, int groupCount,
        double[] pressure, int[] distance, double[] reinforcement, string defeatState,
        AiBudgetState budget, TacticalProposal[] proposals, TacticalReadSet reads)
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
        jointSupport = JointSupport(board, jointTargets);
        dependencies = reads.Areas.Order().ToArray();
        topology = reads.Topology.Except(reads.Areas).Order().ToArray();
        Proposals = proposals;
    }

    internal bool Matches(TacticalSnapshot current, int[] members, int groups,
        double[] danger, int[] enemyDistance, double[] demand, string defeat, AiBudgetState spending)
    {
        if (current.Country != board.Country || current.Turn != board.Turn || current.Policy != board.Policy
            || current.PostAttackPlanning != board.PostAttackPlanning
            || current.Maritime?.Signature != board.Maritime?.Signature
            || current.Objectives?.Signature != board.Objectives?.Signature
            || current.Areas.Length != board.Areas.Length || groups != groupCount || defeat != defeatState
            || !current.Countries.SequenceEqual(board.Countries)
            || current.WeaponRates.Count != board.WeaponRates.Count
            || current.WeaponRates.Any(p => !board.WeaponRates.TryGetValue(p.Key, out ushort rate) || rate != p.Value)) return false;
        if (!RelevantRecruits(current, members).SequenceEqual(recruits)) return false;
        if (!RelevantSupport(current, members).SequenceEqual(supportMoved)) return false;
        if (!RelevantGarrison(current, members).SequenceEqual(garrisonReserved)) return false;
        if (!JointSupport(current, jointTargets).SequenceEqual(jointSupport)) return false;
        if (recruits.Length > 0 && (current.Money != board.Money || current.Industry != board.Industry
            || spending.Turn != budget.Turn || spending.OpeningMoney != budget.OpeningMoney
            || spending.OpeningIndustry != budget.OpeningIndustry
            || !spending.MoneySpent.SequenceEqual(budget.MoneySpent)
            || !spending.IndustrySpent.SequenceEqual(budget.IndustrySpent))) return false;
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
        return s.Cards.Concat(s.TransportCards ?? []).Where(c => owned.Contains(c.Area) && (c.Recruit != null
            && s.Policy.CombatDepth > 0 && s.Policy.CombatRecruitCandidates > 0
            || c.Category == AiSpend.Enhancement && c.Buff == (int)CARRIER)).ToArray();
    }

    private static (int Area, TacticalUnit Unit)[] JointSupport(TacticalSnapshot board, int[] targets)
    {
        if (!board.PostAttackPlanning || targets.Length == 0) return [];
        var candidates = board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country)
            .SelectMany(a => a.Units.Where(u => u.Active && ActionMovementRules.CanAttack(u.Definition.combat.attack, u.Movement))
                .Select(u => (Area: a.Id, Unit: u))).ToArray();
        var rules = new TacticalRules(board, CancellationToken.None, Math.Max(128, board.Policy.PlanningNodes / 4));
        var targetSet = targets.ToHashSet();
        var result = new List<(int Area, TacticalUnit Unit)>();
        foreach (var candidate in candidates)
        {
            var range = candidate.Unit.Definition.combat.attack.range;
            bool hits;
            if (range.shape == COMBAT_RANGE_CIRCLE)
            {
                var source = board.Areas[candidate.Area];
                double min = range.minRange / 10d, max = range.radiusFromCountry ? candidate.Unit.AirRadius : range.maxRange / 10d;
                hits = targets.Any(id =>
                {
                    var target = board.Areas[id];
                    double distance = Math.Sqrt(Math.Pow(source.X - target.X, 2) + Math.Pow(source.Y - target.Y, 2));
                    return id != source.Id && target.Enabled && distance >= min
                        && (range.maxInclusive ? distance <= max : distance < max);
                });
            }
            else hits = rules.Targets(candidate.Area, candidate.Unit).Any(targetSet.Contains);
            // An incomplete cache check falls back to the previous conservative
            // country-wide signature, never to an incomplete support roster.
            if (rules.Exhausted) return candidates;
            if (hits) result.Add(candidate);
        }
        return result.ToArray();
    }

    private static int[] RelevantSupport(TacticalSnapshot board, int[] members)
    {
        if (board.SupportMoved == null || board.SupportMoved.Length == 0) return [];
        var keys = members.SelectMany(id => board.Areas[id].Units).Select(u => u.Key).ToHashSet();
        return board.SupportMoved.Where(keys.Contains).Order().ToArray();
    }

    private static int[] RelevantGarrison(TacticalSnapshot board, int[] members)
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
