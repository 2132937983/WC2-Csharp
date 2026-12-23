using WC2.AI;

namespace WC2;

/// <summary>Threat filtering is a one-way relaxation of the original assault
/// assessment. It must not discover new enemies or devalue friendly strength.</summary>
internal static class TacticalThreatFilterSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Offensive threat filter: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int attack, int movement = 3)
        {
            var definition = new ArmyDef { id = 973000 + checked((int)key), hp = 100, movement = movement,
                minAttack = attack, maxAttack = attack };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            return new(key, 0, definition, 100, 100, movement, true, 0, 0, 0, 0, 0, 100, 0, 0);
        }
        var actor = Unit(1, 15);
        var defender = Unit(2, 3);
        var supporter = Unit(3, 15);
        var irrelevant = Unit(4, 100);
        int[][] links = [[1, 4], [0, 2], [1, 3], [2], [0]];
        var board = template with { Country = 0, Alliance = 1, PostAttackPlanning = true, AdaptivePlanning = true,
            Cards = [], TransportCards = [], Campaign = null, Operational = null, CampaignState = new(),
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND), new(2, "ally", 1, DEFEAT_TYPE.LAND)],
            Areas = links.Select((neighbors, id) => new TacticalArea(id,
                id is 0 or 3 ? 1 : id == 4 ? 2 : 0, id is 0 or 3 ? 2 : 1,
                true, false, false, id * 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, neighbors,
                id == 0 ? [defender] : id == 1 ? [actor, actor with { Key = 5, Slot = 1 }, actor with { Key = 6, Slot = 2 }]
                    : id == 3 ? [irrelevant] : id == 4 ? [supporter] : [], StrategicValue: id == 0 ? 300 : 0)).ToArray(),
            Policy = new() { Workers = 1, CombatDepth = 0 } };
        var rules = new TacticalRules(board, CancellationToken.None);
        var facts = rules.SiegeFacts(board.Areas[0]);
        var forces = rules.Siege(board.Areas[0], 1);
        Check(facts.Baseline.Overwhelming && forces.Overwhelming && forces.EnemyRear == 0,
            "a real enemy within two hops of the attacker but outside the original objective neighborhood cannot become a new caution penalty");
        Check(ReferenceEquals(facts, rules.SiegeFacts(board.Areas[0])),
            "different attack origins share the same original force facts instead of spending the main search quota again");
        var wounded = board with { Areas = board.Areas.Select(a => a.Id == 0
            ? a with { Units = [defender with { Hp = 1 }] } : a).ToArray() };
        var woundedRules = new TacticalRules(wounded, CancellationToken.None);
        var woundedForces = woundedRules.Siege(wounded.Areas[0], 1);
        Check(woundedForces.OwnFront == board.Areas[1].Units.Sum(TacticalUnitStrength.EvaluatePower)
            && woundedForces.AlliedFront == TacticalUnitStrength.EvaluatePower(supporter) * board.Policy.AlliedSupportWeight,
            "damage capped by a wounded defender never shrinks our own or allied offensive force credit");
        var addRear = board with { Areas = board.Areas.Select(a => a.Id == 2
            ? a with { Owner = 1, Alliance = 2, Units = [Unit(7, 40)] } : a).ToArray() };
        foreach (int mode in new[] { 0, 1 })
        foreach (int budget in new[] { 1, 4096 })
        {
            var candidate = addRear with { Policy = board.Policy with { OccupationThreatMode = mode, ResponsePlanningNodes = budget } };
            var query = new TacticalRules(candidate, CancellationToken.None);
            var baseline = query.SiegeFacts(candidate.Areas[0]).Baseline;
            int mainWork = query.WorkUsed;
            foreach (int origin in new[] { -1, 1, 4 })
            {
                var filtered = query.Siege(candidate.Areas[0], origin);
                Check(filtered.OwnFront == baseline.OwnFront && filtered.OwnRear == baseline.OwnRear
                    && filtered.AlliedFront == baseline.AlliedFront && filtered.AlliedRear == baseline.AlliedRear
                    && filtered.ReadyAttackers == baseline.ReadyAttackers
                    && filtered.EnemyFront <= baseline.EnemyFront && filtered.EnemyRear <= baseline.EnemyRear
                    && (!baseline.Overwhelming || filtered.Overwhelming)
                    && (!baseline.SupportedAssault || filtered.SupportedAssault),
                    $"mode={mode}, filter budget={budget}, origin={origin}: threat filtering preserves offensive credit and can only reduce old enemy threat");
                var forecast = query.Forecast(candidate.Areas[1], candidate.Areas[0], actor, defender);
                double OldScore() => TacticalPreferences.HitValue(candidate.Policy, candidate.Areas[0], actor, forecast, baseline, 0, 0, false, false);
                double NewScore() => TacticalPreferences.HitValue(candidate.Policy, candidate.Areas[0], actor, forecast, filtered, 0, 0, false, false);
                Check(NewScore() >= OldScore(),
                    "the same legal attack cannot lose exchange value because of the new threat filter");
            }
            // Forecasts are not charged as search steps. All added filtering
            // ran on its own allowance rather than shrinking combat search.
            Check(query.WorkUsed == mainWork,
                "the added threat filter consumes no original combat-planning work allowance");
        }
        var exhaustedPolicy = addRear with { Policy = board.Policy with { ResponsePlanningNodes = 1 } };
        var exhaustedRules = new TacticalRules(exhaustedPolicy, CancellationToken.None);
        Check(exhaustedRules.Siege(exhaustedPolicy.Areas[0], 1) == exhaustedRules.SiegeFacts(exhaustedPolicy.Areas[0]).Baseline,
            "an incomplete extra filter falls back to the old judgment instead of suppressing an accepted assault");
        return checks;
    }
}
