namespace WC2.AI;

/// <summary>Marginal protection against locally reachable attackers. Forecasts
/// and AP queries share combat rules; repeated-shot damage is a capped scoring
/// estimate, never a simulated purchase or a grant of real actions.</summary>
internal sealed class TacticalFortificationAssessment(TacticalSnapshot board, CancellationToken token)
{
    private readonly TacticalRules rules = new(board, token, board.Policy.FortificationPlanningNodes);
    private readonly Dictionary<int, Threat[]> threats = new();
    private readonly Dictionary<(int Area, INSTALLATION_TYPE Installation), double> values = new();
    private readonly record struct Threat(int Origin, TacticalUnit Unit, int Movement, CombatForecast Before);

    private Threat[] Incoming(TacticalArea area)
    {
        if (threats.TryGetValue(area.Id, out var saved)) return saved;
        var neighborhood = rules.Distances(area.Id, board.Policy.OperationalRadius).Select(p => p.Id).ToHashSet();
        var result = new List<Threat>();
        foreach (var enemy in neighborhood.Order().Select(rules.ReadArea).Where(a => rules.Hostile(a) && !a.Busy))
        foreach (var unit in enemy.Units)
        {
            if (!rules.TryWork()) return null;
            var ready = unit with { Movement = TacticalUnitStrength.MaximumMovement(unit), Active = true };
            // A legal stationary shot retains the most AP. The same unit's
            // primary damage parameters do not improve by searching every
            // equivalent firing cell, so only walk when it cannot fire here.
            if (ActionMovementRules.CanAttack(ready.Definition.combat.attack, ready.Movement)
                && rules.CanTarget(enemy.Id, ready, area.Id))
            {
                var direct = rules.Forecast(enemy, area, ready, area.Units[0]);
                if (direct.Damage > 0) result.Add(new(enemy.Id, ready, ready.Movement, direct));
                continue;
            }
            Threat? best = null;
            // The enemy's current AP may be spent; estimate its next turn.
            foreach (var origin in rules.Reachable(enemy, ready, within: neighborhood))
            {
                if (!ActionMovementRules.CanAttack(ready.Definition.combat.attack, origin.Value.Remaining)
                    || !rules.CanTarget(origin.Key, ready, area.Id)) continue;
                var forecast = rules.Forecast(rules.ReadArea(origin.Key), area, ready, area.Units[0]);
                if (forecast.Damage <= 0) continue;
                int shots = ActionMovementRules.AttackOpportunities(ready.Definition.combat.attack, ready.Definition.combat.traits,
                    area.Installation, origin.Value.Remaining);
                double exposure = forecast.Damage * shots;
                if (best is not { } prior || exposure > prior.Before.Damage * ActionMovementRules.AttackOpportunities(
                    prior.Unit.Definition.combat.attack, prior.Unit.Definition.combat.traits, area.Installation, prior.Movement))
                    best = new(origin.Key, ready, origin.Value.Remaining, forecast);
            }
            if (rules.Exhausted) return null;
            if (best is { } threat) result.Add(threat);
        }
        return threats[area.Id] = result.ToArray();
    }

    internal double Score(TacticalArea area, TacticalCard card, double danger)
    {
        double baseline = TacticalFortification.Score(board, area, card, danger);
        if (!board.PostAttackPlanning || area.Units.Length == 0) return baseline;
        if (values.TryGetValue((area.Id, card.Installation), out double value)) return value;
        var incoming = Incoming(area);
        if (incoming == null) return baseline; // A partial check never means no threat.
        if (incoming.Length == 0) return 0;
        var protectedArea = area with { Installation = card.Installation };
        var areas = (TacticalArea[])board.Areas.Clone(); areas[area.Id] = protectedArea;
        var projected = rules.Project(board with { Areas = areas });
        double before = 0, after = 0, extraCounter = 0;
        foreach (var threat in incoming)
        {
            if (!rules.TryWork()) return baseline;
            var attacker = threat.Unit;
            var forecast = projected.Forecast(areas[threat.Origin], protectedArea, attacker, area.Units[0]);
            int oldShots = ActionMovementRules.AttackOpportunities(attacker.Definition.combat.attack,
                attacker.Definition.combat.traits, area.Installation, threat.Movement);
            int newShots = ActionMovementRules.AttackOpportunities(attacker.Definition.combat.attack,
                attacker.Definition.combat.traits, card.Installation, threat.Movement);
            before += threat.Before.Damage * oldShots;
            after += forecast.Damage * newShots;
            extraCounter += Math.Max(0, forecast.Counter - threat.Before.Counter);
        }
        if (rules.Exhausted) return baseline;
        double hp = area.Units.Sum(u => u.Hp);
        double savedHp = Math.Min(hp, before) - Math.Min(hp, after);
        // Near-certain stack destruction can cap both estimates to the same HP.
        // Still value a genuine reduction in attack pressure, but at a discount.
        double pressureRelief = Math.Max(0, before - after - Math.Max(0, savedHp));
        double benefit = (savedHp + Math.Min(hp, pressureRelief) * .25) * board.Policy.LossWeight
            * board.Policy.FortificationProtectionWeight + extraCounter * board.Policy.FortificationCounterWeight;
        // Do not replace useful radar/other protection with a worse structure
        // simply because its generic frontier score was positive.
        value = benefit <= 0 ? 0 : Math.Max(baseline, benefit);
        values[(area.Id, card.Installation)] = value;
        return value;
    }
}
