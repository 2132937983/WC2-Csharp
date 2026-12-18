namespace WC2.AI;

/// <summary>Remote deployment buys access to a useful landing, not a generic
/// infantry premium. The payload is the XML-bound unit, with its actual stats.</summary>
internal sealed class TacticalAirbornePlanner(TacticalSnapshot board, double[] pressure, CancellationToken token)
{
    private int[] landDistance;
    internal int LandTravel(int target) => (landDistance ??= LandDistances())[target];

    internal double Value(TacticalCard acquisition, TacticalUnit reinforcement = null)
    {
        if (acquisition.Deployment == null || acquisition.Recruit is not { } unit || unit.Definition.IsNavy()) return 0;
        var target = board.Areas[acquisition.Area];
        if (!target.Enabled || target.Sea || target.Busy || target.Spectator
            || target.Owner != board.Country && (target.Units.Length > 0 || !acquisition.Deployment.Capture
                || target.Owner >= 0 && (target.Alliance == board.Alliance))) return 0;
        var rules = new TacticalRules(board, token, board.Policy.PlanningNodes);
        var areas = (TacticalArea[])board.Areas.Clone();
        var dropped = unit with { Key = -1, Slot = target.Units.Length };
        areas[target.Id] = target with { Owner = board.Country, Alliance = board.Alliance,
            Units = target.Units.Append(dropped).ToArray() };
        if (reinforcement != null)
        {
            var landingRules = rules.Project(board with { Areas = areas });
            if (!landingRules.CanEnter(areas[target.Id], reinforcement, board.Country, board.Alliance)) return 0;
            areas[target.Id] = areas[target.Id] with { Units = areas[target.Id].Units.Append(reinforcement with
                { Key = -2, Slot = areas[target.Id].Units.Length }).ToArray() };
        }
        double ring = TacticalEncirclement.Change(board, areas, target.Id);
        var projected = board with { Areas = areas };
        var procurement = new TacticalProcurement(projected, pressure, token);
        bool friendly = target.Owner == board.Country;
        bool emergency = friendly && pressure[target.Id] > 0
            && !board.Cards.Any(c => c.Area == target.Id && c.Deployment == null && c.Recruit != null
                && c.Money <= board.Money && c.Industry <= board.Industry);
        // Airborne capacity is scarce.  A safe home drop must not outrank an
        // available foreign foothold simply because the home tile has higher
        // static value.  Keep the home option only for a genuine local
        // emergency or when no enemy/neutral empty land can be reached.
        if (friendly && !emergency && HasForeignLanding(acquisition)) return 0;
        landDistance ??= LandDistances();
        int travel = landDistance[target.Id];
        // Do not pay for an aircraft to duplicate a readily reachable ordinary
        // land occupation. A real ring completion or isolated emergency is different.
        if (travel <= TacticalUnitStrength.MaximumMovement(unit) + board.Policy.AirborneLandSearchOffset
            && ring < 20 && !emergency) return 0;
        if (friendly && !emergency && ring < 20) return 0;
        var risk = TacticalOccupation.Assess(rules, areas[target.Id], target, dropped);
        double landingHp = unit.Hp + (reinforcement?.Hp ?? 0);
        double landingPower = TacticalUnitStrength.EvaluatePower(unit)
            + (reinforcement == null ? 0 : TacticalUnitStrength.EvaluatePower(reinforcement));
        if (!risk.Complete || risk.Damage >= landingHp * board.Policy.AirborneLossTolerance
            || risk.Power > landingPower * 2) return 0;
        double recruitValue = procurement.RecruitValue(acquisition with { Deployment = null, Recruit = dropped });
        bool eliminates = !friendly && rules.WouldEliminate(target, true);
        return TacticalPreferences.AirborneValue(board.Policy, unit, recruitValue, ring, risk.Damage,
            friendly, target.StrategicValue, travel, eliminates);
    }

    private bool HasForeignLanding(TacticalCard acquisition)
    {
        if (acquisition.Deployment?.Capture != true) return false;
        landDistance ??= LandDistances();
        return board.Areas.Any(a => a.Enabled && !a.Sea && !a.Busy && !a.Spectator
            && a.Owner >= 0 && a.Alliance != board.Alliance && a.Units.Length == 0
            && landDistance[a.Id] <= TacticalUnitStrength.MaximumMovement(acquisition.Recruit)
                + board.Policy.AirborneLandSearchOffset);
    }

    /// <summary>One shared land-only field for all landing alternatives. Existing
    /// land troops and legal ordinary recruitment sites are access origins.
    /// Enemy stacks block transit; sea never becomes a land shortcut.</summary>
    private int[] LandDistances()
    {
        var distance = Enumerable.Repeat(int.MaxValue, board.Areas.Length).ToArray();
        var drafts = board.Cards.Where(c => c.Deployment == null && c.Recruit != null
            && !c.Recruit.Definition.IsNavy()).Select(c => c.Area).ToHashSet();
        var queue = new Queue<int>();
        foreach (var area in board.Areas)
        {
            if (area.Owner != board.Country || !area.Enabled || area.Sea
                || !drafts.Contains(area.Id) && !area.Units.Any(u => !u.Definition.IsNavy())) continue;
            distance[area.Id] = 0;
            queue.Enqueue(area.Id);
        }
        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int next in board.Areas[id].Neighbors)
            {
                var target = board.Areas[next];
                if (!target.Enabled || target.Sea || target.Spectator || distance[next] != int.MaxValue
                    || target.Owner >= 0 && target.Owner != board.Country && target.Alliance == board.Alliance
                    || target.Owner != board.Country && target.Units.Length > 0) continue;
                distance[next] = distance[id] + 1;
                queue.Enqueue(next);
            }
        }
        return distance;
    }
}
