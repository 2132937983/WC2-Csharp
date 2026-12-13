namespace WC2.AI;

/// <summary>Embarkation can be a local blockade, not only a distant landing
/// mission. Buy transport and occupy the final sea gap as one validated batch.</summary>
internal static class TacticalCoastalEncirclement
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalRules rules, IEnumerable<TacticalArea> owned,
        double[] pressure, AiBudgetState budget, HashSet<int> reserved)
    {
        var board = rules.Snapshot;
        foreach (var source in owned.Where(a => !a.Sea && !a.Busy))
        {
            foreach (int next in source.Neighbors)
            {
                var gap = rules.ReadArea(next);
                if (!TacticalEncirclement.ClosesSeaGap(rules, gap)) continue;
                foreach (var unit in source.Units.Where(u => u.Active && u.Movement > 0
                    && !u.Definition.IsNavy() && !reserved.Contains(u.Key)))
                {
                    if (!rules.TryWork()) yield break;
                    if (source.Units.Length == 1 && source.StrategicValue >= board.Policy.GarrisonValueThreshold
                        || pressure[next] >= unit.Hp * 2) continue;
                    bool transported = (unit.Cards & (1 << (int)CARRIER)) != 0;
                    var card = transported ? null : (board.TransportCards ?? []).Concat(board.Cards)
                        .FirstOrDefault(c => c.Area == source.Id && c.UnitKey == unit.Key
                            && c.Category == AiSpend.Enhancement && c.Buff == (int)CARRIER
                            && budget.Allows(c, board, false));
                    if (!transported && card == null) continue;
                    var passenger = unit with { Cards = unit.Cards | (1 << (int)CARRIER) };
                    if (!rules.CanEnter(gap, passenger, board.Country, board.Alliance)) continue;
                    foreach (int target in gap.Neighbors)
                    {
                        if (!CanComplete(rules, source.Id, gap.Id, target)) continue;
                        double score = TacticalEncirclement.MoveValue(board, source, gap, passenger, rules.Reads)
                            + Math.Min(40, rules.ReadArea(target).StrategicValue * .1)
                            - Math.Min(25, pressure[next] * .1);
                        if (card != null) score -= (card.Money + card.Industry * 2) * board.Policy.CostWeight
                            * budget.Pressure(card, board.Policy);
                        if (score <= 0) continue;
                        var move = new TacticalCommand(AiAction.Move, source.Id, gap.Id, unit.Key, gap.Id,
                            Embarkation: true, EncirclementTarget: target);
                        var orders = card == null ? new[] { move }
                            : new[] { new TacticalCommand(AiAction.Card, source.Id, source.Id, unit.Key, Card: card), move };
                        yield return new(card == null ? AiAction.Move : AiAction.Card, source.Id,
                            card == null ? gap.Id : source.Id, unit.Slot, unit.Key, score,
                            "embark to complete coastal encirclement", card, Destination: gap.Id,
                            Sequence: new(orders), EncirclementTarget: target);
                    }
                }
            }
        }
    }

    internal static bool CanComplete(TacticalRules rules, int sourceId, int gapId, int targetId)
    {
        var source = rules.ReadArea(sourceId);
        var gap = rules.ReadArea(gapId);
        var target = rules.ReadArea(targetId);
        if (source.Sea || source.Owner != rules.Snapshot.Country || source.Units.Length == 0
            || !source.Neighbors.Contains(gapId) || !gap.Sea || !gap.Enabled || gap.Busy
            || !target.Enabled || target.Sea || !rules.Hostile(target) || target.Units.Length == 0
            || !target.Neighbors.Contains(gapId)) return false;
        rules.Reads?.Ring(rules.Snapshot, targetId);
        return Completes(target.Alliance, target.Neighbors, sourceId, gapId, rules.Snapshot.Alliance,
            id => { var a = rules.ReadArea(id); return (a.Owner < 0 ? (int?)null : a.Alliance, a.Units.Length, a.Spectator); });
    }

    /// <summary>Recheck immediately before buying transport and again before
    /// embarkation; the ordinary land-objective veto is waived only for this ring.</summary>
    internal static bool CanComplete(CScene scene, CCountry owner, int sourceId, int gapId, int targetId)
    {
        if (sourceId < 0 || sourceId >= scene.areaCount || gapId < 0 || gapId >= scene.areaCount
            || targetId < 0 || targetId >= scene.areaCount) return false;
        var source = scene.GetArea(sourceId);
        var gap = scene.GetArea(gapId);
        var target = scene.GetArea(targetId);
        if (source.country != owner || source.info.sea || source.armyCount == 0 || !source.info.enable
            || !scene.CheckAdjacent(sourceId, gapId) || !gap.info.enable || !gap.info.sea
            || gap.country?.IsSpectator == true || gap.armyCount > 0 && gap.country != owner
            || !target.info.enable || target.info.sea || target.armyCount == 0 || target.country == null
            || target.country.IsSpectator || target.country.alliance == owner.alliance
            || target.country.alliance == (int)NEUTRAL || !scene.CheckAdjacent(targetId, gapId)) return false;
        var neighbors = Enumerable.Range(0, scene.GetNumAdjacentAreas(targetId)).Select(i => scene.GetAdjacentAreaID(targetId, i));
        return Completes(target.country.alliance, neighbors, sourceId, gapId, owner.alliance,
            id => { var a = scene.GetArea(id); return (a.country?.alliance, a.armyCount, a.country?.IsSpectator == true); });
    }

    private static bool Completes(int alliance, IEnumerable<int> neighbors, int source, int gap, int ownerAlliance,
        Func<int, (int? Alliance, int Count, bool Spectator)> read)
    {
        var ids = neighbors.ToArray();
        EncirclementNeighbor Before(int id)
        {
            var a = read(id);
            return new(a.Alliance, a.Count > 0, a.Spectator);
        }
        if (EncirclementRules.Evaluate(alliance, ids.Select(Before)).Encircled) return false;
        return EncirclementRules.Evaluate(alliance, ids.Select(id =>
        {
            var a = read(id);
            return id == gap ? new EncirclementNeighbor(ownerAlliance, true, false)
                : new EncirclementNeighbor(a.Alliance, a.Count - (id == source ? 1 : 0) > 0, a.Spectator);
        })).Encircled;
    }
}
