using WC2.AI;

namespace WC2;

internal static class TacticalCoalitionSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Tactical coalition: " + message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(int key, int attack, double value = 100)
        {
            var definition = new ArmyDef { id = 82000 + key, name = "coalition-" + key,
                hp = 100, movement = 1, minAttack = attack, maxAttack = attack };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definition.combat.attack.range.maxRange = 1000;
            definition.combat.counter.range.maxRange = 1000;
            return new(key, 0, definition, 100, 100, 1, true, 0, 0, 0, 0, 0, value, 0, 0);
        }
        var actor = Unit(1, 6, 500);
        var defender = Unit(2, 8);
        var ally = Unit(3, 15) with { Active = false, Movement = 0 };
        var board = template with
        {
            Country = 0, Alliance = 1, Cards = [], TransportCards = [],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND),
                new(2, "ally", 1, DEFEAT_TYPE.LAND)],
            Areas = [new(0, 1, 2, true, false, false, 0, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [1, 2], [defender], StrategicValue: 300),
                new(1, 0, 1, true, false, false, 100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [0], [actor]),
                new(2, 2, 1, true, false, false, -100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [0],
                    [ally, ally with { Key = 4, Slot = 1 }])],
            Policy = template.Policy with { Workers = 1, CombatDepth = 0, ExtinctionBonus = 0 }
        };
        SiegeForces Forces(TacticalSnapshot s) => new TacticalRules(s, CancellationToken.None).Siege(s.Areas[0]);
        var together = Forces(board);
        var alone = board with { Areas = board.Areas.Select(a => a.Id == 2 ? a with { Units = [] } : a).ToArray() };
        Check(together.Overwhelming && together.AlliedFront > 0 && !Forces(alone).Overwhelming,
            "allied troops with a real firing line contribute discounted strength to a joint siege");
        Check(together.ReadyAttackers == 3 && together.AlliedFront == 150 * board.Policy.AlliedSupportWeight,
            "allies that finished their turn still contribute advisory next-turn support rather than disappearing from assessment");
        foreach (int depth in new[] { 0, 3 })
        {
            var plan = TacticalPlanner.Plan(board with { Policy = board.Policy with { CombatDepth = depth } },
                new(), CancellationToken.None);
            Check(plan.Proposals.First().Action == AiAction.Attack && plan.Proposals.First().Source == 1,
                $"combat depth {depth}: a jointly superior siege starts with this country's own attacker");
            Check(plan.Proposals.All(p => board.Areas[p.Source].Owner == board.Country)
                && plan.Proposals.Where(p => p.Sequence != null).SelectMany(p => p.Sequence.Commands)
                    .All(c => board.Areas[c.Source].Owner == board.Country),
                "coalition strength never authorizes commands for an allied country's units");
        }
        Check(Forces(board with { Areas = board.Areas.Select(a => a.Id == 2
            ? a with { Alliance = (int)NEUTRAL } : a).ToArray() }).AlliedFront == 0,
            "neutral armies never become supporting allies");
        Check(Forces(board with { Areas = board.Areas.Select(a => a.Id == 2
            ? a with { Spectator = true } : a).ToArray() }).AlliedFront == 0,
            "spectator armies are excluded from coalition strength");
        Check(Forces(board with { Policy = board.Policy with { AlliedSupportWeight = 0 } }).AlliedFront == 0,
            "the allied support discount is independently configurable down to zero");
        var blind = board with { Areas = board.Areas.Select(a => a.Id == 2 ? a with
            { Units = a.Units.Select(u => u with { Definition = TacticalDefinitions.Copy(u.Definition) }).ToArray() } : a).ToArray() };
        foreach (var u in blind.Areas[2].Units) u.Definition.combat.attack.range.minRange = 2000;
        Check(Forces(blind).AlliedFront == 0,
            "adjacent allied minimum-range units do not count when they cannot shoot or reposition to the objective");

        var infantry = Unit(5, 8, 150);
        var blocked = board with { Areas = [board.Areas[0] with { StrategicValue = 0, Neighbors = [1], Units = [Unit(6, 10)] },
            board.Areas[1] with { Neighbors = [0, 2], Units = [infantry, infantry with { Key = 7, Slot = 1 }] },
            board.Areas[2] with { Owner = 1, Alliance = 2, Enabled = false, Units = [], Neighbors = [1] }] };
        var blockage = Forces(blocked);
        Check(blockage.Bottleneck && blockage.SupportedAssault && !blockage.Overwhelming,
            "a sole low-value land objective can justify supported attrition without requiring the full high-value siege threshold");
        foreach (int depth in new[] { 0, 3 })
            Check(TacticalPlanner.Plan(blocked with { Policy = blocked.Policy with { CombatDepth = depth } },
                new(), CancellationToken.None).Proposals.First().Action == AiAction.Attack,
                $"combat depth {depth}: a country with one supported attack direction chips down its blocker instead of resting");
        var alternative = blocked with { Areas = blocked.Areas.Select(a => a.Id == 2 ? a with { Enabled = true } : a).ToArray() };
        Check(!Forces(alternative).Bottleneck && !Forces(alternative).SupportedAssault,
            "an open hostile land alternative removes sole-objective attrition priority");
        var first = TacticalPlanner.Plan(blocked, new(), CancellationToken.None);
        var warm = TacticalPlanner.Plan(alternative, new(), CancellationToken.None, first.Cache);
        Check(warm.Proposals.SequenceEqual(TacticalPlanner.Plan(alternative, new(), CancellationToken.None).Proposals),
            "opening another attack direction invalidates cached sole-objective incentives");
        var hopeless = blocked with { Areas = blocked.Areas.Select(a => a.Id == 1 ? a with
            { Units = [Unit(8, 1) with { Hp = 10 }] } : a).ToArray() };
        Check(!Forces(hopeless).SupportedAssault && !TacticalPlanner.Plan(hopeless, new(), CancellationToken.None)
            .Proposals.Any(p => p.Action == AiAction.Attack),
            "a sole objective does not force a hopeless unsupported suicide attack");
        return checks;
    }
}
