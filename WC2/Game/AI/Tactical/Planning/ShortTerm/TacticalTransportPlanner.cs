namespace WC2.AI;

/// <summary>Small, explicit coastal missions. Transport is not a generic combat
/// upgrade: require a passable sea corridor and an empty useful landing tile.
/// Subsequent turns re-evaluate the corridor rather than blindly sailing onward.</summary>
internal static class TacticalTransportPlanner
{
    internal static bool PassengerAtSea(TacticalArea area, TacticalUnit unit) => area.Sea && !unit.Definition.IsNavy();
    internal static bool CanFightLanding(TacticalRules rules, TacticalArea area, TacticalUnit unit)
    {
        if (!rules.Snapshot.PostAttackPlanning || !PassengerAtSea(area, unit)
            || !unit.Active || !ActionMovementRules.CanAttack(unit.Definition.combat.attack, unit.Movement)) return false;
        // An immediately available hostile landing is preferred. Otherwise a
        // transported unit may help clear an occupied shore through real fire.
        if (!rules.Snapshot.PersistentPlanning
            && area.Neighbors.Select(rules.ReadArea).Any(a => !a.Sea && rules.Hostile(a)
            && a.Units.Length == 0 && rules.CanEnter(a, unit, area.Owner, area.Alliance))) return false;
        var route = rules.Snapshot.LandingRegion?.ClusterAt(area.Id)?.Route(area.Id).ToHashSet();
        return rules.Targets(area.Id, unit).Any(id => (!rules.ReadArea(id).Sea || rules.ReadArea(id).Type == PORT
                || route?.Contains(id) == true) && rules.Hostile(rules.ReadArea(id))
            && rules.ReadArea(id).Units.Length > 0);
    }
    internal static IEnumerable<TacticalProposal> Plan(TacticalRules rules, IEnumerable<TacticalArea> owned,
        double[] pressure, AiBudgetState budget, HashSet<long> reserved = null)
    {
        var board = rules.Snapshot;
        var routes = new TacticalSeaRoutes(rules, pressure);
        int committedBypass = TacticalLandingAccess.BypassTarget(board, board.Campaign?.LandingGoal ?? -1);
        foreach (var source in owned)
        {
            bool launchCandidate = !source.Sea && board.LandingRegion?.ClusterAt(source.Id)?.LaunchLand.Contains(source.Id) == true;
            if (source.Busy || !source.Sea && TacticalFrontline.Contact(board, source) && committedBypass < 0 && !launchCandidate) continue;
            // Do not immediately undo a completed coastal encirclement by
            // treating its sole blockading passenger as an idle landing mission.
            if (TacticalEncirclement.HoldsSeaRing(rules, source)) continue;
            foreach (var unit in source.Units.Where(u => !u.Definition.IsNavy()
                && (source.Sea || u.Active && u.Movement > 0)))
            {
                // Frontline contact is checked above; judge the sea route's own
                // danger instead of rejecting every coast with distant pressure.
                if (!source.Sea && reserved?.Contains(unit.Key) == true) continue;
                bool transported = (unit.Cards & (1 << (int)CARRIER)) != 0;
                var card = (board.TransportCards ?? []).Concat(board.Cards).FirstOrDefault(c => c.Area == source.Id && c.UnitKey == unit.Key
                    && c.Category == AiSpend.Enhancement && c.Buff == (int)CARRIER && budget.Allows(c, board, false));
                bool traceHeavy = Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1"
                    && unit.Definition.name.Contains("heavytank", StringComparison.OrdinalIgnoreCase);
                if (!transported && (card == null || source.Sea))
                {
                    if (traceHeavy) Log($"TRANSPORT FILTER [{board.Country}] area={source.Id} unit={unit.Key} result=skip-card card={card?.Id ?? -1} sea={source.Sea}");
                    continue;
                }
                // A cleared port is still a sea tile: ordinary land-landing
                // routes never select it. Finish the naval/ground battle by
                // actually occupying it with an already embarked unit.
                bool safeShore = source.Sea && source.Neighbors.Select(rules.ReadArea).Any(a =>
                    !a.Sea && a.Units.Length == 0 && (a.Owner < 0 || rules.Hostile(a))
                    && rules.CanEnter(a, unit, board.Country, board.Alliance));
                bool committedLanding = board.LandingRegion?.ClusterAt(source.Id) != null
                    || board.Campaign?.LandingGoal is >= 0 || board.Maritime?.Active == true;
                var threatenedFriendlyShore = source.Sea
                    ? source.Neighbors.Select(rules.ReadArea)
                        .Where(a => !a.Sea && a.Owner == board.Country && a.Units.Length > 0
                            && TacticalLandingBatches.HasRoom(board, a)
                            && TacticalLandingBatches.ReservedSlots(board, a) == 0)
                        .OrderByDescending(a => TacticalGarrison.NearbyThreat(board, a)
                            - a.Units.Sum(TacticalUnitStrength.EvaluatePower)).FirstOrDefault()
                    : null;
                if (threatenedFriendlyShore != null && !TacticalAmphibiousRoles.FireSupport(unit)
                    && TacticalGarrison.NearbyThreat(board, threatenedFriendlyShore)
                        > threatenedFriendlyShore.Units.Sum(TacticalUnitStrength.EvaluatePower)
                    && unit.Active && unit.Movement > 0)
                {
                    yield return new(AiAction.Move, source.Id, threatenedFriendlyShore.Id, unit.Slot, unit.Key,
                        720 + threatenedFriendlyShore.StrategicValue, "reinforce a threatened friendly bridgehead",
                        Destination: threatenedFriendlyShore.Id,
                        Sequence: new([new TacticalCommand(AiAction.Move, source.Id, threatenedFriendlyShore.Id,
                            unit.Key, threatenedFriendlyShore.Id, LandingObjective: threatenedFriendlyShore.Id)]),
                        OperationPriority: 3, ConvoyRendezvous: threatenedFriendlyShore.Id, CoordinatedConvoy: true);
                    continue;
                }
                if (committedLanding && source.Sea && unit.Active && unit.Movement > 0
                    && !TacticalAmphibiousRoles.FireSupport(unit))
                {
                    foreach (var shore in source.Neighbors.Select(rules.ReadArea).Where(a => !a.Sea
                        && rules.Hostile(a) && a.Units.Length > 0 && rules.CanEnter(a, unit, board.Country, board.Alliance)))
                    {
                        var forecast = rules.Forecast(source, shore, unit, shore.Units[0]);
                        if (forecast.Damage >= shore.Units[0].Hp
                            && ActionMovementRules.CanAttack(unit.Definition.combat.attack, unit.Movement))
                        {
                            yield return new(AiAction.Attack, source.Id, shore.Id, unit.Slot, unit.Key,
                                760 + shore.StrategicValue, "clear a weak adjacent shore before landing",
                                Sequence: new([new TacticalCommand(AiAction.Attack, source.Id, shore.Id, unit.Key)]),
                                OperationPriority: 2, ConvoyRendezvous: shore.Id, CoordinatedConvoy: true);
                            continue;
                        }
                    }
                }
                if (committedLanding && safeShore && !TacticalAmphibiousRoles.FireSupport(unit)
                    && unit.Active && unit.Movement > 0)
                {
                    var shore = source.Neighbors.Select(rules.ReadArea).First(a => !a.Sea && a.Units.Length == 0
                        && (a.Owner < 0 || rules.Hostile(a))
                        && rules.CanEnter(a, unit, board.Country, board.Alliance));
                    yield return new(AiAction.Move, source.Id, shore.Id, unit.Slot, unit.Key,
                        700 + shore.StrategicValue, "land immediately on a safe reachable shore", Destination: shore.Id,
                        Sequence: new([new TacticalCommand(AiAction.Move, source.Id, shore.Id, unit.Key, shore.Id,
                            Embarkation: false, LandingObjective: shore.Id)]), OperationPriority: 2,
                        ConvoyRendezvous: shore.Id, CoordinatedConvoy: true);
                    continue;
                }
                if (source.Sea && !safeShore && unit.Active && unit.Movement > 0)
                    foreach (int id in source.Neighbors)
                    {
                        var port = rules.ReadArea(id);
                        if (port.Type != PORT || port.Owner == board.Country
                            || port.Owner >= 0 && !rules.Hostile(port) || port.Units.Length > 0
                            || TacticalAmphibiousRoles.FireSupport(unit)
                            || !rules.CanEnter(port, unit, board.Country, board.Alliance)) continue;
                        yield return new(AiAction.Move, source.Id, id, unit.Slot, unit.Key,
                            180 + port.StrategicValue, "occupy a cleared port with an embarked unit", Destination: id,
                            Sequence: new([new(AiAction.Move, source.Id, id, unit.Key, id)]),
                            OperationPriority: 1, ConvoyRendezvous: id, CoordinatedConvoy: true);
                    }
                // While an overseas campaign is active, try its campaign
                // route before the generic transport search.  The generic
                // search may legitimately return a friendly coast when no
                // hostile field is currently complete, but that fallback made
                // ships and passengers oscillate home for one turn while the
                // landing objective was being rebuilt.
                var route = board.Maritime?.Active == true
                    ? routes.FindCampaign(source, unit) ?? routes.FindTransport(source, unit)
                    : routes.FindTransport(source, unit);
                if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1" && !source.Sea
                    && board.LandingRegion?.ClusterAt(source.Id) is { } traceCluster
                    && (traceCluster.DepartureLand.Contains(source.Id) || traceCluster.LaunchLand.Contains(source.Id)))
                    Log($"TRANSPORT CHECK [{board.Country}] area={source.Id} unit={unit.Key}:{unit.Definition.name} carrier={transported} card={card?.Id ?? -1} route={route?.First ?? -1}->{route?.Landing ?? -1} steps={route?.Steps ?? -1}");
                if (route is not { } best)
                {
                    if (traceHeavy) Log($"TRANSPORT FILTER [{board.Country}] area={source.Id} unit={unit.Key} result=skip-route");
                    continue;
                }
                int bypass = TacticalLandingAccess.BypassTarget(board, board.Campaign?.LandingGoal is >= 0
                    ? board.Campaign.LandingGoal : best.Landing, source.Id);
                // A unit in a resolved landing cluster is already an assigned
                // overseas departure.  Its ordinary land objective must not
                // veto embarkation; that guard is only for unrelated coastal
                // units which would otherwise abandon a reachable land front.
                var localCluster = !source.Sea ? board.LandingRegion?.ClusterAt(source.Id) : null;
                bool clusterDeparture = !source.Sea && localCluster is { }
                    && localCluster.DepartureLand.Contains(source.Id)
                    && TacticalLandingAccess.Resolve(board).Departure?.Normal(source.Id, TacticalUnitStrength.MaximumMovement(unit)) == true
                    && TacticalLandingAccess.Resolve(board).Departure.NormalTarget(source.Id, best.Landing);
                if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1" && !source.Sea
                    && unit.Definition.name.Contains("heavytank", StringComparison.OrdinalIgnoreCase))
                    Log($"TRANSPORT FILTER [{board.Country}] area={source.Id} unit={unit.Key} cluster={localCluster != null} departure={localCluster?.DepartureLand.Contains(source.Id) == true} normal={TacticalLandingAccess.Resolve(board).Departure?.Normal(source.Id, TacticalUnitStrength.MaximumMovement(unit))} normalTarget={TacticalLandingAccess.Resolve(board).Departure?.NormalTarget(source.Id, best.Landing)} bypass={bypass} best={best.Landing}");
                if (!source.Sea && board.AdaptivePlanning && !clusterDeparture && bypass < 0)
                {
                    if (traceHeavy) Log($"TRANSPORT FILTER [{board.Country}] area={source.Id} unit={unit.Key} result=skip-cluster-departure");
                    continue;
                }
                if (!source.Sea && !clusterDeparture && bypass < 0 && HasLandObjective(rules, source, unit,
                    LandSearchHorizon(TacticalUnitStrength.MaximumMovement(unit), board.Policy.TransportLandSearchOffset)))
                {
                    if (traceHeavy) Log($"TRANSPORT FILTER [{board.Country}] area={source.Id} unit={unit.Key} result=skip-land-objective");
                    continue;
                }
                var landing = rules.ReadArea(best.Landing);
                double missionScore = TacticalPreferences.TransportMissionValue(source.Sea, landing.StrategicValue, best.Steps, pressure[best.First]);
                // Once a safe land component is part of an active landing
                // cluster, feeding its assigned assault units is a committed
                // operation.  Let it outrank unrelated rear reinforcement;
                // otherwise the planner repeatedly spends the turn on local
                // cards and the cluster never gets its artillery/armour wave.
                double departurePreference = clusterDeparture ? TacticalLandingAccess.Resolve(board).Departure.NormalLikelihood(source.Id,
                    TacticalUnitStrength.MaximumMovement(unit)) : 0;
                if (clusterDeparture) missionScore += 900 * departurePreference;
                if (best.Friendly && board.Campaign?.LandingGoal is not >= 0
                    && landing.Neighbors.Any(id => !rules.ReadArea(id).Sea && rules.Hostile(rules.ReadArea(id)))) missionScore += 60;
                if (transported)
                {
                    if (best.Friendly)
                    {
                        // Friendly return is a per-turn landing candidate, not
                        // a terminal decision. If the source does not need to
                        // come home, replace it with the best continuing
                        // hostile route instead of dropping the unit entirely.
                        var voyage = new TacticalVoyagePreferences(board, rules.Cancellation);
                        if (!voyage.AllowsFriendlyReturn(source.Id, best.Landing))
                        {
                            var onward = routes.FindHostile(source, unit);
                            if (onward is not { } hostile)
                                continue;
                            best = hostile;
                            landing = rules.ReadArea(best.Landing);
                            missionScore = TacticalPreferences.TransportMissionValue(source.Sea,
                                landing.StrategicValue, best.Steps, pressure[best.First]);
                        }
                    }
                    // Candidate selection is refreshed for every passenger on
                    // every turn. Action readiness only gates submission after
                    // return/continuation/landing has been decided.
                    if (!unit.Active || unit.Movement <= 0)
                    {
                        if (traceHeavy) Log($"TRANSPORT FILTER [{board.Country}] area={source.Id} unit={unit.Key} result=skip-inactive active={unit.Active} ap={unit.Movement}");
                        continue;
                    }
                    if (best.Friendly && board.Maritime?.Active == true
                        && board.LandingRegion?.Selected is not null
                        && !routes.OriginNeedsReinforcement(source))
                        continue;
                    yield return new(AiAction.Move, source.Id, best.First, unit.Slot, unit.Key,
                        Math.Max(100, missionScore), best.Friendly ? "return to a legal friendly coast" : "land on nearest reachable hostile coast",
                        Destination: best.First, Sequence: new([new(AiAction.Move, source.Id, best.First, unit.Key,
                            best.First, Embarkation: !source.Sea, LandingBypassTarget: bypass, LandingObjective: best.Landing)]),
                        MaritimePriority: departurePreference >= 1, OperationPriority: departurePreference >= 1 ? 2 : 0);
                }
                else
                {
                    if (!unit.Active || unit.Movement <= 0) continue;
                    double score = missionScore - (card.Money + card.Industry * 2) * board.Policy.CostWeight;
                    if (score <= 0)
                    {
                        if (traceHeavy) Log($"TRANSPORT FILTER [{board.Country}] area={source.Id} unit={unit.Key} result=skip-score score={score:0.0} mission={missionScore:0.0} card={card?.Id ?? -1}");
                        continue;
                    }
                    yield return new(AiAction.Card, source.Id, source.Id, unit.Slot, unit.Key,
                        score, "transport for a verified coastal mission", card,
                        Sequence: new([new(AiAction.Card, source.Id, source.Id, unit.Key, Card: card),
                            new(AiAction.Move, source.Id, best.First, unit.Key, best.First, Embarkation: true,
                                LandingBypassTarget: bypass, LandingObjective: best.Landing)]),
                        MaritimePriority: departurePreference >= 1, OperationPriority: departurePreference >= 1 ? 2 : 0);
                }
            }
        }
    }

    internal static bool HasLandFront(TacticalRules rules, TacticalArea source)
        => source.Units.FirstOrDefault() is { } unit
            && HasLandObjective(rules, source, unit, rules.Snapshot.Policy.SearchNodes);

    internal static int LandSearchHorizon(int maximumMovement, int offset) =>
        (int)Math.Min(int.MaxValue, (long)Math.Max(0, maximumMovement) + Math.Max(0, offset));

    internal static bool HasLandObjective(TacticalRules rules, TacticalArea source, TacticalUnit unit, int maxDepth)
        => SearchLand(source.Id, maxDepth, rules.Snapshot.Policy.SearchNodes,
            id => rules.ReadArea(id).Neighbors,
            id => { var area = rules.ReadArea(id); return area.Enabled && !area.Sea && !area.Spectator; },
            id => rules.Hostile(rules.ReadArea(id)),
            id => rules.ReadArea(id).Units.Length > 0,
            id => rules.CanEnter(rules.ReadArea(id), unit, source.Owner, source.Alliance), rules.TryWork);

    internal static bool HasLandObjective(CScene scene, CCountry owner, int source, CArmy unit)
        => SearchLand(source, LandSearchHorizon(unit.basicAbilities.movement, owner.Ai.Policy.TransportLandSearchOffset),
            owner.Ai.Policy.SearchNodes,
            id => Enumerable.Range(0, scene.GetNumAdjacentAreas(id)).Select(i => scene.GetAdjacentAreaID(id, i)),
            id => { var area = scene.GetArea(id); return area.info.enable && !area.info.sea && area.country?.IsSpectator != true; },
            id => { var country = scene.GetArea(id).country; return country != null
                && country.alliance != owner.alliance; },
            id => scene.GetArea(id).armyCount > 0,
            id => UnitMovementRange.CanEnter(scene.GetArea(id), owner, unit, forbidAlliedLand: true), () => true);

    private static bool SearchLand(int source, int maxDepth, int maxNodes, Func<int, IEnumerable<int>> neighbors,
        Func<int, bool> land, Func<int, bool> hostile, Func<int, bool> occupied, Func<int, bool> enter, Func<bool> work)
    {
        var queue = new Queue<(int Id, int Depth)>();
        var seen = new HashSet<int> { source };
        queue.Enqueue((source, 0));
        int visited = 0;
        while (queue.TryDequeue(out var node))
        {
            if (!work() || visited++ >= maxNodes) return true;
            if (node.Depth >= maxDepth) continue;
            foreach (int next in neighbors(node.Id))
            {
                if (!land(next)) continue;
                // The objective is territory, including undefended hostile land.
                // An occupied objective can be approached for combat, but never
                // used as a pass-through node.
                // An adjacent hostile land objective does not stop being a
                // strategic objective while its movement animation is settling.
                if (hostile(next) && (node.Depth == 0 || occupied(next) || enter(next))) return true;
                if (seen.Add(next) && enter(next))
                    queue.Enqueue((next, node.Depth + 1));
            }
        }
        return false;
    }
}
