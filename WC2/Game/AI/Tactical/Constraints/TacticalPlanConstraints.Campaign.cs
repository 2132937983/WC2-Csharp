namespace WC2.AI;

internal static partial class TacticalPlanConstraints
{
    internal static bool AllowsBridgeheadHold(TacticalSnapshot board, IEnumerable<AiOperation> operations, TacticalProposal proposal)
    {
        var guarded = operations.Where(o => o.RingSecuredTurn >= 0)
            .SelectMany(o => (o.ExpansionRing ?? []).Append(o.Target)).Distinct()
            .Where(id => board.Areas[id].Owner == board.Country && board.Areas[id].Units.Any(u => !u.Definition.IsNavy() && u.Hp > 0))
            .ToHashSet();
        return guarded.Count == 0 || AllowsCampaign(board,
            guarded.Select(id => new AiOperation(AiOperationKind.Foothold, id, id, 0, 0, 0, 0)), null, false, _ => 0, proposal);
    }

    internal static bool AllowsCampaign(TacticalSnapshot board, IEnumerable<AiOperation> footholds,
        AiOperation landing, bool hasCoveringPassengers, Func<int, int> landingDistance, TacticalProposal proposal)
    {
        var commands = Commands(proposal);
        // Development owns its guard requirement independently of the current
        // voyage. Project each step so a replacement may arrive before a guard
        // leaves, but a convoy cannot strip the last foothold defender.
        var guards = footholds.ToDictionary(o => o.Target,
            o => board.Areas[o.Target].Units.Count(u => u.Hp > 0 && !u.Definition.IsNavy()));
        var landMovers = new Dictionary<long, bool>();
        foreach (var command in commands)
        {
            if (command.Action == AiAction.Card && command.Card?.Recruit is { } recruit
                && !recruit.Definition.IsNavy())
            {
                if (guards.ContainsKey(command.Target)) guards[command.Target]++;
                if (command.ProducesUnitKey < -1) landMovers[command.ProducesUnitKey] = true;
            }
            if (command.Action != AiAction.Move || command.Destination < 0 || command.Source == command.Destination) continue;
            if (!landMovers.TryGetValue(command.UnitKey, out bool land))
            {
                var mover = board.Areas[command.Source].Units.FirstOrDefault(u => u.Key == command.UnitKey);
                landMovers[command.UnitKey] = land = mover != null && !mover.Definition.IsNavy();
            }
            if (!land) continue;
            if (guards.ContainsKey(command.Source) && --guards[command.Source] < 1) return false;
            if (guards.ContainsKey(command.Destination)) guards[command.Destination]++;
        }
        if (landing == null) return true;
        bool firesOnGoal = commands.Any(c => c.Action == AiAction.Attack
            && (c.Target == landing.Target || landing.RequiresBreakthrough && c.Target == landing.RouteBlocker));
        foreach (var move in commands.Where(c => c.Action == AiAction.Move && c.Destination >= 0))
        {
            var source = board.Areas[move.Source];
            if (!source.Sea || !board.Areas[move.Destination].Sea) continue;
            var unit = source.Units.FirstOrDefault(u => u.Key == move.UnitKey);
            if (unit == null) continue;
            if (unit.Definition.IsNavy() && board.Campaign?.SeaControl?.Reserved(unit.Key) == true) continue;
            bool passenger = !unit.Definition.IsNavy();
            bool cover = !passenger && !TacticalAmphibiousRoles.PreferStandoff(unit)
                && landingDistance(source.Id) <= 2 && hasCoveringPassengers;
            int routeIndex = Array.IndexOf(landing.RouteAreas ?? [], source.Id);
            bool followsRoute = routeIndex >= 0 && routeIndex + 1 < landing.RouteAreas.Length
                && landing.RouteAreas[routeIndex + 1] == move.Destination;
            if (!firesOnGoal && !followsRoute && (passenger && proposal.ConvoyRendezvous < 0
                    && landingDistance(move.Destination) >= landingDistance(source.Id)
                || cover && landingDistance(move.Destination) > landingDistance(source.Id)))
                return false;
        }
        return true;
    }
}
