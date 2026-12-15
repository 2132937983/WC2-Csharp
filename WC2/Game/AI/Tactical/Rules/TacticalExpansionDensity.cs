namespace WC2.AI;

internal readonly record struct TacticalDensity(bool Complete, int Land, int EnemyUnits, double EnemyPower)
{
    internal double UnitsPerArea => EnemyUnits / (double)Math.Max(1, Land);
    internal double PowerPerArea => EnemyPower / Math.Max(1, Land);
    internal bool Sparse(AiPolicy policy) => Complete && Land > 0
        && UnitsPerArea <= policy.AdvantageEnemyUnitDensity && PowerPerArea <= policy.AdvantageEnemyPowerDensity;
}

/// <summary>One land-density definition for detached intent and the final live
/// production guard. Count every hostile faction, excluding sea/disabled/neutral
/// territory and observers. This checks density, not an invented movement rule.</summary>
internal static class TacticalExpansionDensity
{
    private static TacticalDensity Calculate(int origin, int radius, Func<int, bool> land,
        Func<int, IEnumerable<int>> neighbors, Func<int, (int Count, double Power)> enemies, Func<bool> work)
    {
        if (!land(origin)) return default;
        var queue = new Queue<(int Id, int Depth)>(); queue.Enqueue((origin, 0));
        var seen = new HashSet<int> { origin };
        int cells = 0, count = 0; double power = 0;
        while (queue.TryDequeue(out var node))
        {
            if (work != null && !work()) return new(false, cells, count, power);
            cells++;
            var enemy = enemies(node.Id); count += enemy.Count; power += enemy.Power;
            if (node.Depth >= radius) continue;
            foreach (int next in neighbors(node.Id))
                if (land(next) && seen.Add(next)) queue.Enqueue((next, node.Depth + 1));
        }
        return new(true, cells, count, power);
    }

    internal static TacticalDensity Assess(TacticalSnapshot board, int origin, Func<bool> work = null) => Calculate(origin,
        board.Policy.AdvantageDensityRadius,
        id => board.Areas[id] is { Enabled: true, Sea: false, Spectator: false } a,
        id => board.Areas[id].Neighbors,
        id => board.Areas[id] is { Owner: >= 0 } a && a.Alliance != board.Alliance
            ? (a.Units.Count(u => u.Hp > 0), a.Units.Sum(TacticalUnitStrength.EvaluatePower)) : (0, 0d), work);

    internal static TacticalDensity Assess(CScene scene, CCountry owner, int origin)
    {
        var calculator = new CFight();
        return Calculate(origin, owner.Ai.Policy.AdvantageDensityRadius,
            id => scene.GetArea(id) is { } a && a.info.enable && !a.info.sea && a.country?.IsSpectator != true,
            id => Enumerable.Range(0, scene.GetNumAdjacentAreas(id)).Select(n => scene.GetAdjacentAreaID(id, n)),
            id =>
            {
                var area = scene.GetArea(id);
                if (area.country == null || area.country.alliance == owner.alliance) return (0, 0d);
                int count = 0; double power = 0;
                for (int slot = 0; slot < area.armyCount; slot++)
                {
                    var army = area.GetArmy(slot); if (army.hp <= 0) continue;
                    var (attack, defence) = calculator.GetArmyExtraAttackDefence(area, army);
                    if (area.installationType is FORT or ENTRENCHMENT || area.info.areaType == CAPITAL) defence--;
                    power += TacticalUnitStrength.Evaluate(army.hp, army.maxHp, army.basicAbilities.minAttack,
                        army.basicAbilities.maxAttack, attack, defence).Power; count++;
                }
                return (count, power);
            }, null);
    }
}
