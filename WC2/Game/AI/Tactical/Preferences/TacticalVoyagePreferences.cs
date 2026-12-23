namespace WC2.AI;

/// <summary>AI voyage preferences, separate from movement legality. Evaluate
/// each unescorted sea stop, and retain useful shore-based support ashore.</summary>
internal sealed class TacticalVoyagePreferences(TacticalSnapshot board, CancellationToken token)
{
    private readonly Dictionary<(TacticalUnit Unit, int Source, int Destination), bool> safe = new();
    private readonly Dictionary<(int Source, long Key), bool> shoreSupport = new();
    private Dictionary<long, int> navalPositions;
    private HashSet<int> supportObjectives;
    private int[] supportTargets;

    internal bool AllowsFriendlyReturn(int source, int landing)
    {
        if (!board.AdaptivePlanning || board.LandingRegion?.ClusterAt(source) is not { } cluster)
            return true;
        var landIds = cluster.DepartureLand.Length > 0 ? cluster.DepartureLand : cluster.LaunchLand;
        if (landIds.Length == 0) return true;
        var contact = new HashSet<int>();
        double enemy = 0, own = 0;
        foreach (int id in landIds)
        {
            var area = board.Areas[id];
            own += area.Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy())
                .Sum(TacticalUnitStrength.EvaluatePower);
            foreach (int next in area.Neighbors)
            {
                var neighbor = board.Areas[next];
                if (!neighbor.Enabled || neighbor.Spectator) continue;
                if (!neighbor.Sea && neighbor.Owner >= 0 && neighbor.Alliance != board.Alliance)
                {
                    contact.Add(id);
                    enemy += neighbor.Units.Where(u => u.Hp > 0).Sum(TacticalUnitStrength.EvaluatePower);
                }
                if (neighbor.Sea && neighbor.Owner >= 0 && neighbor.Alliance != board.Alliance
                    && neighbor.Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy()))
                {
                    contact.Add(id);
                    enemy += neighbor.Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy())
                        .Sum(TacticalUnitStrength.EvaluatePower);
                }
            }
        }
        if (contact.Count == 0) return false;
        // The source command is already adequate for its contact. Returning
        // would only abandon the active land front, so keep the wave there.
        if (own >= Math.Max(1, enemy) * board.Policy.DefenceStrengthRatio)
            return false;
        // If the source is short, ask a neighboring defense/guard command to
        // cover it. The lookup is local to the contact area, never continental.
        var positions = board.Areas.SelectMany(a => a.Units.Select(u => (u.Key, a.Id)))
            .ToDictionary(p => p.Key, p => p.Id);
        foreach (var neighbor in board.CampaignState?.Forces.Clusters ?? [])
        {
            bool local = neighbor.ProtectedAreas?.Any(contact.Contains) == true
                || neighbor.Areas?.Any(contact.Contains) == true
                || neighbor.Units.Any(id => positions.TryGetValue(id, out int area)
                    && board.Areas[area].Neighbors.Any(contact.Contains));
            if (!local) continue;
            double power = neighbor.Units.Where(positions.ContainsKey)
                .Sum(id => board.Areas[positions[id]].Units.FirstOrDefault(u => u.Key == id) is { } unit
                    ? TacticalUnitStrength.EvaluatePower(unit) : 0);
            if (power >= Math.Max(1, enemy) * board.Policy.DefenceStrengthRatio)
                // A neighboring command can cover the contact. That is a
                // support decision, not a reason to pull the voyage home.
                return false;
        }
        // The source is exposed and no neighboring command accepted the
        // defense responsibility. Returning to the nearest legal friendly
        // coast is therefore a valid landing candidate for this turn.
        return true;
    }

    internal bool CanMove(TacticalUnit unit, int source, int destination, bool? escorted = null)
    {
        if (!board.AdaptivePlanning || unit.Definition.IsNavy() || !board.Areas[destination].Sea)
            return true;
        bool clusterDeparture = !board.Areas[source].Sea
            && board.LandingRegion?.ClusterAt(source) is { } cluster
            && (cluster.DepartureLand.Contains(source) || cluster.LaunchLand.Contains(source));
        if (!board.Areas[source].Sea && !clusterDeparture && !(board.MaritimeFunding ?? new(0, 0, false))
            .CanPrepare(board, 0, 0, board.Campaign?.LandingGoal
                ?? board.CampaignState?.Operations.FirstOrDefault(o => o.Kind == AiOperationKind.Landing)?.Target ?? -1))
            return false;
        if (!board.Areas[source].Sea && SupportsFromLand(unit, source))
            return false;
        if (escorted ?? (board.Areas[destination].Owner == board.Country
            && board.Areas[destination].Units.Any(u => u.Hp > 0 && u.Definition.IsNavy())))
            return true;
        var key = (unit, source, destination);
        if (safe.TryGetValue(key, out bool result))
            return result;
        var query = new TacticalRules(board with
        {
            Policy = board.Policy with
            {
                OccupationThreatMode = 1
            }
        }, token, board.Policy.SeaControlPlanningNodes);
        var arriving = unit with
        {
            Cards = unit.Cards | (1 << (int)CARRIER)
        };
        var risk = TacticalOccupation.Assess(query, board.Areas[source], board.Areas[destination], arriving);
        var field = TacticalThreatField.ForUnit(query, destination, arriving);
        double damage = Math.Max(risk.Damage, field.Damage);
        return safe[key] = risk.Complete && damage <= unit.Hp *
            Math.Max(board.Policy.UnsupportedVoyageLossTolerance,
                board.Policy.SeaControlArrivalLossTolerance);
    }

    /// <summary>Evaluate a landing/convoy as one formation. The leading slot
    /// carries the largest exposure weight; trailing members add reserve HP but
    /// do not pretend to be equally exposed. This prevents a weak first unit
    /// from blocking an otherwise viable formation when reinforcements join.</summary>
    internal bool CanMoveGroup(IEnumerable<TacticalUnit> members, int source, int destination,
        bool escorted = false)
    {
        var units = members.Where(u => u.Hp > 0).OrderBy(u => u.Slot).ToArray();
        if (units.Length == 0) return false;
        if (!board.AdaptivePlanning || !board.Areas[destination].Sea) return true;
        double effectiveHp = 0, effectiveDamage = 0;
        for (int index = 0; index < units.Length; index++)
        {
            var unit = units[index];
            double weight = Math.Max(.4, 1 - index * .15);
            effectiveHp += unit.Hp * weight;
            if (unit.Definition.IsNavy()) continue;
            if (!CanMove(unit, source, destination, escorted))
            {
                var query = new TacticalRules(board with
                {
                    Policy = board.Policy with { OccupationThreatMode = 1 }
                }, token, board.Policy.SeaControlPlanningNodes);
                var arriving = unit with { Cards = unit.Cards | (1 << (int)CARRIER) };
                var risk = TacticalOccupation.Assess(query, board.Areas[source], board.Areas[destination], arriving);
                if (!risk.Complete) return false;
                effectiveDamage += risk.Damage * weight;
            }
        }
        return effectiveDamage <= effectiveHp * Math.Max(
            board.Policy.UnsupportedVoyageLossTolerance,
            board.Policy.SeaControlArrivalLossTolerance);
    }

    internal bool SupportsFromLand(TacticalUnit unit, int source)
    {
        if (board.Areas[source].Sea || !TacticalAmphibiousRoles.FireSupport(unit))
            return false;
        var key = (source, unit.Key);
        if (shoreSupport.TryGetValue(key, out bool result))
            return result;
        if (supportObjectives == null)
        {
            var operations = (board.Campaign?.State ?? board.CampaignState)?.Operations ?? [];
            supportObjectives = operations.Where(o => o.Kind is AiOperationKind.Landing or AiOperationKind.Foothold
                or AiOperationKind.BridgeheadExpansion)
                .SelectMany(o => (o.ExpansionRing ?? []).Append(o.Target)).Where(id => id >= 0 && id < board.Areas.Length).ToHashSet();
            if (board.AdaptivePlanning)
                supportObjectives.UnionWith((board.LandingRegion?.Clusters ?? []).SelectMany(c => c.Faces));
            supportTargets = supportObjectives.SelectMany(id => board.Areas[id].Neighbors.Append(id)).Distinct().Order().ToArray();
        }
        if (supportObjectives.Count == 0)
            return shoreSupport[key] = false;
        var query = new TacticalRules(board, token, board.Policy.SeaControlPlanningNodes);
        foreach (int id in supportTargets)
        {
            var target = board.Areas[id];
            if (!target.Enabled || target.Spectator || !query.CanTarget(source, unit, id))
                continue;
            if (target.Units.Length == 0 && supportObjectives.Contains(id)
                || query.Hostile(target) && target.Units.Length > 0
                    && query.Forecast(board.Areas[source], target, unit, target.Units[0]).Damage > 0)
                return shoreSupport[key] = true;
        }
        return shoreSupport[key] = query.Exhausted;
    }

    internal bool Allows(IReadOnlyList<TacticalCommand> commands)
    {
        if (!board.AdaptivePlanning || !commands.Any(c => c.Action == AiAction.Move && c.Destination >= 0
            && board.Areas[c.Destination].Sea))
            return true;
        var moved = new Dictionary<long, int>();
        var actors = new Dictionary<long, TacticalUnit>();
        navalPositions ??= board.Areas.Where(a => a.Owner == board.Country).SelectMany(a => a.Units
            .Where(u => u.Hp > 0 && u.Definition.IsNavy()).Select(u => (u.Key, Area: a.Id))).ToDictionary(p => p.Key, p => p.Area);
        var ships = new Dictionary<long, int>(navalPositions);
        long synthetic = int.MinValue;
        var remaining = board;
        var funding = board.MaritimeFunding ?? new(0, 0, false);
        int landing = board.Campaign?.LandingGoal
            ?? board.CampaignState?.Operations.FirstOrDefault(o => o.Kind == AiOperationKind.Landing)?.Target ?? -1;
        foreach (var command in commands)
        {
            if (command.Card is { } card)
            {
                if (card.Buff == (int)CARRIER || card.Deployment != null || card.Recruit?.Definition.IsNavy() == true)
                {
                    // A unit from a verified safe departure coast is already
                    // an assigned landing-plan expenditure. The national
                    // sea-control reserve must not veto that concrete move.
                    // Its real card cost is still checked by the unified
                    // budget allocator and the route loss test below.
                    bool committedDeparture = board.LandingRegion?.ClusterAt(command.Source) is { } departureCluster
                        && !board.Areas[command.Source].Sea
                        && departureCluster.DepartureLand.Contains(command.Source)
                        && TacticalLandingAccess.Resolve(board).Departure?.Normal(command.Source,
                            board.Areas[command.Source].Units.FirstOrDefault(u => u.Key == command.UnitKey) is { } unit
                                ? TacticalUnitStrength.MaximumMovement(unit) : -1) == true;
                    if (!committedDeparture
                        && !funding.CanPrepare(remaining, card.Money, card.Industry, landing, card.Buff == (int)CARRIER))
                        return false;
                }
                remaining = remaining with
                {
                    Money = remaining.Money - card.Money,
                    Industry = remaining.Industry - card.Industry
                };
            }
            if (command.Card?.Recruit is { } recruit)
            {
                long key = command.ProducesUnitKey < -1 ? command.ProducesUnitKey : synthetic++;
                actors[key] = recruit;
                if (recruit.Definition.IsNavy())
                    ships[key] = command.Target;
            }
            if (command.Action != AiAction.Move || command.Destination < 0)
                continue;
            if (!actors.TryGetValue(command.UnitKey, out var actor))
                actor = board.Areas[command.Source].Units.FirstOrDefault(u => u.Key == command.UnitKey);
            if (actor == null)
                continue;
            actors[command.UnitKey] = actor;
            int source = moved.GetValueOrDefault(command.UnitKey, command.Source);
            bool clusterDeparture = !board.Areas[source].Sea
                && board.LandingRegion?.ClusterAt(source) is { } cluster
                && (cluster.DepartureLand.Contains(source) || cluster.LaunchLand.Contains(source));
            if (!actor.Definition.IsNavy() && !board.Areas[source].Sea && board.Areas[command.Destination].Sea
                && !clusterDeparture && !funding.CanPrepare(remaining, 0, 0, landing))
                return false;
            if (actor.Definition.IsNavy())
                ships[command.UnitKey] = command.Destination;
            else if (!CanMove(actor, source, command.Destination, ships.Values.Contains(command.Destination)))
                return false;
            moved[command.UnitKey] = command.Destination;
        }
        return true;
    }
}
