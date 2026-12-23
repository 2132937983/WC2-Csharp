using WC2.AI;

namespace WC2;

internal static class TacticalBreakoutCaptureSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Local capture breakout: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int hp, int attack, bool navy = false)
        {
            var def = new ArmyDef { id = 976000 + checked((int)key), hp = hp, movement = 3,
                minAttack = attack, maxAttack = attack, isNavy = navy };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            return new(key, 0, def, hp, hp, 3, true, 0, 0, 0, 0, 0, 100, 0, 0);
        }
        var own = Unit(1, 50, 2);
        var enemy = Unit(2, 300, 20);
        int[][] links = [[1, 2], [0], [0, 3], [2, 4], [3]];
        var areas = links.Select((neighbors, id) => new TacticalArea(id, id == 0 ? 0 : id == 4 ? 2 : 1,
            id == 0 ? 1 : id == 4 ? (int)NEUTRAL : 2, true, false, false, id * 100, 0,
            NORMAL, NO_INSTALLATION, 0, 0, 0, neighbors, id == 0 ? [own] : id == 1 ? [enemy] : [])).ToArray();
        var board = template with { Country = 0, Alliance = 1, Areas = areas, AdaptivePlanning = true,
            PersistentPlanning = false, PostAttackPlanning = true, Cards = [], TransportCards = [],
            Campaign = null, Operational = null, CampaignState = new(), Expeditions = null, ExpansionSites = null,
            GarrisonReserved = [], EnemyProduction = [], CoverRecruits = [],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND),
                new(2, "neutral", (int)NEUTRAL, DEFEAT_TYPE.LAND)],
            Policy = new() { Workers = 1, CombatDepth = 0, OccupationThreatMode = 1, OccupationThreatRadius = 3 } };
        var query = new TacticalRules(board, CancellationToken.None);
        Check(query.Hostile(areas[4]) && query.Reachable(areas[0], own).ContainsKey(4),
            "neutral foreign land is a legal hostile capture candidate within maximum movement");
        var baseline = TacticalThreatAssessment.Against(query, 0);
        Check(baseline.Complete && baseline.Attackers == 1 && baseline.Damage > 0,
            "local threat checks actual next-turn movement range and positive damage");
        var escape = TacticalBreakoutCapture.Plan(board, CancellationToken.None).FirstOrDefault();
        Check(escape?.Destination == 4 && escape.Sequence.Commands.First().Action == AiAction.Move,
            "an outmatched unit captures the farthest safer neutral territory instead of being frozen by absolute danger");
        var projection = TacticalProposalProjection.Apply(board, escape, new(board, CancellationToken.None));
        var after = TacticalThreatAssessment.Against(new(projection, CancellationToken.None), 4);
        Check(after.Complete && after.Damage < baseline.Damage && projection.Areas[4].Owner == 0,
            "capture breakout actually lowers projected next-turn threat and changes foreign ownership");
        var strong = Unit(3, 500, 50);
        strong.Definition.combat.attack.range.maxRange = 2000;
        var withSupport = board with { Areas = board.Areas.Select(a => a.Id == 0 ? a with { Neighbors = [1, 2, 5] } : a)
            .Append(new TacticalArea(5, 3, 1, true, false, false, 0, 100, NORMAL, NO_INSTALLATION, 0, 0, 0, [0], [strong])).ToArray(),
            Countries = board.Countries.Append(new TacticalCountry(3, "ally", 1, DEFEAT_TYPE.LAND)).ToArray() };
        Check(!TacticalBreakoutCapture.Plan(withSupport, CancellationToken.None).Any(),
            "strong participating nearby allies disable the weak-force escape exception and prevent abandoning a superior front");
        foreach (int owner in new[] { 0, -1 })
        {
            var invalid = board with { Areas = board.Areas.Select(a => a.Id == 4
                ? a with { Owner = owner, Alliance = owner == 0 ? 1 : -1 } : a).ToArray() };
            Check(!TacticalBreakoutCapture.Plan(invalid, CancellationToken.None).Any(),
                $"capture breakout cannot become ordinary retreat into {(owner == 0 ? "own" : "unowned")} territory");
        }
        Check(!TacticalBreakoutCapture.Plan(board with { Areas = board.Areas.Select(a => a.Id == 2 ? a with { Enabled = false } : a).ToArray() }, CancellationToken.None).Any(),
            "breakout cannot cross a disabled route to fabricate a distant capture");
        var navy = Unit(4, 1000, 100, true);
        navy.Definition.combat.attack.range.minRange = navy.Definition.combat.attack.range.maxRange = 2000;
        var harmlessShip = board with { Areas = board.Areas.Select(a => a.Id == 1 ? a with { Sea = true, Units = [navy] } : a).ToArray() };
        var shipThreat = TacticalThreatAssessment.Against(new(harmlessShip, CancellationToken.None), 0);
        Check(shipThreat.Complete && shipThreat.Power == 0 && shipThreat.Damage == 0
            && !TacticalBreakoutCapture.Plan(harmlessShip, CancellationToken.None).Any(),
            "a nearby high-power navy that deals zero damage to the actual land unit cannot cause a phantom weakness or retreat");
        Check(TacticalOccupation.Assess(new(harmlessShip, CancellationToken.None), harmlessShip.Areas[0], harmlessShip.Areas[0], own).Attackers == 0,
            "ordinary occupation shares the actual-damage exclusion for harmless naval threats");
        var gunDef = TacticalDefinitions.Copy(own.Definition); gunDef.combat.counter.range.minRange = 1500;
        var gun = own with { Definition = gunDef, Hp = 60, MaxHp = 100 };
        var largeGun = gun with { Key = 9, Hp = 300, MaxHp = 300 };
        var gunStack = board with { Areas = board.Areas.Select(a => a.Id == 0
            ? a with { Units = [largeGun, gun with { Slot = 1 }, gun with { Key = 8, Slot = 2 }, gun with { Key = 10, Slot = 3 }] } : a).ToArray() };
        Check(!TacticalCoverGuard.Allows(gunStack, [new(AiAction.Move, 0, 2, largeGun.Key, 2)], CancellationToken.None),
            "a screen cannot leave any number of remaining low-absolute-HP non-counter guns unprotected");
        Check(TacticalCoverGuard.NeedsScreen(gun, board.Policy) && !TacticalCoverGuard.NeedsScreen(largeGun, board.Policy),
            "the protected role requires both no close counter and low current absolute HP");
        var boundaryGun = gun with { Key = 90, Hp = 120, MaxHp = 300 };
        Check(!TacticalCoverGuard.NeedsScreen(boundaryGun, board.Policy) && TacticalCoverGuard.Screen(boundaryGun, gun, board.Policy)
            && TacticalCoverGuard.NeedsScreen(boundaryGun with { Hp = 119 }, board.Policy),
            "the exact 120-current-HP boundary qualifies as cover and 119 HP still needs protection");
        var remainingGuns = gunStack.Areas[0].Units.Where(u => u.Key != largeGun.Key).ToArray();
        Check(remainingGuns.Sum(u => u.Hp) > 120 && remainingGuns.All(u => TacticalCoverGuard.NeedsScreen(u, board.Policy))
            && !remainingGuns.Any(u => TacticalCoverGuard.Screen(u, largeGun, board.Policy)),
            "multiple low-HP non-counter units never pool their HP into a fictional screen");
        Check(TacticalCoverGuard.Allows(gunStack, [new(AiAction.Move, 0, 2, gun.Key, 2)], CancellationToken.None),
            "a protected gun leaving is not mistaken for a departing screen");
        var secondScreen = gunStack with { Areas = gunStack.Areas.Select(a => a.Id == 0
            ? a with { Units = [largeGun, gun, gun with { Key = 8 }, own with { Key = 11, Hp = 1 }] } : a).ToArray() };
        Check(TacticalCoverGuard.Allows(secondScreen, [new(AiAction.Move, 0, 2, largeGun.Key, 2)], CancellationToken.None),
            "one surviving close-counter unit releases the earlier screen even among many protected guns");
        Check(TacticalCoverGuard.Screen(largeGun, gun, board.Policy),
            "high absolute current HP can supply physical cover without close counters");
        var depleted = largeGun with { Hp = 30 };
        Check(!TacticalCoverGuard.Screen(depleted, gun, board.Policy),
            "maximum HP cannot masquerade as remaining cover HP");
        var smallTarget = areas[1] with { Units = [enemy with { Hp = 10, MaxHp = 100, Value = 100 }] };
        var largeTarget = smallTarget with { Units = [smallTarget.Units[0] with { MaxHp = 300 }] };
        var kill = new CombatForecast(10, 0, 1, 0, false);
        double Score(TacticalArea target) => TacticalPreferences.HitValue(board.Policy, target, own, kill, default, 0, 0, false, false);
        Check(Score(largeTarget) > Score(smallTarget),
            "equally killable equally armed defenders give the higher maximum-HP target additional selection weight");
        var paired = board with { Areas = board.Areas.Select(a => a.Id == 0 ? a with { Units = [own, own with { Key = 10, Slot = 1 }] } : a).ToArray() };
        Check(TacticalBreakoutCapture.Plan(paired, CancellationToken.None).Any(p => p.Sequence.Commands.Count(c => c.Action == AiAction.Move) == 2),
            "a whole weak stack can capture together using sequential real capacity and movement checks");
        var counterUnit = Unit(40, 1000, 100);
        var factory = new TacticalCard(976400, 0, 0, -1, AiSpend.Construction, 20, 10,
            -1, 0, -1, 0, INDUSTRY, NO_INSTALLATION);
        var counterBoard = board with { Money = 100, Industry = 100,
            Policy = board.Policy with { CombatDepth = 3, LocalCounterPlanningNodes = 65536 },
            LocalProductionSites = new() { [0] = new([new(0, 0, factory,
                new([new(976401, counterUnit.Definition.id, 30, 10, 500, counterUnit)]),
                ProjectedCity: 0, ProjectedIndustry: 1)]) } };
        var counterPlan = TacticalBreakoutCapture.Plan(counterBoard, CancellationToken.None).Single();
        Check(counterPlan.Action == AiAction.Card && counterPlan.Sequence.Commands.First().Card == factory
            && counterPlan.Sequence.Commands.Any(c => c.Action == AiAction.Attack)
            && !counterPlan.Sequence.Commands.Any(c => c.Action == AiAction.Move && c.UnitKey == own.Key && c.Destination == 4),
            "affordable real build draft and useful counterattack replaces weak-force capture breakout");
        var counterAfter = TacticalProposalProjection.Apply(counterBoard, counterPlan, new(counterBoard, CancellationToken.None));
        Check(counterAfter != null && counterAfter.Money == 50 && counterAfter.Industry == 80
            && (counterAfter.Areas[1].Owner == board.Country || counterAfter.Areas[1].Units.Sum(u => u.Hp) < enemy.Hp)
            && counterBoard.Money == 100 && counterBoard.Areas[1].Units[0].Hp == enemy.Hp,
            "counter planning charges the complete package once and never mutates original units or treasury");
        foreach (var invalid in new[]
        {
            counterBoard with { Money = 40 },
            counterBoard with { Industry = 15 },
            counterBoard with { LocalProductionSites = new() { [0] = new([new(0, 0, factory,
                new([new(976401, counterUnit.Definition.id, 30, 10, 500, counterUnit with { Movement = 0 })]))]) } },
            counterBoard with { LocalProductionSites = new() { [0] = new([new(0, 0, factory,
                new([new(976401, counterUnit.Definition.id, 30, 10, 500, counterUnit with { Active = false })]))]) } }
        })
            Check(TacticalBreakoutCapture.Plan(invalid, CancellationToken.None).Any(p => p.Destination == 4),
                "incomplete funds or inactive newborn cannot freeze a necessary capture breakout");
        var direct = counterBoard with { LocalProductionSites = null, Cards = [new(976401, 0, 0, -1,
            AiSpend.Reinforcement, 30, 10, counterUnit.Definition.id, 500, -1, 0, NO_CONSTRUCTION,
            NO_INSTALLATION, Recruit: counterUnit)] };
        Check(TacticalBreakoutCapture.Plan(direct, CancellationToken.None).Any(p => p.Action == AiAction.Card
            && p.Sequence.Commands.Count(c => c.Card != null) == 1),
            "direct local recruitment can supply the counterattack without an unnecessary building");
        var packageRules = new TacticalRules(counterBoard, CancellationToken.None);
        var oneUse = counterBoard with { LocalProductionSites = new() { [0] = new([new(0, 0, factory,
            new([new(976401, counterUnit.Definition.id, 0, 0, 500, counterUnit, Repeatable: false)]))]) } };
        Check(TacticalLocalProduction.Packages(oneUse, new(), new HashSet<int> { 0 }, packageRules)
            .All(p => p.Recruits.Length == 1), "cooldown limited drafts never become hypothetical repeatable purchases");
        var full = counterBoard with { Areas = counterBoard.Areas.Select(a => a.Id == 0 ? a with
            { Units = Enumerable.Range(0, AREA_RENDER_ARMY_LIMIT).Select(i => own with { Key = 100 + i, Slot = i }).ToArray() } : a).ToArray() };
        Check(!TacticalLocalProduction.Packages(full, new(), new HashSet<int> { 0 }, new(full, CancellationToken.None)).Any(),
            "a currently full site cannot produce a fictional counterattack reserve");
        var unusableDefinition = TacticalDefinitions.Copy(counterUnit.Definition);
        unusableDefinition.combat.attack.range.minRange = unusableDefinition.combat.attack.range.maxRange = 60000;
        foreach (var useless in new[] { counterUnit with { Definition = unusableDefinition }, own with { Key = 300, Hp = 1 } })
        {
            var uselessBoard = counterBoard with { LocalProductionSites = new() { [0] = new([new(0, 0, factory,
                new([new(976401, useless.Definition.id, 30, 10, 500, useless)]))]) } };
            Check(TacticalBreakoutCapture.Plan(uselessBoard, CancellationToken.None).Any(p => p.Destination == 4),
                "a recruit that cannot hit or reverse the local disadvantage does not prevent capture breakout");
        }
        return checks;
    }
}
