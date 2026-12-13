namespace WC2.AI;

/// <summary>Commit available coastal troops together when aggregate reachable
/// enemy coalition income permits an overseas campaign. Every entry uses projected capacity,
/// ordinary transport purchases and one real sea step; no free AP or income.</summary>
internal static class TacticalMaritimeOffensive
{
    internal static TacticalProposal Plan(TacticalRules rules, double[] pressure, AiBudgetState budget)
    {
        var board = rules.Snapshot;
        if (board.Maritime?.Active != true) return null;
        var areas = (TacticalArea[])board.Areas.Clone();
        var routes = new TacticalSeaRoutes(rules, pressure);
        var orders = new List<TacticalCommand>();
        var remaining = board;
        var reserved = (board.GarrisonReserved ?? []).ToHashSet();
        foreach (var source in board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country
            && (a.Sea || board.Maritime.Coasts.ContainsKey(a.Id))).OrderByDescending(a => a.Sea).ThenBy(a => a.Id))
        {
            if (TacticalEncirclement.HoldsSeaRing(rules, source)) continue;
            if (source.Sea && source.Units.Any(u => u.Definition.IsNavy())
                && source.Units.Any(u => !u.Definition.IsNavy())) continue;
            foreach (var unit in source.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy())
                .OrderByDescending(u => TacticalUnitStrength.Evaluate(u).Durability).ThenBy(u => u.Key))
            {
                if (!rules.TryWork() || orders.Count >= 254) return Proposal();
                var current = areas[source.Id];
                if (!source.Sea && (reserved.Contains(unit.Key) || current.Units.Length <= 1
                    && source.StrategicValue >= board.Policy.GarrisonValueThreshold)) continue;
                bool carrier = (unit.Cards & (1 << (int)CARRIER)) != 0;
                var card = carrier || source.Sea ? null : (board.TransportCards ?? []).Concat(board.Cards)
                    .FirstOrDefault(c => c.UnitKey == unit.Key && c.Area == source.Id && c.Buff == (int)CARRIER);
                if (!source.Sea && !carrier && (card == null || !budget.Allows(card, remaining, true))) continue;
                TacticalSeaRoutes.Route? route = null;
                foreach (int entry in source.Neighbors)
                {
                    var target = areas[entry];
                    if (!source.Sea && !target.Sea || !rules.Project(board with { Areas = areas })
                        .CanEnter(target, unit with { Cards = unit.Cards | (1 << (int)CARRIER) }, board.Country, board.Alliance)) continue;
                    var candidate = routes.FindCampaign(source, unit, entry);
                    if (candidate.HasValue && (!route.HasValue || candidate.Value.Steps < route.Value.Steps)) route = candidate;
                }
                if (rules.Exhausted) return Proposal();
                if (route is not { } chosen) continue;
                if (card != null)
                {
                    orders.Add(new(AiAction.Card, source.Id, source.Id, unit.Key, Card: card));
                    remaining = remaining with { Money = remaining.Money - card.Money, Industry = remaining.Industry - card.Industry };
                }
                orders.Add(new(AiAction.Move, source.Id, chosen.First, unit.Key, chosen.First, Embarkation: !source.Sea));
                areas[source.Id] = current with { Units = current.Units.Where(u => u.Key != unit.Key).ToArray() };
                var destination = areas[chosen.First];
                areas[chosen.First] = destination with { Owner = board.Country, Alliance = board.Alliance,
                    Units = destination.Units.Append(unit with { Movement = 0, Cards = unit.Cards | (1 << (int)CARRIER) }).ToArray() };
            }
        }
        return Proposal();

        TacticalProposal Proposal()
        {
            if (orders.Count == 0) return null;
            var first = orders[0];
            var actor = board.Areas[first.Source].Units.First(u => u.Key == first.UnitKey);
            return new(first.Action, first.Source, first.Target, actor.Slot, actor.Key,
                420 + Math.Min(60, orders.Count(c => c.Action == AiAction.Move) * 3),
                "income-backed overseas mobilization", first.Card, Destination: first.Destination, Sequence: new(orders),
                MaritimePriority: true);
        }
    }
}
