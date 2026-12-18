namespace WC2.AI;

internal static class TacticalProposalProjection
{
    internal static TacticalSnapshot Apply(TacticalSnapshot board, TacticalProposal proposal, TacticalRules rules)
    {
        var current = board with
        {
            Areas = (TacticalArea[])board.Areas.Clone()
        };
        int spawned = -2000000;
        var commands = proposal.Sequence?.Commands ?? [new TacticalCommand(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey, proposal.Destination, Card: proposal.Card)];
        foreach (var command in commands)
        {
            if (!rules.TryWork())
                return null;
            if (command.Action == AiAction.Card && command.Card is { } card)
            {
                if (current.Money < card.Money || current.Industry < card.Industry)
                    return null;
                var area = current.Areas[command.Target];
                if (card.Recruit is { } recruit)
                {
                    var ready = recruit with
                    {
                        Key = command.ProducesUnitKey < -1 ? command.ProducesUnitKey : spawned--,
                        Slot = area.Units.Length,
                        Active = true
                    };
                    if (card.Deployment == null && area.Owner != board.Country || !rules.Project(current).CanEnter(area, ready, board.Country, board.Alliance))
                        return null;
                    current.Areas[area.Id] = area with
                    {
                        Owner = board.Country,
                        Alliance = board.Alliance,
                        Units = area.Units.Append(ready).ToArray()
                    };
                }
                else if (card.Strike != null || card.Category == AiSpend.Strike)
                    current.Areas[area.Id] = TacticalStrikeProjection.Apply(area, card);
                else if (card.HealingProfile is { } healing)
                    current.Areas[area.Id] = area with
                    {
                        Units = area.Units.Select(u => healing.All || u.Key == command.UnitKey
                        ? healing.Apply(u) : u).ToArray()
                    };
                else if (card.Improvement != null)
                    current.Areas[area.Id] = area with
                    {
                        Units = area.Units.Select(u => card.Improvement.Units.FirstOrDefault(n => n.Key == u.Key) ?? u).ToArray()
                    };
                else if (card.Buff >= 0)
                    current.Areas[area.Id] = area with
                    {
                        Units = area.Units.Select(u => u.Key == command.UnitKey ? u with { Cards = u.Cards | (1 << card.Buff) } : u).ToArray()
                    };
                else if (card.Construction != NO_CONSTRUCTION)
                    current.Areas[area.Id] = area with
                    {
                        City = card.Construction == CITY ? area.City + 1 : area.City,
                        Industry = card.Construction == INDUSTRY ? area.Industry + 1 : area.Industry
                    };
                else if (card.Installation != NO_INSTALLATION)
                    current.Areas[area.Id] = area with
                    {
                        Installation = card.Installation
                    };
                else
                    return null; // No guessed effects for unsupported strike/card effects.
                current = current with
                {
                    Money = current.Money - card.Money,
                    Industry = current.Industry - card.Industry,
                    RecoveryOptions = card.HealingProfile != null && !card.Repeatable
                        ? current.RecoveryOptions?.Where(o => o.Card.Id != card.Id).ToArray() : current.RecoveryOptions
                };
                if (board.AdaptivePlanning && (area.Owner != current.Areas[area.Id].Owner
                    || area.Sea && area.Units.Length > 0 && current.Areas[area.Id].Units.Length == 0))
                    TacticalDefeatRules.Settle(current, current.Areas, area.Owner,
                        current.Areas[area.Id].Owner == board.Country ? board.Country : -1);
                continue;
            }

            var source = current.Areas.FirstOrDefault(a => a.Owner == board.Country && a.Units.Any(u => u.Key == command.UnitKey));
            var actor = source?.Units.FirstOrDefault(u => u.Key == command.UnitKey);
            if (actor == null)
                return null;
            if (command.Action == AiAction.Move)
            {
                int destination = command.Destination >= 0 ? command.Destination : command.Target;
                if (destination == source.Id)
                    continue;
                var projected = rules.Project(current);
                if (!actor.Active || actor.Movement <= 0 || !projected.Reachable(source, actor).TryGetValue(destination, out var route))
                    return null;
                var target = current.Areas[destination];
                current.Areas[source.Id] = source with
                {
                    Units = TacticalBattleProjection.Slots(source.Units.Where(u => u.Key != actor.Key))
                };
                current.Areas[destination] = target with
                {
                    Owner = board.Country,
                    Alliance = board.Alliance,
                    Units = TacticalBattleProjection.Slots(target.Units.Append(actor with
                    {
                        Movement = route.Remaining
                    }))
                };
                if (board.AdaptivePlanning && target.Owner != board.Country)
                    TacticalDefeatRules.Settle(current, current.Areas, target.Owner, board.Country);
            }
            else if (command.Action == AiAction.Attack)
            {
                var target = current.Areas[command.Target];
                var query = rules.Project(current);
                if (target.Units.Length == 0 || !query.Hostile(target) || !query.CanTarget(source.Id, actor, target.Id)
                    || !ActionMovementRules.CanAttack(actor.Definition.combat.attack, actor.Movement))
                    return null;
                var forecast = query.Forecast(source, target, actor, target.Units[0]);
                current = TacticalBattleProjection.Hit(current, source.Id, source.Id, target.Id, actor, forecast, actor.Movement).Board;
            }
            else if (command.Action == AiAction.Front)
                current.Areas[source.Id] = source with
                {
                    Units = TacticalBattleProjection.Slots(source.Units.OrderBy(u => u.Key == actor.Key ? 0 : 1))
                };
            else
                current.Areas[source.Id] = source with
                {
                    Units = source.Units.Select(u => u.Key == actor.Key ? u with { Active = false } : u).ToArray()
                };
        }

        return current;
    }
}
