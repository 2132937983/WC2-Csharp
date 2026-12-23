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
    private AiCampaignState lifecycleState;
    private string operationSignature, eliminationSignature;
    internal AiCampaignState State
    {
        get; private set;
    }
    // Called by the common orchestrator before sector workers receive the board.
    internal void AttachRegistry(AiCampaignState state)
    {
        State = state;
        RefreshSignatureParts();
    }
    internal AiOperation Landing => landingOperation;
    internal IEnumerable<AiOperation> Landings => State?.Operations.Where(o => o.Kind == AiOperationKind.Landing) ?? [];
    internal TacticalLandingDemand Demand => demand;
    internal TacticalSeaControlPlan SeaControl
    {
        get;
    }
    internal IEnumerable<AiOperation> Footholds => State.Operations.Where(o => o.Kind is AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion);
    internal IEnumerable<AiOperation> Bridgeheads => State.Operations.Where(o => o.Kind == AiOperationKind.BridgeheadExpansion);
    internal IEnumerable<AiOperation> CoastalDefense => State.Operations.Where(o => o.Kind == AiOperationKind.CoastalDefense);
    internal TacticalLandingCost Seed => board.LandingCosts?.Where(c => Footholds.Any(o => o.Target == c.Area)
            && board.Areas[c.Area].Units.Count(u => u.Hp > 0 && !u.Definition.IsNavy()) < 2)
        .OrderBy(c => c.Money + c.Industry * 2d).ThenBy(c => c.Area).FirstOrDefault() ?? Demand?.Seed;
    internal string Signature => operationSignature
        + ":" + Seed?.ToString() + ":" + State.LandingLossTurn + ":sea=" + SeaControl?.Signature
        + ":funding=" + board.MaritimeFunding + ":eliminate=" + eliminationSignature
        + ":landingRegion=" + board.LandingRegion?.Signature;

    private void RefreshSignatureParts()
    {
        operationSignature = string.Join(";", State.Operations.Select(o => o.ToString()
            + ":ring=" + string.Join(',', o.ExpansionRing ?? []) + ":route=" + string.Join(',', o.RouteAreas ?? [])));
        eliminationSignature = string.Join(';', State.Operations.Where(o => o.Elimination != null)
            .Select(o => o.PlanKey + ":" + string.Join(',', o.Elimination.CriticalAreas)));
    }

    internal TacticalCampaignPlan(TacticalSnapshot board, CancellationToken token)
    {
        this.board = board;
        this.token = token;
        lifecycleState = AiLongTermLifecycle.ReviewOwnership(board.CampaignState ?? new(), new TacticalPlanWorld(board)).State;
        var landingAccess = TacticalLandingAccess.Resolve(board, token);
        hasDeployedPassengers = board.Areas.Any(a => a.Enabled && a.Owner == board.Country && a.Sea
            && a.Units.Any(u => !u.Definition.IsNavy()));
        incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
        // Ownership, rather than dispatching a move, completes the voyage. This
        // also migrates old saves whose Landing still names an owned beach.
        var old = lifecycleState.Operations
            .Select(o => o.Kind == AiOperationKind.BridgeheadExpansion ? ReviewLocalBase(o) : o)
            .Where(o => o != null).ToArray();
        bool regionalNavy = board.AdaptivePlanning && board.Policy.SeaControlMaxPlans > 0;
        // The regional service replaces coastal defense, rather than running a
        // second naval assessment and discarding its result on every snapshot.
        var coastal = regionalNavy ? [] : TacticalCoastalDefense.Plan(board, token);
        var secondFrontSources = landingAccess.SecondFront?.Sources(board) ?? [];
        bool seeksSecondFront = secondFrontSources.Length > 0 && board.Areas.Any(a => Hostile(a) && !a.Sea
            && landingAccess.SecondFront.AnyOpportunity(a.Id, secondFrontSources));
        bool hasLandingOpportunity = board.LandingRegion?.Candidates is { Length: > 0 };
        var elimination = board.AdaptivePlanning ? new TacticalEliminationPlan(board with
        {
            CampaignState = lifecycleState
        }, token) : null;
        if (elimination != null)
            lifecycleState = elimination.State;
        bool wantsLanding = !board.AdaptivePlanning && (seeksSecondFront || hasDeployedPassengers || board.Maritime?.Active == true
            || board.Maritime?.Coasts.Count > 0
            || old.Any(o => o.Kind == AiOperationKind.Landing));
        var eliminate = elimination?.Operations.Take(Math.Max(0, board.Policy.MaxOperations - (wantsLanding ? 1 : 0))).ToArray() ?? [];
        int landLimit = Math.Max(0, board.Policy.MaxOperations - (wantsLanding ? 1 : 0) - coastal.Length - eliminate.Length);
        var operations = old.Where(o => (o.Kind is AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion) && o.Target >= 0
                && o.Target < board.Areas.Length && OwnLand(board.Areas[o.Target]))
            .DistinctBy(o => o.Target).OrderByDescending(o => o.LastProgressTurn).ThenBy(o => o.Target)
            .Take(Math.Max(0, landLimit)).ToList();
        operations.AddRange(eliminate);
        if (board.AdaptivePlanning)
            foreach (var legacyLand in old.Where(o => o.Kind == AiOperationKind.Land))
                lifecycleState = AiLongTermLifecycle.Record(lifecycleState, legacyLand, AiPlanOutcome.Cancelled,
                    board.Turn, "legacy land objective superseded by regional intent");
        var seen = new HashSet<int>();
        foreach (var home in board.Areas.Where(a => !board.AdaptivePlanning && OwnLand(a)))
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(home.Id))
                continue;
            var members = new List<int>();
            var pending = new Queue<int>();
            pending.Enqueue(home.Id);
            while (pending.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                members.Add(id);
                foreach (int next in board.Areas[id].Neighbors)
                    if (OwnLand(board.Areas[next]) && seen.Add(next))
                        pending.Enqueue(next);
            }
            if (operations.Count >= landLimit)
                continue;
            var previous = old.FirstOrDefault(o => o.Kind == AiOperationKind.Land && members.Contains(o.Origin));
            var candidates = members.SelectMany(id => board.Areas[id].Neighbors).Distinct()
                .Select(id => board.Areas[id]).Where(a => !a.Sea && Hostile(a)).ToArray();
            var operation = Retain(previous);
            if (operation == null)
            {
                var target = candidates.OrderBy(a => a.Id == previous?.Target)
                    .ThenByDescending(TacticalPreferences.LandObjectiveValue)
                    .ThenBy(a => a.Id).FirstOrDefault();
                if (target != null)
                    operation = Create(AiOperationKind.Land, previous?.Origin ?? home.Id, target.Id);
            }
            if (operation == null)
                continue;
            operations.Add(operation);
            foreach (int id in members)
                landAssignments[id] = operation;
        }
        AiOperation oldLanding = old.FirstOrDefault(o => o.Kind == AiOperationKind.Landing);
        // Landing clusters are execution-time ordinary force groups. They no
        // longer short-circuit campaign planning or replace the landing plan.
        // The campaign below selects the current landing objective from the
        // generic coastal/sea candidates, while Requests() later gives any
        // existing cluster its local voyage task.
        // A landing operation represents a region.  Retain the current coast
        // while it remains competitive, but redirect before it becomes a dead
        // end when another candidate can establish the same land front faster.
        if (oldLanding != null && board.LandingRegion?.Candidates is { Length: > 0 } regionCandidatesLive)
        {
            var current = regionCandidatesLive.FirstOrDefault(c => c.Target == oldLanding.Target);
            var alternative = regionCandidatesLive
                .Where(c => c.Target != oldLanding.Target
                    && c.Target >= 0 && c.Target < board.Areas.Length
                    && !OwnLand(board.Areas[c.Target])
                    && (board.Areas[c.Target].Owner < 0 || Hostile(board.Areas[c.Target])))
                .OrderBy(c => c.EstablishmentTime).ThenByDescending(c => c.Value).FirstOrDefault();
            bool currentInvalid = current == null;
            bool materiallySlower = current != null && alternative != null
                && alternative.EstablishmentTime + board.Policy.LandingChoiceDistanceSlack < current.EstablishmentTime;
            bool materiallySafer = current != null && alternative != null
                && alternative.EstablishmentTime <= current.EstablishmentTime + board.Policy.LandingChoiceDistanceSlack
                && alternative.LossBudget + .25 < current.LossBudget;
            if (alternative != null && (currentInvalid || materiallySlower || materiallySafer))
            {
                lifecycleState = AiLongTermLifecycle.Record(lifecycleState, oldLanding,
                    AiPlanOutcome.Redirected, board.Turn,
                    $"landing region switched from {oldLanding.Target} to {alternative.Target}");
                oldLanding = oldLanding with
                {
                    Origin = alternative.Origin >= 0 ? alternative.Origin : oldLanding.Origin,
                    Target = alternative.Target,
                    BestDistance = alternative.EstablishmentTime,
                    TargetHp = Hp(board.Areas[alternative.Target]),
                    LastProgressTurn = board.Turn,
                    RouteAreas = null,
                    RouteBlocker = -1,
                    RequiresBreakthrough = false
                };
            }
        }
        int landingLossTurn = lifecycleState.LandingLossTurn;
        bool targetInvalid = oldLanding != null && (oldLanding.Target < 0 || oldLanding.Target >= board.Areas.Length
            || !Hostile(board.Areas[oldLanding.Target]) && !OwnLand(board.Areas[oldLanding.Target])
            || !TacticalLandingAccess.AllowsObjective(board, oldLanding.Target, oldLanding));
        // Allied acquisition or an opened land corridor invalidates the objective,
        // not our assault force. Re-evaluate without imposing a wipeout cooldown.
        if (targetInvalid)
            landingLossTurn = -1;
        if (targetInvalid)
            lifecycleState = AiLongTermLifecycle.Record(lifecycleState, oldLanding, AiPlanOutcome.Cancelled,
            board.Turn, "landing target invalid or land corridor reopened");
        bool assaultLost = !targetInvalid && oldLanding?.AssaultCommitted == true && !HasLandingAssault(oldLanding.Target);
        if (assaultLost)
        {
            landingLossTurn = board.Turn;
            lifecycleState = AiLongTermLifecycle.Record(lifecycleState, oldLanding, AiPlanOutcome.Failed,
                board.Turn, "all deployed landing assault troops lost");
        }
        var landing = assaultLost || targetInvalid ? null : Retain(oldLanding);
        bool canFormAssault = board.Areas.Any(a => a.Owner == board.Country && Passable(a)
            && a.Units.Any(IsAssault));
        if (landing == null && landingLossTurn != board.Turn && canFormAssault
            && (seeksSecondFront || hasLandingOpportunity || board.Maritime?.Active == true
                || hasDeployedPassengers || board.Maritime?.Coasts.Count > 0))
        {
            // One committed beachhead per country in this first v4 iteration.
            // A multi-source sea search finds candidates without running BFS
            // separately for every island or every passenger.
            var travel = Enumerable.Repeat(Unreachable, board.Areas.Length).ToArray();
            int defaultOrigin = board.Areas.Where(OwnLand).OrderBy(a => a.Id).Select(a => a.Id).FirstOrDefault(-1);
            var origins = Enumerable.Repeat(defaultOrigin, board.Areas.Length).ToArray();
            var queue = new Queue<int>();
            foreach (var area in board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country))
            {
                if (area.Sea)
                {
                    travel[area.Id] = 0;
                    origins[area.Id] = area.Neighbors.Where(id => OwnLand(board.Areas[id])).Order().FirstOrDefault(defaultOrigin);
                    queue.Enqueue(area.Id);
                }
                else if (board.Maritime?.Coasts.ContainsKey(area.Id) == true)
                    foreach (int next in area.Neighbors.Where(n => board.Areas[n].Sea && Passable(board.Areas[n])))
                        if (travel[next] > 1)
                        {
                            travel[next] = 1;
                            origins[next] = area.Id;
                            queue.Enqueue(next);
                        }
            }
            while (queue.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                foreach (int next in board.Areas[id].Neighbors)
                    if (Passable(board.Areas[next]) && travel[next] > travel[id] + 1)
                    {
                        travel[next] = travel[id] + 1;
                        origins[next] = origins[id];
                        if (board.Areas[next].Sea)
                            queue.Enqueue(next);
                    }
            }
            var regionCandidates = board.LandingRegion?.Candidates.ToDictionary(c => c.Target);
            var regionTargets = board.LandingRegion?.Candidates
                .Select(c => c.Target)
                .Where(id => id >= 0 && id < board.Areas.Length)
                .Select(id => board.Areas[id]) ?? [];
            var candidates = board.Areas.Where(a => !a.Sea && Hostile(a)
                && (board.Maritime?.Active != true || board.Maritime.TargetsCountry(a.Owner)))
                .Concat(regionTargets)
                .Where(a => !a.Sea && a.Owner != board.Country && a.Alliance != board.Alliance)
                .DistinctBy(a => a.Id).ToArray();
            var choices = new List<(TacticalArea Area, int Origin, int Distance, bool Second)>();
            var frontOutput = landingAccess.SecondFront?.FrontOutputs(board);
            foreach (var target in candidates.Where(a => travel[a.Id] < Unreachable
                && (landingAccess.Allows(a.Id) || a.Owner < 0)))
            {
                double barrier = landingAccess.BarrierHp(target.Id);
                bool worthwhile = target.Owner < 0 || !board.AdaptivePlanning || !double.IsFinite(barrier)
                    || travel[target.Id] < barrier / Math.Max(1, frontOutput[target.Id])
                        * board.Policy.LandingLandBypassPreference;
                if (worthwhile)
                    choices.Add((target, board.AdaptivePlanning ? origins[target.Id] : defaultOrigin, travel[target.Id], false));
            }
            if (board.AdaptivePlanning && landingAccess.SecondFront is { } secondFront)
            {
                var sources = secondFrontSources;
                if (sources.Length > 0)
                {
                    var alternative = secondFront.SeaTravel(board, sources, token);
                    foreach (var target in candidates.Where(a => alternative.Distance[a.Id] < Unreachable
                        && secondFront.Opens(a.Id, alternative.Origin[a.Id])))
                        choices.Add((target, alternative.Origin[target.Id], alternative.Distance[target.Id], true));
                }
            }
            int nearest = choices.Select(c => regionCandidates?.GetValueOrDefault(c.Area.Id)?.EstablishmentTime ?? c.Distance)
                .DefaultIfEmpty(Unreachable).Min();
            var selected = choices.Where(c => !board.AdaptivePlanning
                    || (regionCandidates?.GetValueOrDefault(c.Area.Id)?.EstablishmentTime ?? c.Distance)
                        <= nearest + board.Policy.LandingChoiceDistanceSlack)
                .OrderBy(c => c.Area.Id == oldLanding?.Target)
                .ThenBy(c => regionCandidates?.GetValueOrDefault(c.Area.Id)?.EstablishmentTime ?? c.Distance)
                .ThenByDescending(c => TacticalPreferences.LandingObjectiveValue(c.Area,
                    regionCandidates?.GetValueOrDefault(c.Area.Id)?.EstablishmentTime ?? c.Distance)
                    + (c.Second ? board.Policy.LandingSecondFrontPreference : 0))
                .ThenBy(c => c.Area.Id).ThenBy(c => c.Origin).FirstOrDefault();
            if (selected.Area != null && selected.Origin >= 0)
                landing = Create(AiOperationKind.Landing, selected.Origin, selected.Area.Id) with
                {
                    SecondFront = selected.Second
                };
            if (landing == null && canFormAssault
                && board.Policy.SeaControlMaxPlans > 0
                && (board.Maritime?.Active == true || board.Maritime?.Coasts.Count > 0))
            {
                var fallback = board.LandingRegion?.Selected;
                int target = fallback is { Target: >= 0 } && board.Areas[fallback.Target].Owner >= 0
                    && board.Areas[fallback.Target].Alliance != board.Alliance ? fallback.Target : board.Areas
                    .Where(a => Passable(a) && !a.Sea && a.Owner >= 0 && a.Owner != board.Country
                        && a.Alliance != board.Alliance
                        && a.Neighbors.Any(id => Passable(board.Areas[id]) && board.Areas[id].Sea))
                    .OrderByDescending(a => a.StrategicValue).ThenBy(a => a.Id)
                    .Select(a => a.Id).FirstOrDefault(-1);
                int origin = board.Areas.Where(OwnLand)
                    .Where(a => a.Neighbors.Any(id => board.Areas[id].Sea))
                    .OrderBy(a => a.Id).Select(a => a.Id)
                    .FirstOrDefault(defaultOrigin);
                if (origin >= 0 && target >= 0)
                    landing = Create(AiOperationKind.Landing, origin, target);
            }
        }
        if (landing != null)
        {
            bool defer = !HasLandingAssault(landing.Target) && board.MaritimeFunding?.DeferLanding(board, landing.Target) == true;
            landing = AiLongTermLifecycle.SetActivity(landing, defer ? AiPlanActivity.Suspended : AiPlanActivity.Active, board.Turn,
                "land defence packages and landing seed cannot both be funded");
            landing = TacticalLandingVoyage.Review(board, landing, token);
            landing = landing with
            {
                AssaultCommitted = landing.AssaultCommitted || HasLandingAssault(landing.Target)
            };
            operations.Add(landing);
            // Keep one landing plan per connected hostile landmass. The first
            // plan remains the compatibility view exposed as Campaign.Landing.
            // Other plans receive stable target-based keys and can be assigned
            // to separate local force groups.
            var usedMasses = new List<HashSet<int>> { LandingMass(landing.Target) };
            foreach (var candidate in board.LandingRegion?.Candidates
                ?.OrderBy(c => c.EstablishmentTime).ThenBy(c => c.LossBudget)
                .Where(c => c.Target != landing.Target) ?? [])
            {
                if (operations.Count >= board.Policy.MaxOperations) break;
                var mass = LandingMass(candidate.Target);
                if (mass.Count == 0 || usedMasses.Any(m => m.Overlaps(mass))) continue;
                usedMasses.Add(mass);
                var secondary = Create(AiOperationKind.Landing,
                    candidate.Origin >= 0 ? candidate.Origin : landing.Origin, candidate.Target) with
                {
                    BestDistance = candidate.EstablishmentTime,
                    TargetHp = Hp(board.Areas[candidate.Target]),
                    KeyOverride = $"landing/{candidate.Target}"
                };
                operations.Add(secondary);
            }
        }
        if (regionalNavy)
        {
            SeaControl = new(board, landing, token, Math.Max(0, board.Policy.MaxOperations - operations.Count));
            operations.AddRange(SeaControl.Operations);
            foreach (var previousSea in old.Where(o => o.Kind == AiOperationKind.SeaControl))
                if (!SeaControl.Operations.Any(o => o.PlanKey == previousSea.PlanKey)
                    && SeaControl.Complete && (SeaControl.Missions.Any(m => m.Operation.PlanKey == previousSea.PlanKey
                            && m.Satisfied(board.Policy.SeaControlStrengthRatio))
                        || previousSea.SeaControl.SeaAreas.All(id => !board.Areas[id].Units.Any(u =>
                            u.Hp > 0 && u.Definition.IsNavy() && Hostile(board.Areas[id])))))
                    lifecycleState = AiLongTermLifecycle.Record(lifecycleState, previousSea, AiPlanOutcome.Completed,
                        board.Turn, "regional naval superiority established; landing preparation can continue");
        }
        else
            operations.AddRange(coastal.Take(Math.Max(0, board.Policy.MaxOperations - operations.Count)));
        State = AiLongTermLifecycle.Publish(lifecycleState, operations, regional: false, board.Turn)
            with
        {
            LandingLossTurn = landingLossTurn
        };
        landingOperation = landing;
        hasCoveringPassengers = landing != null && board.Areas.Any(a => a.Owner == board.Country
            && a.Sea && LandingDistance(a.Id) < Unreachable && a.Units.Any(u => !u.Definition.IsNavy()));
        // Fully build before publishing the shared snapshot to sector workers.
        demand = landing == null ? null : new(board, this, token);
        RefreshSignatureParts();
    }

}
