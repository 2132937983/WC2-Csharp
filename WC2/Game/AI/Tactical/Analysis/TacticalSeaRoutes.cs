namespace WC2.AI;

/// <summary>Reverse sea-distance fields shared by every passenger with the same
/// safety cutoff in this immutable sector plan. Land is a terminal, never transit.</summary>
internal sealed class TacticalSeaRoutes(TacticalRules rules, double[] pressure)
{
    private sealed record Field(Dictionary<int, (int Distance, int Landing)> Nodes, bool Complete);
    private readonly Dictionary<(int Hp, bool Friendly, bool Ring, bool Port, int Cover, bool Campaign, bool Staging, bool Bridgehead, int Goal, bool NewVoyage), Field> fields = new();
    private TacticalLandingAccess access;
    private int[][] incoming;
    private bool topologyReady;
    private TacticalArea[] ringGoals;
    internal readonly record struct Route(int First, int Landing, int Steps, bool Friendly);

    internal Route? FindPort(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0) =>
        Choose(source, unit, Get(unit, false, port: true, coverHp: coverHp, newVoyage: !source.Sea), false, first, coverHp);

    internal Route? FindBridgehead(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0) => !rules.Snapshot.PostAttackPlanning ? null
        : Choose(source, unit, Get(unit, true, coverHp: coverHp, bridgehead: true), true, first, coverHp);

    internal Route? FindCampaign(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0)
    {
        if (rules.Snapshot.Campaign?.LandingGoal is >= 0) return FindLocked(source, unit, first, coverHp);
        if (rules.Snapshot.Maritime?.Active != true) return null;
        // With no land front and sufficient relative income, exposure is no
        // longer a veto on embarking. Physical entry, occupancy and capacity
        // remain mandatory; ordinary optional sea missions retain their cutoff.
        if (CampaignStaging(source))
        {
            var landing = Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true), false, first, coverHp, campaign: true);
            return landing is { Steps: 1 } ? landing : null;
        }
        return Choose(source, unit, Get(unit, false, port: true, coverHp: coverHp, campaign: true), false, first, coverHp, campaign: true)
            ?? Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true), false, first, coverHp, campaign: true)
            ?? Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true, staging: true), false, first, coverHp, campaign: true);
    }

    internal Route? FindLocked(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0)
    {
        int goal = rules.Snapshot.Campaign?.LandingGoal ?? -1;
        if (goal < 0) return null;
        // Once offshore, stay to clear this beach instead of leaving to collect
        // another convoy or capture an unrelated port. Empty beaches are taken
        // immediately, irrespective of ownership changes by earlier landings.
        bool adjacent = source.Sea && source.Neighbors.Contains(goal);
        // The operation has already compared legal detours with its original
        // contact deadline. Stop at the enemy obstruction while the fleet clears
        // it; never reinterpret an allied obstruction as this staging target.
        if (!adjacent && rules.Snapshot.Campaign.Landing is { RequiresBreakthrough: true, RouteBlocker: >= 0 } operation)
            return Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true,
                staging: true, goal: operation.RouteBlocker), false, first, coverHp, campaign: true);
        var field = Get(unit, false, coverHp: coverHp, campaign: true, goal: goal);
        var landing = Choose(source, unit, field, false, first, coverHp, campaign: true);
        if (adjacent) return landing is { Steps: 1, Landing: var target } && target == goal ? landing : null;
        return landing ?? Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true,
            staging: true, goal: goal), false, first, coverHp, campaign: true);
    }

    private bool CampaignStaging(TacticalArea area) => area.Sea && area.Neighbors.Any(id =>
        !rules.ReadArea(id).Sea && rules.Snapshot.Maritime.TargetsCountry(rules.ReadArea(id).Owner));

    internal Route? Find(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0)
    {
        if (rules.Snapshot.Campaign?.LandingGoal is >= 0) return FindLocked(source, unit, first, coverHp);
        // A passenger can blockade a coastal fortress without landing on it.
        // Reuse one reverse distance field per safety class for all such units.
        var blockade = Choose(source, unit, Get(unit, false, ring: true, coverHp: coverHp, newVoyage: !source.Sea), false, first, coverHp);
        if (blockade.HasValue) return blockade;
        var enemy = Get(unit, false, coverHp: coverHp, newVoyage: !source.Sea);
        var route = Choose(source, unit, enemy, false, first, coverHp);
        if (route.HasValue || !source.Sea || !enemy.Complete) return route;
        // An occupied hostile shore is a combat problem, not proof there are
        // no enemy objectives left. Do not sail home while waiting to clear it.
        if (rules.Snapshot.PostAttackPlanning && source.Neighbors.Any(id => !rules.ReadArea(id).Sea
            && rules.Hostile(rules.ReadArea(id)) && rules.ReadArea(id).Units.Length > 0)) return null;
        return Choose(source, unit, Get(unit, true, coverHp: coverHp), true, first, coverHp);
    }

    private Field Get(TacticalUnit unit, bool friendly, bool ring = false, bool port = false, int coverHp = 0,
        bool campaign = false, bool staging = false, bool bridgehead = false, int goal = -1, bool newVoyage = false)
    {
        var key = (unit.Hp, friendly, ring, port, coverHp, campaign, staging, bridgehead, goal, newVoyage);
        if (fields.TryGetValue(key, out var saved)) return saved;
        var board = rules.Snapshot;
        incoming ??= TacticalTopologyIndex.Resolve(board).Incoming;
        if (!topologyReady)
        {
            foreach (var area in board.Areas)
            {
                rules.Reads?.Map(area.Id);
            }
            topologyReady = true;
        }
        var passenger = unit with { Cards = unit.Cards | (1 << (int)CARRIER) };
        var nodes = new Dictionary<int, (int Distance, int Landing)>();
        var queue = new Queue<int>();
        // Ring geometry is identical for every passenger in this snapshot;
        // only capacity and safety depend on the particular unit.
        // Port capture is an independent sea objective, even without a land
        // landing or a currently affordable/unlocked naval recruitment option.
        var goals = goal >= 0 ? board.Areas.Where(a => staging ? a.Sea && a.Neighbors.Contains(goal) : a.Id == goal)
            : staging ? board.Areas.Where(a => a.Sea && CampaignStaging(a))
            : port ? board.Areas.Where(a => a.Type == PORT && a.Sea && a.Units.Length == 0
                && (a.Owner < 0 || rules.Hostile(a)))
            : ring ? ringGoals ??= board.Areas.Where(a => TacticalEncirclement.ClosesSeaGap(rules, a)).ToArray()
            : board.Areas.Where(a => !a.Sea);
        foreach (var target in goals
            .OrderByDescending(a => a.StrategicValue).ThenBy(a => a.Id))
        {
            if (newVoyage && board.PostAttackPlanning && !friendly && !ring && !port && !staging
                && !(access ??= TacticalLandingAccess.Resolve(board, rules.Cancellation)).Allows(target.Id)) continue;
            if (campaign && goal < 0 && !staging && board.Maritime?.TargetsCountry(target.Owner) != true) continue;
            if (bridgehead && !target.Neighbors.Any(id => !rules.ReadArea(id).Sea && rules.Hostile(rules.ReadArea(id)))) continue;
            if (!(port || ring || staging ? campaign || pressure[target.Id] < SafetyHp(target.Id, unit, coverHp) * .4
                    : friendly ? target.Owner == board.Country : rules.Hostile(target) || goal >= 0 && target.Owner == board.Country)
                || !rules.CanEnter(target, passenger, board.Country, board.Alliance)) continue;
            nodes[target.Id] = (0, target.Id); queue.Enqueue(target.Id);
        }
        int visited = 0;
        bool complete = true;
        while (queue.TryDequeue(out int id))
        {
            if (visited++ >= board.Policy.SearchNodes || !rules.TryWork()) { complete = false; break; }
            foreach (int previous in incoming[id])
            {
                var sea = rules.ReadArea(previous);
                if (!sea.Sea || nodes.ContainsKey(previous) || !campaign && pressure[previous] >= SafetyHp(previous, unit, coverHp) * .4
                    || !rules.CanEnter(sea, passenger, board.Country, board.Alliance)) continue;
                nodes[previous] = (nodes[id].Distance + 1, nodes[id].Landing);
                queue.Enqueue(previous);
            }
        }
        var result = new Field(nodes, complete);
        fields[key] = result;
        return result;
    }

    private Route? Choose(TacticalArea source, TacticalUnit unit, Field field, bool friendly, int first = -1, int coverHp = 0,
        bool campaign = false)
    {
        var board = rules.Snapshot;
        var passenger = unit with { Cards = unit.Cards | (1 << (int)CARRIER) };
        Route? best = null;
        foreach (int id in source.Neighbors)
        {
            if (first >= 0 && id != first) continue;
            var next = rules.ReadArea(id);
            if (!source.Sea && !next.Sea || !field.Nodes.TryGetValue(id, out var node)
                || !campaign && next.Sea && pressure[id] >= SafetyHp(id, unit, coverHp) * .4
                || !rules.CanEnter(next, passenger, board.Country, board.Alliance)) continue;
            var candidate = new Route(id, node.Landing, node.Distance + 1, friendly);
            if (!best.HasValue || candidate.Steps < best.Value.Steps
                || candidate.Steps == best.Value.Steps && (board.Areas[candidate.Landing].StrategicValue
                    > board.Areas[best.Value.Landing].StrategicValue
                    || candidate.Landing == best.Value.Landing && candidate.First < best.Value.First)) best = candidate;
        }
        return best;
    }

    private double SafetyHp(int id, TacticalUnit unit, int coverHp)
    {
        var board = rules.Snapshot;
        if (!board.PostAttackPlanning) return unit.Hp;
        var area = rules.ReadArea(id);
        // Only an actual front defender, or an explicitly planned moving screen,
        // can absorb fire. A distant nominal fleet supplies no imaginary cover.
        double resident = area.Owner == board.Country && area.Units.Length > 0
            ? TacticalUnitStrength.Evaluate(area.Units[0]).Durability : 0;
        return Math.Max(unit.Hp, Math.Max(coverHp, resident));
    }
}
