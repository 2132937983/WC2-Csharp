namespace WC2.AI;

/// <summary>Two linear reverse searches per land snapshot, not per unit.
/// Ordinary departures use land distance; a stalled-front bypass is a separate
/// source/target permission and never turns a fighting continent into an island.</summary>
internal sealed class TacticalLandDeparture
{
    private readonly TacticalSnapshot observed;
    private readonly TacticalSecondFrontAccess regions;
    private readonly int[] nearestEnemy;
    private readonly bool[] freeEnemy;
    internal const int Unreachable = int.MaxValue / 4;

    internal TacticalLandDeparture(TacticalSnapshot board, TacticalSecondFrontAccess regions, CancellationToken token)
    {
        observed = board; this.regions = regions;
        nearestEnemy = Enumerable.Repeat(Unreachable, board.Areas.Length).ToArray();
        freeEnemy = new bool[board.Areas.Length];
        bool Land(int id) => board.Areas[id] is { Enabled: true, Sea: false, Spectator: false };
        bool Corridor(int id) => Land(id) && (board.Areas[id].Owner < 0 || board.Areas[id].Owner == board.Country
            || board.Areas[id].Alliance != board.Alliance);
        bool Hostile(int id) => Land(id) && board.Areas[id].Owner >= 0 && board.Areas[id].Alliance != board.Alliance;
        var incoming = Enumerable.Range(0, board.Areas.Length).Select(_ => new List<int>()).ToArray();
        // Proximity is a continental fact: an allied buffer is not an ocean.
        // Movement permission is separate and still excludes allied land below.
        foreach (var area in board.Areas.Where(a => Land(a.Id)))
            foreach (int next in area.Neighbors.Where(Land)) incoming[next].Add(area.Id);
        var queue = new Queue<int>();
        foreach (var area in board.Areas.Where(a => Hostile(a.Id)))
        { nearestEnemy[area.Id] = 0; queue.Enqueue(area.Id); }
        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int previous in incoming[id])
                if (nearestEnemy[previous] > nearestEnemy[id] + 1)
                { nearestEnemy[previous] = nearestEnemy[id] + 1; queue.Enqueue(previous); }
        }
        foreach (var area in board.Areas.Where(a => Hostile(a.Id) && a.Units.All(u => u.Hp <= 0)))
        { freeEnemy[area.Id] = true; queue.Enqueue(area.Id); }
        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int previous in incoming[id])
                if (Corridor(previous) && !freeEnemy[previous]
                    && (!Hostile(previous) || board.Areas[previous].Units.All(u => u.Hp <= 0)))
                { freeEnemy[previous] = true; queue.Enqueue(previous); }
        }
    }

    internal int NearestEnemy(int source) => source >= 0 && source < nearestEnemy.Length ? nearestEnemy[source] : 0;
    internal bool HasFreeEnemyLand(int source) => source >= 0 && source < freeEnemy.Length && freeEnemy[source];
    internal double NormalLikelihood(int source, int movement = -1)
    {
        if (source < 0 || source >= observed.Areas.Length || observed.Areas[source] is not { Enabled: true, Sea: false } area
            || area.Owner != observed.Country) return 0;
        int distance = NearestEnemy(source);
        if (distance >= Unreachable) return 1;
        int horizon = movement < 0 ? observed.Policy.LandingDepartureEnemyDistance
            : Math.Max(observed.Policy.LandingDepartureEnemyDistance,
                TacticalTransportPlanner.LandSearchHorizon(movement, observed.Policy.TransportLandSearchOffset));
        return distance <= 1 ? 0 : (distance - 1d) / (distance - 1d + Math.Max(1, horizon));
    }
    internal bool Normal(int source, int movement = -1) => NormalLikelihood(source, movement)
        > Roll(observed.Country, observed.Turn, regions?.OwnRegion(source) ?? -1, 0x13a5ba1d);

    internal bool NormalTarget(int source, int target) => source >= 0 && target >= 0
        && source < observed.Areas.Length && target < observed.Areas.Length
        && (regions?.HasDirectContact(source) != true || !regions.SameCorridor(source, target));

    private static double Roll(int country, int turn, int region, uint salt)
    {
        uint roll = unchecked((uint)(country * 73856093) ^ (uint)(turn * 19349663)
            ^ (uint)(region * 83492791) ^ salt);
        roll ^= roll >> 16; roll *= 0x7feb352d; roll ^= roll >> 15;
        return (roll % 10000) / 10000d;
    }

    internal bool Staging(TacticalSnapshot board, int source)
    {
        if (source < 0 || source >= board.Areas.Length || board.Areas[source].Sea
            || board.Areas[source].Owner != board.Country || regions?.HasDirectContact(source) != true
            || NearestEnemy(source) < board.Policy.LandingBypassStagingDepth || HasFreeEnemyLand(source)) return false;
        int region = regions.OwnRegion(source);
        return (board.Operational?.Operations ?? board.CampaignState?.StrategicOperations ?? []).Any(o =>
            TacticalLandAttackProgress.Stalled(board, o, board.Policy.LandBypassStallTurns)
            && regions.OwnRegion(o.Anchor) == region);
    }

    internal bool Bypass(TacticalSnapshot board, TacticalLandingAccess access, int source, int target)
    {
        if (!Staging(board, source) || !regions.SameCorridor(source, target) || !access.Allows(target)
            || !double.IsFinite(access.BarrierHp(target))) return false;
        return Roll(board.Country, board.Turn, regions.OwnRegion(source), 0x4f1bbcdc) < board.Policy.LandingBypassProbability;
    }
}

internal static class TacticalLandAttackProgress
{
    internal static int IdleTurns(TacticalSnapshot board, TacticalStrategicOperation operation)
    {
        int paused = operation.SuspendedTurns + (operation.Activity == AiPlanActivity.Suspended
            ? Math.Max(0, board.Turn - Math.Max(operation.LastProgressTurn, operation.SuspendedSinceTurn)) : 0);
        return Math.Max(0, board.Turn - Math.Max(operation.StartedTurn, operation.LastProgressTurn) - paused);
    }
    internal static bool Stalled(TacticalSnapshot board, TacticalStrategicOperation operation, int turns) =>
        operation is { Maritime: false, Goal: StrategicGoal.Capture }
        && operation.Approach is not (StrategicApproach.Hold or StrategicApproach.Withdraw)
        && operation.Target >= 0 && operation.Target < board.Areas.Length
        && board.Areas[operation.Target] is { Sea: false, Enabled: true } target
        && target.Owner >= 0 && target.Alliance != board.Alliance && IdleTurns(board, operation) >= turns;
}
