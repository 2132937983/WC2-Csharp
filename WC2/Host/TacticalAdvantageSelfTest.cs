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
        // Keep the immediate front connected to our territory so the test
        // distinguishes a genuine sparse expansion from a reachable frontal
        // capture. The expansion objective is evaluated from a separate
        // board whose near corridor is already friendly.
        var frontalPlan = new TacticalOperationalPlan(board, new double[9], CancellationToken.None);
        Check(!frontalPlan.Operations.Any(o => o.Goal == StrategicGoal.ExpandAdvantage)
            && frontalPlan.Operations.Any(o => o.Goal == StrategicGoal.Capture),
            "a viable frontal capture takes precedence over expansion saving");
        var expansionAreas = areas.Select(a => a.Id is >= 1 and < 8
            ? a with { Owner = 0, Alliance = 1 } : a).ToArray();
        var expansionBoard = board with { Areas = expansionAreas,
            Policy = board.Policy with { OperationalRadius = 1 } };
        var plan = new TacticalOperationalPlan(expansionBoard, new double[9], CancellationToken.None);
        var objective = plan.Operations.Single(o => o.Goal == StrategicGoal.ExpandAdvantage);
        Check(objective.Target == 8, "sparse land corridors support a persistent expand-advantage objective beyond the immediate border");
        var next = new TacticalOperationalPlan(expansionBoard with { Turn = 2, CampaignState = plan.State }, new double[9], CancellationToken.None);
        Check(next.Operations.Any(o => o.Goal == StrategicGoal.ExpandAdvantage && o.Target == 8 && o.StartedTurn == 1),
            "an uncompleted sparse objective retains its intent across turns without persisting stale execution commands");
        var restored = JsonSerializer.Deserialize<AiCampaignState>(JsonSerializer.Serialize(next.State));
        restored.Validate(9);
        Check(restored.StrategicOperations.Any(o => o.Goal == StrategicGoal.ExpandAdvantage && o.Target == 8),
            "expand-advantage intent survives campaign-state serialization and validation");
        var crowded = (TacticalArea[])areas.Clone();
        crowded[7] = crowded[7] with { Units = Enumerable.Range(0, 4).Select(i => actor with { Key = 10 + i, Slot = i }).ToArray() };
        var dense = expansionBoard with { Areas = crowded, Turn = 2, CampaignState = plan.State };
        Check(!new TacticalAdvantageExpansion(dense, CancellationToken.None).Allows(8)
            && !new TacticalOperationalPlan(dense, new double[9], CancellationToken.None).Operations
                .Any(o => o.Goal == StrategicGoal.ExpandAdvantage && o.Target == 8),
            "enemy reinforcement invalidates sparse expansion instead of retaining the old low-density intent blindly");
        var elite = TacticalDefinitions.Copy(def); elite.minAttack = elite.maxAttack = 80;
        crowded[7] = crowded[7] with { Units = [actor with { Key = 10, Definition = elite }] };
        var powerDensity = TacticalExpansionDensity.Assess(expansionBoard with { Areas = crowded }, 8);
        Check(powerDensity.UnitsPerArea <= expansionBoard.Policy.AdvantageEnemyUnitDensity && !powerDensity.Sparse(expansionBoard.Policy),
            "a single powerful defender can block expansion even when enemy headcount density is low");
        var sea = (TacticalArea[])areas.Clone(); sea[4] = sea[4] with { Sea = true };
        Check(!new TacticalAdvantageExpansion(expansionBoard with { Areas = sea }, CancellationToken.None).Candidates([0]).Any(p => p.Target == 8),
            "land advantage expansion does not route through sea just because the distant city is vacant");
        var blocked = areas.Select(a => a.Id == 1
            ? a with { Owner = 1, Alliance = 2, Units = [actor with { Key = 20 }] }
            : a.Id == 2 ? a with { Owner = -1, Alliance = -1, StrategicValue = 500 } : a).ToArray();
        Check(!new TacticalAdvantageExpansion(expansionBoard with { Areas = blocked }, CancellationToken.None)
                .Candidates([0, 1]).Any(p => p.Target == 2),
            "an occupied enemy border blocks expansion even when white land exists behind it");
        var disabled = expansionBoard with { Policy = expansionBoard.Policy with { AdvantageExpansionPreference = 0 } };
        Check(!new TacticalOperationalPlan(disabled, new double[9], CancellationToken.None).Operations.Any(o => o.Goal == StrategicGoal.ExpandAdvantage),
            "expansion preference can disable the new persistent intent independently of ordinary attacks");
        return checks;
    }
}
