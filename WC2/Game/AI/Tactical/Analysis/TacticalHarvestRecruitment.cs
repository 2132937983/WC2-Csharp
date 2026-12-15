namespace WC2.AI;

internal sealed partial class TacticalProcurement
{
    internal bool CanFillHarvestRole(TacticalArea area, TacticalUnit unit)
    {
        var mission = Mission(area);
        return unit.Definition.combat.movementRestoreAfterKill > 0 && mission.Harvest > 0
            && HarvestCapability(area, unit, mission.HarvestScope).Output > 0 && !rules.Exhausted;
    }

    private readonly Dictionary<(int Area, TacticalUnit Unit, TacticalHarvestScope Scope), TacticalCapability> harvestCapabilities = new();

    /// <summary>Future regional participation, separate from this turn's firing
    /// opportunity. Traverse only legal territory within the configured scope;
    /// occupied enemy land is an attack target, never a shortcut. This estimates
    /// a role need and never grants the unit extra real movement or damage.</summary>
    private TacticalCapability HarvestCapability(TacticalArea source, TacticalUnit unit, TacticalHarvestScope scope)
    {
        if (scope == null || scope.Enemies.Length == 0) return default;
        if (harvestCapabilities.TryGetValue((source.Id, unit, scope), out var cached)) return cached;
        int movement = TacticalUnitStrength.MaximumMovement(unit);
        if (!ActionMovementRules.CanAttack(unit.Definition.combat.attack, movement)) return default;
        var ready = unit with { Movement = movement, Active = true };
        var pending = new Queue<int>(); pending.Enqueue(source.Id);
        var seen = new HashSet<int> { source.Id };
        double output = 0, counter = 0;
        while (pending.TryDequeue(out int id))
        {
            if (!rules.TryWork()) break;
            var origin = rules.ReadArea(id);
            foreach (var enemy in scope.Enemies)
            {
                if (!rules.CanTarget(id, ready, enemy.Id)) continue;
                var forecast = rules.Forecast(origin, enemy, ready, enemy.Units.First(u => u.Hp > 0));
                if (forecast.Damage <= 0) continue;
                var defender = enemy.Units.First(u => u.Hp > 0);
                double value = TacticalPreferences.DamageCapability(defender, forecast);
                if (value > output || value == output && forecast.Counter < counter)
                { output = value; counter = forecast.Counter; }
            }
            if (movement <= 0) continue;
            foreach (int next in origin.Neighbors)
            {
                if (!scope.Areas.Contains(next) || seen.Contains(next)) continue;
                var area = rules.ReadArea(next);
                if (!rules.CanEnter(area, ready, board.Country, board.Alliance)) continue;
                seen.Add(next); pending.Enqueue(next);
            }
        }
        var result = new TacticalCapability(output, counter, 0, TacticalUnitStrength.Evaluate(unit).Durability, 0, 0);
        if (!rules.Exhausted) harvestCapabilities[(source.Id, unit, scope)] = result;
        return result;
    }
}
