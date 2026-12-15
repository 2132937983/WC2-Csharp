namespace WC2.AI;

/// <summary>Turn-independent objectives over a detached board. Holds map distance
/// fields, not live units or executable routes. Tactical planners still decide
/// legal paths, damage and occupation risk for each actual action.</summary>
internal sealed partial class TacticalCampaignPlan
{
    private const int Unreachable = int.MaxValue / 4;
    private readonly TacticalSnapshot board;
    private readonly CancellationToken token;
    private readonly int[][] incoming;
    private readonly Dictionary<(int Target, bool Sea), int[]> distances = new();
    private readonly Dictionary<int, AiOperation> landAssignments = new();
    private readonly bool hasDeployedPassengers;
    private readonly bool hasCoveringPassengers;
    private readonly AiOperation landingOperation;
    private readonly TacticalLandingDemand demand;
    internal AiCampaignState State { get; }
    internal AiOperation Landing => landingOperation;
    internal TacticalLandingDemand Demand => demand;
    internal IEnumerable<AiOperation> Footholds => State.Operations.Where(o => o.Kind is AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion);
    internal IEnumerable<AiOperation> Bridgeheads => State.Operations.Where(o => o.Kind == AiOperationKind.BridgeheadExpansion);
    internal IEnumerable<AiOperation> CoastalDefense => State.Operations.Where(o => o.Kind == AiOperationKind.CoastalDefense);
    internal TacticalLandingCost Seed => board.LandingCosts?.Where(c => Footholds.Any(o => o.Target == c.Area)
            && board.Areas[c.Area].Units.Count(u => u.Hp > 0 && !u.Definition.IsNavy()) < 2)
        .OrderBy(c => c.Money + c.Industry * 2d).ThenBy(c => c.Area).FirstOrDefault() ?? Demand?.Seed;
    internal string Signature => string.Join(";", State.Operations.Select(o => o.ToString()
        + ":ring=" + string.Join(',', o.ExpansionRing ?? []) + ":route=" + string.Join(',', o.RouteAreas ?? [])))
        + ":" + Seed?.ToString() + ":" + State.LandingLossTurn;

    internal TacticalCampaignPlan(TacticalSnapshot board, CancellationToken token)
    {
        this.board = board;
        this.token = token;
        var landingAccess = TacticalLandingAccess.Resolve(board, token);
        hasDeployedPassengers = board.Areas.Any(a => a.Enabled && a.Owner == board.Country && a.Sea
            && a.Units.Any(u => !u.Definition.IsNavy()));
        incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
        // Ownership, rather than dispatching a move, completes the voyage. This
        // also migrates old saves whose Landing still names an owned beach.
        var old = (board.CampaignState?.Operations ?? []).Select(o => o.Kind == AiOperationKind.Landing
            && o.Target >= 0 && o.Target < board.Areas.Length && OwnLand(board.Areas[o.Target])
                ? TacticalBridgeheadLifecycle.FromLanding(o, board) : o)
            .Select(o => o.Kind == AiOperationKind.BridgeheadExpansion ? TacticalBridgeheadLifecycle.Review(o, board) : o)
            .Where(o => o != null).ToArray();
        var coastal = TacticalCoastalDefense.Plan(board, token);
        bool wantsLanding = hasDeployedPassengers || board.Maritime?.Active == true
            || board.Maritime?.Coasts.Count > 0
            || old.Any(o => o.Kind == AiOperationKind.Landing);
        int landLimit = Math.Max(0, board.Policy.MaxOperations - (wantsLanding ? 1 : 0) - coastal.Length);
        var operations = old.Where(o => (o.Kind is AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion) && o.Target >= 0
                && o.Target < board.Areas.Length && OwnLand(board.Areas[o.Target]))
            .DistinctBy(o => o.Target).OrderByDescending(o => o.LastProgressTurn).ThenBy(o => o.Target)
            .Take(Math.Max(0, landLimit)).ToList();
        var seen = new HashSet<int>();
        foreach (var home in board.Areas.Where(OwnLand))
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(home.Id)) continue;
            var members = new List<int>();
            var pending = new Queue<int>(); pending.Enqueue(home.Id);
            while (pending.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                members.Add(id);
                foreach (int next in board.Areas[id].Neighbors)
                    if (OwnLand(board.Areas[next]) && seen.Add(next)) pending.Enqueue(next);
            }
            if (operations.Count >= landLimit) continue;
            var previous = old.FirstOrDefault(o => o.Kind == AiOperationKind.Land && members.Contains(o.Origin));
            var candidates = members.SelectMany(id => board.Areas[id].Neighbors).Distinct()
                .Select(id => board.Areas[id]).Where(a => !a.Sea && Hostile(a)).ToArray();
            var operation = Retain(previous);
            if (operation == null)
            {
                var target = candidates.OrderBy(a => a.Id == previous?.Target)
                    .ThenByDescending(TacticalPreferences.LandObjectiveValue)
                    .ThenBy(a => a.Id).FirstOrDefault();
                if (target != null) operation = Create(AiOperationKind.Land, previous?.Origin ?? home.Id, target.Id);
            }
            if (operation == null) continue;
            operations.Add(operation);
            foreach (int id in members) landAssignments[id] = operation;
        }
        var oldLanding = old.FirstOrDefault(o => o.Kind == AiOperationKind.Landing);
        int landingLossTurn = board.CampaignState?.LandingLossTurn ?? -1;
        bool targetInvalid = oldLanding != null && (oldLanding.Target < 0 || oldLanding.Target >= board.Areas.Length
            || !Hostile(board.Areas[oldLanding.Target]) && !OwnLand(board.Areas[oldLanding.Target])
            || !landingAccess.Allows(oldLanding.Target));
        // Allied acquisition or an opened land corridor invalidates the objective,
        // not our assault force. Re-evaluate without imposing a wipeout cooldown.
        if (targetInvalid) landingLossTurn = -1;
        bool assaultLost = !targetInvalid && oldLanding?.AssaultCommitted == true && !HasLandingAssault(oldLanding.Target);
        if (assaultLost) landingLossTurn = board.Turn;
        var landing = assaultLost || targetInvalid ? null : Retain(oldLanding);
        bool canFormAssault = board.Areas.Any(a => a.Owner == board.Country && Passable(a)
            && a.Units.Any(IsAssault));
        if (landing == null && landingLossTurn != board.Turn && canFormAssault
            && (board.Maritime?.Active == true || hasDeployedPassengers || board.Maritime?.Coasts.Count > 0))
        {
            // One committed beachhead per country in this first v4 iteration.
            // A multi-source sea search finds candidates without running BFS
            // separately for every island or every passenger.
            var travel = Enumerable.Repeat(Unreachable, board.Areas.Length).ToArray();
            var queue = new Queue<int>();
            foreach (var area in board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country))
            {
                if (area.Sea) { travel[area.Id] = 0; queue.Enqueue(area.Id); }
                else if (board.Maritime?.Coasts.ContainsKey(area.Id) == true)
                    foreach (int next in area.Neighbors.Where(n => board.Areas[n].Sea && Passable(board.Areas[n])))
                        if (travel[next] > 1) { travel[next] = 1; queue.Enqueue(next); }
            }
            while (queue.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                foreach (int next in board.Areas[id].Neighbors)
                    if (Passable(board.Areas[next]) && travel[next] > travel[id] + 1)
                    {
                        travel[next] = travel[id] + 1;
                        if (board.Areas[next].Sea) queue.Enqueue(next);
                    }
            }
            var target = board.Areas.Where(a => !a.Sea && Hostile(a) && travel[a.Id] < Unreachable
                && landingAccess.Allows(a.Id)
                && (board.Maritime?.Active != true || board.Maritime.TargetsCountry(a.Owner)))
                .OrderBy(a => a.Id == oldLanding?.Target)
                .ThenByDescending(a => TacticalPreferences.LandingObjectiveValue(a, travel[a.Id]))
                .ThenBy(a => a.Id).FirstOrDefault();
            int origin = board.Areas.Where(OwnLand).OrderBy(a => a.Id).Select(a => a.Id).FirstOrDefault(-1);
            if (target != null && origin >= 0) landing = Create(AiOperationKind.Landing, origin, target.Id);
        }
        if (landing != null)
        {
            landing = TacticalLandingVoyage.Review(board, landing, token);
            landing = landing with { AssaultCommitted = landing.AssaultCommitted || HasLandingAssault(landing.Target) };
            operations.Add(landing);
        }
        operations.AddRange(coastal.Take(Math.Max(0, board.Policy.MaxOperations - operations.Count)));
        State = new() { Operations = operations.ToArray(), LandingLossTurn = landingLossTurn,
            StrategicOperations = board.CampaignState?.StrategicOperations ?? [] };
        landingOperation = landing;
        hasCoveringPassengers = landing != null && board.Areas.Any(a => a.Owner == board.Country
            && a.Sea && LandingDistance(a.Id) < Unreachable && a.Units.Any(u => !u.Definition.IsNavy()));
        // Fully build before publishing the shared snapshot to sector workers.
        demand = landing == null ? null : new(board, this, token);
    }

}
