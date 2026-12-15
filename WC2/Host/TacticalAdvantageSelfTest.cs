using System.Text.Json;
using WC2.AI;

namespace WC2;

internal static class TacticalAdvantageSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Advantage expansion: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var def = new ArmyDef { id = 985000, hp = 200, movement = 3, minAttack = 4, maxAttack = 4 };
        armydef_internal.SetDefaultCombatProfile(def.combat.attack); armydef_internal.SetDefaultCombatProfile(def.combat.counter);
        var actor = new TacticalUnit(1, 0, def, 200, 200, 3, true, 0, 0, 0, 0, 0, 200, 0, 0);
        var areas = Enumerable.Range(0, 9).Select(id => new TacticalArea(id, id == 0 ? 0 : id % 2 + 1,
            id == 0 ? 1 : id % 2 + 2, true, false, false, id * 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0,
            new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 9).ToArray(), id == 0 ? [actor] : [],
            StrategicValue: id == 8 ? 500 : 1)).ToArray();
        var board = template with { Country = 0, Alliance = 1, Areas = areas, Turn = 1,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "opponent-a", 2, DEFEAT_TYPE.LAND), new(2, "opponent-b", 3, DEFEAT_TYPE.LAND)],
            Cards = [], TransportCards = [], EnemyProduction = [], CampaignState = new(), Campaign = null, Operational = null,
            Policy = new() { Workers = 1, CombatDepth = 0, DefenceEnterRisk = 1 },
            AdaptivePlanning = true, PostAttackPlanning = true, PersistentPlanning = true };
        var plan = new TacticalOperationalPlan(board, new double[9], CancellationToken.None);
        var objective = plan.Operations.Single(o => o.Goal == StrategicGoal.ExpandAdvantage);
        Check(objective.Target == 8, "sparse land corridors support a persistent expand-advantage objective beyond the immediate border");
        var next = new TacticalOperationalPlan(board with { Turn = 2, CampaignState = plan.State }, new double[9], CancellationToken.None);
        Check(next.Operations.Any(o => o.Goal == StrategicGoal.ExpandAdvantage && o.Target == 8 && o.StartedTurn == 1),
            "an uncompleted sparse objective retains its intent across turns without persisting stale execution commands");
        var restored = JsonSerializer.Deserialize<AiCampaignState>(JsonSerializer.Serialize(next.State));
        restored.Validate(9);
        Check(restored.StrategicOperations.Any(o => o.Goal == StrategicGoal.ExpandAdvantage && o.Target == 8),
            "expand-advantage intent survives campaign-state serialization and validation");
        var crowded = (TacticalArea[])areas.Clone();
        crowded[7] = crowded[7] with { Units = Enumerable.Range(0, 4).Select(i => actor with { Key = 10 + i, Slot = i }).ToArray() };
        var dense = board with { Areas = crowded, Turn = 2, CampaignState = plan.State };
        Check(!new TacticalAdvantageExpansion(dense, CancellationToken.None).Allows(8)
            && !new TacticalOperationalPlan(dense, new double[9], CancellationToken.None).Operations
                .Any(o => o.Goal == StrategicGoal.ExpandAdvantage && o.Target == 8),
            "enemy reinforcement invalidates sparse expansion instead of retaining the old low-density intent blindly");
        var elite = TacticalDefinitions.Copy(def); elite.minAttack = elite.maxAttack = 80;
        crowded[7] = crowded[7] with { Units = [actor with { Key = 10, Definition = elite }] };
        var powerDensity = TacticalExpansionDensity.Assess(board with { Areas = crowded }, 8);
        Check(powerDensity.UnitsPerArea <= board.Policy.AdvantageEnemyUnitDensity && !powerDensity.Sparse(board.Policy),
            "a single powerful defender can block expansion even when enemy headcount density is low");
        var sea = (TacticalArea[])areas.Clone(); sea[4] = sea[4] with { Sea = true };
        Check(!new TacticalAdvantageExpansion(board with { Areas = sea }, CancellationToken.None).Candidates([0]).Any(p => p.Target == 8),
            "land advantage expansion does not route through sea just because the distant city is vacant");
        var disabled = board with { Policy = board.Policy with { AdvantageExpansionPreference = 0 } };
        Check(!new TacticalOperationalPlan(disabled, new double[9], CancellationToken.None).Operations.Any(o => o.Goal == StrategicGoal.ExpandAdvantage),
            "expansion preference can disable the new persistent intent independently of ordinary attacks");
        return checks;
    }
}
