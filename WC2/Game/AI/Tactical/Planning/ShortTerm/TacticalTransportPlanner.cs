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
        return rules.Targets(area.Id, unit).Any(id => !rules.ReadArea(id).Sea && rules.Hostile(rules.ReadArea(id))
            && rules.ReadArea(id).Units.Length > 0);
    }
    internal static IEnumerable<TacticalProposal> Plan(TacticalRules rules, IEnumerable<TacticalArea> owned,
        double[] pressure, AiBudgetState budget, HashSet<int> reserved = null)
    {
        var board = rules.Snapshot;
        var routes = new TacticalSeaRoutes(rules, pressure);
        int committedBypass = TacticalLandingAccess.BypassTarget(board, board.Campaign?.LandingGoal ?? -1);
        foreach (var source in owned)
        {
            if (source.Busy || !source.Sea && TacticalFrontline.Contact(board, source) && committedBypass < 0) continue;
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
                if (!transported && (card == null || source.Sea)) continue;
                var bridgehead = board.Campaign?.LandingGoal is >= 0 ? null : routes.FindBridgehead(source, unit);
                var route = board.Campaign?.LandingGoal is >= 0 ? routes.FindLocked(source, unit) : bridgehead ?? routes.Find(source, unit);
                if (route is not { } best) continue;
                int bypass = TacticalLandingAccess.BypassTarget(board, board.Campaign?.LandingGoal is >= 0
                    ? board.Campaign.LandingGoal : best.Landing);
                if (!source.Sea && bypass < 0 && HasLandObjective(rules, source, unit,
                    LandSearchHorizon(TacticalUnitStrength.MaximumMovement(unit), board.Policy.TransportLandSearchOffset))) continue;
                var landing = rules.ReadArea(best.Landing);
                if (!unit.Active || unit.Movement <= 0) continue;
                double missionScore = TacticalPreferences.TransportMissionValue(source.Sea, landing.StrategicValue, best.Steps, pressure[best.First]);
                if (bridgehead.HasValue) missionScore += 60;
                if (transported)
                    yield return new(AiAction.Move, source.Id, best.First, unit.Slot, unit.Key,
                        Math.Max(100, missionScore), best.Friendly ? "return to a legal friendly coast" : "land on nearest reachable hostile coast",
                        Destination: best.First, Sequence: new([new(AiAction.Move, source.Id, best.First, unit.Key,
                            best.First, Embarkation: !source.Sea, LandingBypassTarget: bypass)]));
                else
                {
                    double score = missionScore - (card.Money + card.Industry * 2) * board.Policy.CostWeight;
                    if (score <= 0) continue;
                    yield return new(AiAction.Card, source.Id, source.Id, unit.Slot, unit.Key,
                        score, "transport for a verified coastal mission", card,
                        Sequence: new([new(AiAction.Card, source.Id, source.Id, unit.Key, Card: card),
                            new(AiAction.Move, source.Id, best.First, unit.Key, best.First, Embarkation: true,
                                LandingBypassTarget: bypass)]));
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
