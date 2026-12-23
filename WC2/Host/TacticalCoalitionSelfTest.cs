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
        TacticalUnit Unit(long key, int attack, double value = 100)
        {
            var definition = new ArmyDef { id = 82000 + checked((int)key), name = "coalition-" + key,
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
        var wideCoalition = board with { Countries = Enumerable.Range(0, 66)
            .Select(id => new TacticalCountry(id, "country-" + id, id == 0 || id == 2 ? 1 : 2, DEFEAT_TYPE.LAND)).ToArray(),
            Policy = board.Policy with { AlliedSupportWeight = .75, AlliedEarlierSupportWeight = .5 },
            Areas = board.Areas.Append(board.Areas[0] with { Id = 3, Owner = 65 }).ToArray() };
        Check(TacticalCoalition.WeightAgainst(wideCoalition, wideCoalition.Areas[2], [0, 0, 3, 3]) == .5
            && TacticalCoalition.WeightAgainst(wideCoalition, wideCoalition.Areas[2], []) == .75,
            "pooled ally weights retain duplicate-country semantics and support country IDs beyond the allocation-free bit mask");
        var playerFirst = board with { Country = 2,
            Countries = [new(0, "player", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND),
                new(2, "current", 1, DEFEAT_TYPE.LAND), new(3, "later-enemy", 2, DEFEAT_TYPE.LAND)] };
        var playerArea = board.Areas[2] with { Owner = 0 };
        Check(TacticalCoalition.Weight(playerFirst, playerArea, 1) == .85
            && TacticalCoalition.Weight(playerFirst, playerArea, 3) == .75,
            "the player acts first after round wrap: before an already-acted target, after a target still due this round");
        var together = Forces(board);
        var alone = board with { Areas = board.Areas.Select(a => a.Id == 2 ? a with { Units = [] } : a).ToArray() };
        Check(together.Overwhelming && together.AlliedFront > 0 && !Forces(alone).Overwhelming,
            "allied troops with a real firing line contribute discounted strength to a joint siege");
        Check(together.ReadyAttackers == 3 && together.AlliedFront == 150 * board.Policy.AlliedSupportWeight,
            "allies that finished their turn still contribute advisory next-turn support rather than disappearing from assessment");
        var earlier = board with { Countries = [board.Countries[0], board.Countries[2] with { Id = 1 },
                board.Countries[1] with { Id = 2 }],
            Areas = board.Areas.Select(a => a.Owner == 1 ? a with { Owner = 2 }
                : a.Owner == 2 ? a with { Owner = 1 } : a).ToArray() };
        Check(Forces(earlier).AlliedFront == 150 * .85 && together.AlliedFront == 150 * .75,
            "joint siege credits allies acting before the target at 85 percent and later allies at 75 percent");
        var fourCountries = board with { Country = 2,
            Countries = board.Countries.Append(new TacticalCountry(3, "fourth", 2, DEFEAT_TYPE.LAND)).ToArray() };
        Check(TacticalCoalition.Weight(fourCountries, board.Areas[2] with { Owner = 3 }, 0) == .85
            && TacticalCoalition.Weight(fourCountries, board.Areas[2] with { Owner = 0 }, 3) == .75,
            "support compares upcoming cyclic turns instead of raw country indices across round boundaries");
        Check(TacticalCoalition.Weight(fourCountries with { Country = 1 }, board.Areas[2], 0) == .85,
            "an ally yet to act this round precedes the next turn of an enemy that already acted this round");
        Check(TacticalCoalition.Weight(fourCountries, board.Areas[2] with { Owner = 0 }, 1) == .85
            && TacticalCoalition.Weight(fourCountries, board.Areas[2] with { Owner = 1 }, 0) == .75
            && TacticalCoalition.Weight(fourCountries, board.Areas[2], 0) == 1,
            "allies and enemies that both already acted are compared on their next turns; own strength remains 100 percent");
        Check(TacticalCoalition.Weight(earlier with { Policy = earlier.Policy with { AlliedSupportWeight = 0 } }, earlier.Areas[2], 2) == 0
            && TacticalCoalition.Weight(earlier, earlier.Areas[2], -1) == .75,
            "disabling allied assistance still works and an unknown target retains the conservative default");
        var multipleTargets = board with { Countries = fourCountries.Countries,
            Areas = board.Areas.Append(board.Areas[0] with { Id = 3, Owner = 3 }).ToArray() };
        Check(TacticalCoalition.WeightAgainst(multipleTargets, multipleTargets.Areas[2], [0, 3]) == .75
            && TacticalCoalition.WeightAgainst(multipleTargets, multipleTargets.Areas[2], [3]) == .85,
            "pooled threats from several enemy countries use the lower applicable support weight without double counting");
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
        var ineffectiveShip = Unit(90, 100) with { Hp = 1000, MaxHp = 1000 };
        ineffectiveShip.Definition.isNavy = true;
        ineffectiveShip.Definition.combat.attack.range.maxRange = 2000;
        ineffectiveShip.Definition.combat.attackDamageRates.armyIds[actor.Definition.id] = 0;
        ineffectiveShip.Definition.combat.attackDamageRates.armyIds[defender.Definition.id] = 0;
        var enemyFleet = board with { Areas = board.Areas.Select(a => a.Id == 2
            ? a with { Owner = 1, Alliance = 2, Sea = true, Units = [ineffectiveShip] } : a).ToArray() };
        Check(Forces(enemyFleet).EnemyRear < 5,
            "a nearby fleet limited to the native one-damage floor contributes only effective threat instead of its huge nominal power");
        var alliedFleet = board with { Areas = board.Areas.Select(a => a.Id == 2
            ? a with { Sea = true, Units = [ineffectiveShip] } : a).ToArray() };
        Check(Forces(alliedFleet).AlliedFront == TacticalUnitStrength.EvaluatePower(ineffectiveShip) * board.Policy.AlliedSupportWeight,
            "enemy threat filtering preserves the original allied support credit rather than reducing our offensive force");
        var distantEnemy = Unit(91, 100);
        var separateApproaches = board with { Areas = board.Areas.Select(a => a.Id == 2 ? a with { Neighbors = [0, 3] } : a)
            .Append(new TacticalArea(3, 1, 2, true, false, false, -200, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, [2], [distantEnemy])).ToArray() };
        var approachRules = new TacticalRules(separateApproaches, CancellationToken.None);
        Check(approachRules.Siege(separateApproaches.Areas[0], 2).EnemyFront
            > approachRules.Siege(separateApproaches.Areas[0], 1).EnemyFront,
            "different attacking stacks use their own next-turn threat neighborhoods instead of importing the other approach's danger");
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
