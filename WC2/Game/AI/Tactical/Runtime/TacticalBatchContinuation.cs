namespace WC2.AI;

internal sealed partial class TacticalOrderBatch
{
    private bool HasDefender(int id)
    {
        if (id < 0 || id >= scene.areaCount) return false;
        var area = scene.GetArea(id);
        return area.info.enable && area.armyCount > 0 && area.country != null && !area.country.IsSpectator
            && area.country.alliance != owner.alliance;
    }

    /// <summary>Retire only work made obsolete by an actual completed target.
    /// Occupation, escort and other targets remain in their original plan.</summary>
    private bool DropCompletedStep(TacticalCommand command)
    {
        if ((command.Action == AiAction.Attack || command.Card?.Category == AiSpend.Strike) && !HasDefender(command.Target)
            || command.Action == AiAction.Move && command.FiringTarget >= 0 && !HasDefender(command.FiringTarget))
        {
            commands.RemoveAt(0);
            return true;
        }
        if (command.Card?.Recruit != null && command.ProducesUnitKey < -1 && command.ReviewRecruitTarget >= 0
            && !HasDefender(command.ReviewRecruitTarget)
            && !commands.Any(c => c.UnitKey == command.ProducesUnitKey && c.Action == AiAction.Attack && HasDefender(c.Target))
            && !commands.Any(c => c.UnitKey == command.ProducesUnitKey && c.Action == AiAction.Move
                && c.FiringTarget < 0 && c.Destination >= 0 && c.Destination != c.Source))
        {
            long key = command.ProducesUnitKey;
            commands.RemoveAll(c => c == command || c.UnitKey == key);
            return true;
        }
        return false;
    }

    /// <summary>Reuse an already planned, currently legal finishing shot. Prefer
    /// harvesters, then a low-counter ordinary finisher before another purchase
    /// or positioning move. Pending products are never treated as live armies.</summary>
    private bool PromoteFinisher(int focus, bool allowOrdinary)
    {
        if (focus < 0 || !HasDefender(focus)) return false;
        int best = -1;
        bool harvesting = false;
        CombatForecast forecast = default;
        for (int index = 1; index < commands.Count; index++)
        {
            var candidate = commands[index];
            var unit = live.Unit(candidate.UnitKey);
            if (candidate.Action != AiAction.Attack || candidate.Target != focus || unit == null) continue;
            bool harvester = unit.basicAbilities.combat.movementRestoreAfterKill > 0;
            if (!harvester && !allowOrdinary || best >= 0 && harvesting && !harvester) continue;
            // The current promotion is a finishing attack: its kill bound is
            // stricter than the dice-tier bound for a non-free suppression move.
            if (adaptive && live.TryAttackImpact(candidate, out var impact)
                && !impact.CouldMatterForReorder(candidate.ExpectedCounter > 0, finishing: true)) continue;
            if (!live.Forecast(candidate, owner, out _, out _, out var current)
                || current.KillChance < .8 || current.DeathChance > .2) continue;
            if (adaptive && !harvester && current.Counter > 0 && live.ExchangeValue(candidate, current) <= 0) continue;
            if (best >= 0 && harvesting == harvester && current.Counter >= forecast.Counter) continue;
            best = index;
            harvesting = harvester;
            forecast = current;
            if (!adaptive) break;
        }
        if (best < 0) return false;
        var promoted = commands[best] with { ExpectedCounter = forecast.Counter, ExpectedDeath = forecast.DeathChance };
        commands.RemoveAt(best);
        if (!adaptive)
            commands.RemoveAll(c => c.Action == AiAction.Move && c.UnitKey == promoted.UnitKey);
        commands.Insert(0, promoted);
        return true;
    }

    private void RememberCombatTarget(int target)
    {
        pendingCombatObservation = null;
        if (!adaptive || !HasDefender(target)) return;
        var defender = scene.GetArea(target).GetArmy(0);
        pendingCombatObservation = (target, defender, defender.GetNumDices());
    }

    private int ReadSuppressionOpportunity()
    {
        var observation = pendingCombatObservation;
        pendingCombatObservation = null;
        if (observation is not { } prior || !HasDefender(prior.Target)) return -1;
        var defender = scene.GetArea(prior.Target).GetArmy(0);
        // No probabilistic forecast is needed to detect a real tier drop. A
        // changed front defender also warrants comparing current retaliation.
        return !ReferenceEquals(defender, prior.Defender) || defender.GetNumDices() < prior.Dice ? prior.Target : -1;
    }

    /// <summary>After actual suppression, a planned non-free attacker may take
    /// over before the next free shot. It need not kill in one hit. The free
    /// shot remains queued as fallback, and keeps its AP if the target clears.</summary>
    private bool PromoteAfterSuppression(int focus)
    {
        var nextFree = commands.FirstOrDefault(c => c.Action == AiAction.Attack);
        if (nextFree == null || nextFree.Target != focus
            || !live.Forecast(nextFree, owner, out _, out _, out var free) || free.CanCounter) return false;
        int selected = -1;
        double best = 0;
        CombatForecast selectedForecast = default;
        for (int index = 1; index < commands.Count; index++)
        {
            var candidate = commands[index];
            if (candidate.Action != AiAction.Attack || candidate.Target != focus
                || candidate.UnitKey == nextFree.UnitKey || live.Unit(candidate.UnitKey) == null) continue;
            if (live.TryAttackImpact(candidate, out var impact)
                && !impact.CouldMatterForReorder(hasCounter: true, finishing: false)) continue;
            if (!live.Forecast(candidate, owner, out _, out _, out var current)
                || !current.CanCounter || current.DeathChance > .2
                || current.Counter > Math.Max(1, candidate.ExpectedCounter)) continue;
            double value = live.ExchangeValue(candidate, current);
            if (value <= best) continue;
            best = value;
            selected = index;
            selectedForecast = current;
        }
        if (selected < 0) return false;
        var promoted = commands[selected] with
        {
            ExpectedCounter = selectedForecast.Counter, ExpectedDeath = selectedForecast.DeathChance
        };
        commands.RemoveAt(selected);
        commands.Insert(0, promoted);
        return true;
    }
}
