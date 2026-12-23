namespace WC2.AI;

internal sealed partial class TacticalCampaignPlan
{
    private bool Passable(TacticalArea a) => a.Enabled && !a.Spectator;
    private static bool IsAssault(TacticalUnit u) => u.Hp > 0 && !u.Definition.IsNavy()
        && !TacticalAmphibiousRoles.FireSupport(u);

    // Only deployed assault troops sustain a landing commitment. Home reserves,
    // escorts and ranged batteries are not evidence that the landing force survived.
    private bool HasLandingAssault(int target)
    {
        if (target < 0 || target >= board.Areas.Length) return false;
        var sea = Field(target, true);
        if (board.Areas.Any(a => Passable(a) && a.Owner == board.Country && a.Sea
            && sea[a.Id] < Unreachable && a.Units.Any(IsAssault))) return true;
        if (!OwnLand(board.Areas[target])) return false;
        var seen = new HashSet<int> { target };
        var queue = new Queue<int>(); queue.Enqueue(target);
        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            if (board.Areas[id].Units.Any(IsAssault)) return true;
            foreach (int next in board.Areas[id].Neighbors)
                if (OwnLand(board.Areas[next]) && seen.Add(next)) queue.Enqueue(next);
        }
        return false;
    }
    private bool OwnLand(TacticalArea a) => Passable(a) && !a.Sea && a.Owner == board.Country;
    private bool Hostile(TacticalArea a) => Passable(a) && a.Owner >= 0 && a.Alliance != board.Alliance;
    private static int Hp(TacticalArea area) => (int)Math.Min(int.MaxValue, area.Units.Sum(u => (long)Math.Max(0, u.Hp)));

    private AiOperation Create(AiOperationKind kind, int origin, int target) =>
        new(kind, origin, target, board.Turn, board.Turn, BestDistance(kind, target), Hp(board.Areas[target]));

    private AiOperation Retain(AiOperation previous)
    {
        if (previous == null || previous.Origin < 0 || previous.Origin >= board.Areas.Length
            || previous.Target < 0 || previous.Target >= board.Areas.Length
            || !OwnLand(board.Areas[previous.Origin])) return null;
        var target = board.Areas[previous.Target];
        if (target.Sea || !Hostile(target)) return null;
        int distance = BestDistance(previous.Kind, previous.Target);
        int hp = Hp(target);
        bool connected = previous.Kind != AiOperationKind.Land || Field(previous.Target, false)[previous.Origin] < Unreachable;
        var review = AiLongTermLifecycle.RetainObjective(previous, board.Turn, distance, hp,
            board.Policy.OperationStallTurns, Unreachable, connected);
        if (review.Outcome != AiPlanOutcome.Continue)
            lifecycleState = AiLongTermLifecycle.Record(lifecycleState, previous, review.Outcome, board.Turn, review.Reason);
        return (AiOperation)review.After;
    }

    private AiOperation ReviewLocalBase(AiOperation operation)
    {
        var review = TacticalBridgeheadLifecycle.Review(operation, board);
        if (review == null)
            lifecycleState = AiLongTermLifecycle.Record(lifecycleState, operation,
                OwnLand(board.Areas[operation.Target]) ? AiPlanOutcome.Completed : AiPlanOutcome.Failed,
                board.Turn, OwnLand(board.Areas[operation.Target]) ? "expansion ring held for required duration" : "local base lost");
        return review;
    }

    private HashSet<int> LandingMass(int target)
    {
        var mass = new HashSet<int>();
        if (target < 0 || target >= board.Areas.Length || board.Areas[target].Sea) return mass;
        bool Eligible(TacticalArea area) => Passable(area) && !area.Sea
            && (area.Owner < 0 || area.Alliance != board.Alliance);
        if (!Eligible(board.Areas[target])) return mass;
        var queue = new Queue<int>();
        mass.Add(target); queue.Enqueue(target);
        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int next in board.Areas[id].Neighbors)
                if (next >= 0 && next < board.Areas.Length && Eligible(board.Areas[next]) && mass.Add(next))
                    queue.Enqueue(next);
        }
        return mass;
    }

}
