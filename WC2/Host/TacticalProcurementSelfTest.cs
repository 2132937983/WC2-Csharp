using WC2.AI;

namespace WC2;

internal static class TacticalProcurementSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Tactical procurement: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int attack, int hp = 100, int movement = 3, bool projectile = false)
        {
            var definition = new ArmyDef { id = 70000 + checked((int)key), name = "procurement-" + key,
                hp = hp, movement = movement, minAttack = attack, maxAttack = attack };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definition.combat.attack.range.maxRange = 1000;
            definition.combat.counter.range.maxRange = 1000;
            if (projectile) definition.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
            return new(key, 0, definition, hp, hp, movement, false, 0, 0, 0, 0, 0, hp, 0, 0);
        }
        TacticalCard Recruit(int id, TacticalUnit unit, int money = 50) => new(id, 0, 0, -1,
            AiSpend.Reinforcement, money, 0, unit.Definition.id, unit.Hp + unit.Definition.maxAttack * 10,
            -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: unit);
        var guard = Unit(1, 5);
        var enemy = Unit(2, 4);
        var board = template with
        {
            Country = 0, Alliance = 1, Money = 1000, Industry = 1000, Cards = [],
            Areas = [new(0, 0, 1, true, false, false, 0, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [1], [guard]),
                new(1, 1, 2, true, false, false, 100, 0, LARGE_CITY, NO_INSTALLATION, 3, 2, 1, [0], [enemy], StrategicValue: 200)],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
            Policy = template.Policy with { Workers = 1, CombatDepth = 0, ExtinctionBonus = 0 }
        };
        var ranged = Recruit(701, Unit(3, 12, projectile: true));
        var close = Recruit(702, Unit(4, 8));
        var plain = new TacticalProcurement(board, [0, 0], CancellationToken.None);
        Check(plain.RecruitValue(ranged) > plain.RecruitValue(close),
            "siege recruitment favors the candidate's actual effective fire rather than a fixed army class");
        var radar = board with { Areas = [board.Areas[0], board.Areas[1] with { Installation = RADAR }] };
        var radarProcurement = new TacticalProcurement(radar, [0, 0], CancellationToken.None);
        Check(radarProcurement.RecruitValue(ranged) < radarProcurement.RecruitValue(close),
            "radar damage rules can reverse recruitment preference from projectile to close fire");
        foreach (int depth in new[] { 0, 3 })
        {
            var actual = radar with { Cards = [ranged, close], Policy = radar.Policy with { CombatDepth = depth } };
            Check(TacticalPlanner.Plan(actual, new(), CancellationToken.None).Proposals.First().Card == close,
                $"combat depth {depth}: task-aware matchup value reaches actual recruitment selection");
        }
        var strong = Recruit(703, Unit(5, 14, hp: 180));
        Check(plain.RecruitValue(strong) > plain.RecruitValue(close),
            "a stronger high-HP high-output recruit receives siege capability value");
        var harvestDefinition = TacticalDefinitions.Copy(close.Recruit.Definition);
        harvestDefinition.combat.movementRestoreAfterKill = 1;
        var harvestRecruit = close with { Id = 708, ArmyId = 83001,
            Recruit = close.Recruit with { Definition = harvestDefinition } };
        var harvestBoard = board with { PostAttackPlanning = true, Cards = [close, harvestRecruit],
            Areas = [board.Areas[0] with { Neighbors = [1, 2] },
                board.Areas[1] with { Units = Enumerable.Range(0, 4).Select(i => enemy with { Key = 800 + i, Slot = i }).ToArray() },
                board.Areas[1] with { Id = 2, Units = [enemy with { Key = 804 }], StrategicValue = 0 }] };
        var harvestDemand = new TacticalProcurement(harvestBoard, [0, 0], CancellationToken.None);
        Check(harvestDemand.Mission(harvestBoard.Areas[0]).Harvest > 0
            && harvestDemand.RecruitValue(harvestRecruit) > harvestDemand.RecruitValue(close),
            "v3 prioritizes acquiring a capable harvest unit when its local combat formation lacks one");
        Check(TacticalPlanner.Plan(harvestBoard, new(), CancellationToken.None).Proposals.First().Card == harvestRecruit,
            "a missing local harvest role affects the actual recruitment choice");
        var supportedHarvest = harvestBoard with { Areas = harvestBoard.Areas.Select(a => a.Id == 0
            ? a with { Units = [a.Units[0], harvestRecruit.Recruit with { Key = 712, Slot = 1 }] } : a).ToArray() };
        Check(new TacticalProcurement(supportedHarvest, [0, 0], CancellationToken.None)
            .Mission(supportedHarvest.Areas[0]).Harvest == 0,
            "an existing local harvester that can participate removes the missing-role premium");
        var spentHarvest = supportedHarvest with { Areas = supportedHarvest.Areas.Select(a => a.Id == 0
            ? a with { Units = a.Units.Select(u => u.Key == 712 ? u with { Movement = 0, Active = false } : u).ToArray() } : a).ToArray() };
        Check(new TacticalProcurement(spentHarvest, [0, 0], CancellationToken.None)
            .Mission(spentHarvest.Areas[0]).Harvest == 0,
            "an exhausted harvester is still part of the formation for next-turn role planning");
        Check(new TacticalProcurement(board, [0, 0], CancellationToken.None).Mission(board.Areas[0]).Harvest == 0,
            "the new missing-harvester policy does not change v2 recruitment scoring");
        var slowDefinition = TacticalDefinitions.Copy(harvestRecruit.Recruit.Definition);
        slowDefinition.movement = 1;
        var wideHarvest = harvestRecruit with { Recruit = harvestRecruit.Recruit with { Definition = slowDefinition, Movement = 1 } };
        var slowPlainDefinition = TacticalDefinitions.Copy(slowDefinition); slowPlainDefinition.combat.movementRestoreAfterKill = 0;
        var widePlain = close with { Recruit = wideHarvest.Recruit with { Definition = slowPlainDefinition } };
        var wideAreas = Enumerable.Range(0, 6).Select(id => board.Areas[0] with {
            Id = id, Owner = id == 5 ? 1 : 0, Alliance = id == 5 ? 2 : 1, X = id * 100,
            Neighbors = new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 6).ToArray(),
            Units = id == 0 ? [guard] : id == 5 ? Enumerable.Range(0, 5).Select(i => enemy with { Key = 970 + i, Slot = i }).ToArray() : []
        }).ToArray();
        var wideBoard = board with { Areas = wideAreas, PostAttackPlanning = true, PersistentPlanning = true,
            Cards = [widePlain, wideHarvest], Policy = board.Policy with { RecruitHarvestRadius = 5 } };
        var wideProcurement = new TacticalProcurement(wideBoard, new double[6], CancellationToken.None);
        Check(wideProcurement.Capability(wideAreas[0], wideHarvest.Recruit).Output == 0
            && wideProcurement.Mission(wideAreas[0]).Harvest == 1
            && wideProcurement.RecruitValue(wideHarvest) > wideProcurement.RecruitValue(widePlain),
            "a five-ring enemy formation requests a future harvester even when the slow new unit cannot fire this turn");
        Check(TacticalPlanner.Plan(wideBoard, new(), CancellationToken.None).Proposals.First().Card == wideHarvest,
            "wide-area harvester demand reaches the actual rear recruitment choice");
        Check(new TacticalProcurement(wideBoard with { Policy = wideBoard.Policy with { RecruitHarvestRadius = 2 } },
            new double[6], CancellationToken.None).Mission(wideAreas[0]).Harvest == 0,
            "the wider harvest neighborhood is configurable rather than an unchangeable global scan");
        var suppliedWide = wideBoard with { Areas = wideAreas.Select(a => a.Id == 3 ? a with {
            Units = [wideHarvest.Recruit with { Key = 980, Active = false, Movement = 0 }] } : a).ToArray() };
        Check(new TacticalProcurement(suppliedWide, new double[6], CancellationToken.None).Mission(suppliedWide.Areas[0]).Harvest == 0,
            "an exhausted harvester in the wider region covers future demand instead of causing duplicate purchases");
        var seaGap = wideBoard with { Areas = wideAreas.Select(a => a.Id == 1 ? a with { Sea = true } : a).ToArray() };
        Check(new TacticalProcurement(seaGap, new double[6], CancellationToken.None).Mission(seaGap.Areas[0]).Harvest == 0,
            "regional ground-harvest demand cannot count an enemy army beyond an intervening sea as a land front");
        var alliedBlock = wideBoard with { Areas = wideAreas.Select(a => a.Id == 2 ? a with { Owner = 2 } : a).ToArray() };
        var blockedProcurement = new TacticalProcurement(alliedBlock, new double[6], CancellationToken.None);
        Check(Math.Abs(blockedProcurement.RecruitValue(wideHarvest) - blockedProcurement.RecruitValue(widePlain)) < .000001,
            "a regional harvesting bonus still requires a legal future attack approach and cannot walk through forbidden allied land");
        double Probability(int enemies, int present, AiPolicy policy = null) =>
            TacticalProcurement.HarvestProbability(enemies, present, policy ?? harvestBoard.Policy);
        Check(Probability(0, 0) == 0 && Probability(5, 0) == 1 && Probability(11, 1) == 1
            && Probability(18, 2) == 1 && Probability(26, 3) == 1,
            "harvest role guarantees use cumulative enemy-unit thresholds 5,11,18,26 rather than enemy stack count");
        Check(Probability(5, 1) == 0 && Probability(11, 2) == 0 && Probability(18, 3) == 0
            && Math.Abs(Probability(8, 1) - .5) < .000001 && Math.Abs(Probability(2, 0) - .4) < .000001,
            "between harvest thresholds the next role has linear probability and existing roles cover earlier quotas");
        Check(Probability(14, 1, harvestBoard.Policy with
            { RecruitHarvestEnemiesPerUnit = 6, RecruitHarvestEnemyIncrement = 2 }) == 1
            && Probability(10, 1, harvestBoard.Policy with { RecruitHarvestEnemyIncrement = 0 }) == 1,
            "both the first enemy group and successive group increment are configurable, including a constant ratio");
        double[] harvestSamples = Enumerable.Range(0, 10000)
            .Select(turn => TacticalProcurement.HarvestRoll(0, turn, 1)).ToArray();
        Check(harvestSamples.All(p => p >= 0 && p < 1)
            && Math.Abs(harvestSamples.Count(p => p < .5) / 10000d - .5) < .02,
            "stable harvest rolls approximate the requested probability across turns");
        Check(TacticalProcurement.HarvestRoll(0, 10, 1) == TacticalProcurement.HarvestRoll(0, 10, 1)
            && TacticalProcurement.HarvestRoll(0, 10, 1) != TacticalProcurement.HarvestRoll(0, 10, 2),
            "harvest rolls are reproducible without consuming gameplay RNG and independent between role ordinals");
        var elevenEnemies = harvestBoard with { Areas = harvestBoard.Areas.Concat([
            board.Areas[1] with { Id = 3, Units = Enumerable.Range(0, 4).Select(i => enemy with { Key = 820 + i }).ToArray() },
            board.Areas[1] with { Id = 4, Units = Enumerable.Range(0, 2).Select(i => enemy with { Key = 824 + i }).ToArray() }])
            .Select(a => a.Id == 0 ? a with { Neighbors = [1, 2, 3, 4],
                Units = [guard, harvestRecruit.Recruit with { Key = 830, Slot = 1, Movement = 0, Active = false }] } : a).ToArray() };
        Check(new TacticalProcurement(elevenEnemies, new double[5], CancellationToken.None)
            .Mission(elevenEnemies.Areas[0]).Harvest == 1,
            "eleven actual enemy units still request the second harvester when the first exists but has spent its AP");
        var twoHarvesters = elevenEnemies with { Areas = elevenEnemies.Areas.Select(a => a.Id == 0
            ? a with { Units = a.Units.Append(harvestRecruit.Recruit with { Key = 831, Slot = 2 }).ToArray() } : a).ToArray() };
        Check(new TacticalProcurement(twoHarvesters, new double[5], CancellationToken.None)
            .Mission(twoHarvesters.Areas[0]).Harvest == 0,
            "two effective harvesters satisfy eleven enemies and remove the role-acquisition premium");
        var eightEnemies = elevenEnemies with { Areas = elevenEnemies.Areas.Select(a => a.Id == 3
            ? a with { Units = a.Units.Take(3).ToArray() } : a.Id == 4 ? a with { Units = [] } : a).ToArray() };
        double expectedHarvest = TacticalProcurement.HarvestRoll(eightEnemies.Country, eightEnemies.Turn, 1) < .5 ? 1 : 0;
        Check(new TacticalProcurement(eightEnemies, new double[5], CancellationToken.None)
            .Mission(eightEnemies.Areas[0]).Harvest == expectedHarvest
            && new TacticalProcurement(eightEnemies with { Revision = eightEnemies.Revision + 50 },
                new double[5], CancellationToken.None).Mission(eightEnemies.Areas[0]).Harvest == expectedHarvest,
            "eight enemies sample the second role at fifty percent and action revisions cannot reroll recruitment demand");
        var build = new TacticalCard(706, 0, 0, -1, AiSpend.Construction, 10, 0, -1, 0, -1, 0,
            INDUSTRY, NO_INSTALLATION, RecruitmentOptions: new([
                new(ranged.Id, ranged.ArmyId, ranged.Money, ranged.Industry, ranged.Power, ranged.Recruit),
                new(close.Id, close.ArmyId, close.Money, close.Industry, close.Power, close.Recruit)]));
        var harvestUpgrade = build with { RecruitmentOptions = null };
        var harvestOptions = new TacticalFootholdOptions([new(0, 0, harvestUpgrade,
            new([new(harvestRecruit.Id, harvestRecruit.ArmyId, harvestRecruit.Money, harvestRecruit.Industry,
                harvestRecruit.Power, harvestRecruit.Recruit)]), ProjectedIndustry: 2)]);
        var factoryBoard = harvestBoard with { PersistentPlanning = true, Cards = [],
            Areas = harvestBoard.Areas.Append(board.Areas[0] with { Id = 3, Neighbors = [0], Units = [] })
                .Select(a => a.Id == 0 ? a with { Neighbors = [1, 2, 3], Units = Enumerable.Range(0, 4)
                    .Select(i => guard with { Key = 900 + i, Slot = i, Active = true, Movement = 3 }).ToArray() } : a).ToArray(),
            HarvestPreparations = [new(0, 900, harvestOptions)], GarrisonReserved = [901] };
        var prepared = TacticalHarvestPreparationPlanner.Plan(factoryBoard, new double[4], new(), CancellationToken.None).First();
        Check(prepared.Sequence.Commands[0].Action == AiAction.Move && prepared.Sequence.Commands[0].Destination == 3
            && prepared.Sequence.Commands[1].Card == harvestUpgrade && prepared.Sequence.Commands[2].Card.ArmyId == harvestRecruit.ArmyId,
            "missing regional harvesters can free a full factory slot upgrade and recruit in one priced sequence");
        Check(!TacticalHarvestPreparationPlanner.Plan(factoryBoard with { Money = 0 }, new double[4], new(), CancellationToken.None).Any(),
            "an unaffordable harvesting replacement never triggers a stand-alone vacancy move");
        Check(!TacticalHarvestPreparationPlanner.Plan(factoryBoard with { GarrisonReserved = [900] }, new double[4], new(), CancellationToken.None).Any(),
            "harvester production cannot displace a unit reserved for garrison duty");
        var upgradeOnly = factoryBoard with { Areas = factoryBoard.Areas.Select(a => a.Id == 0
            ? a with { Units = [guard] } : a).ToArray(), HarvestPreparations = [new(0, -1, harvestOptions)] };
        Check(TacticalHarvestPreparationPlanner.Plan(upgradeOnly, new double[4], new(), CancellationToken.None)
            .Any(p => p.Sequence.Commands.Count == 2 && p.Sequence.Commands[0].Card == harvestUpgrade),
            "a factory with free capacity upgrades directly without inventing an unnecessary relocation");
        var weak = Recruit(707, Unit(11, 1));
        var buildPlan = TacticalPlanner.Plan(radar with { Cards = [build, weak] }, new(), CancellationToken.None);
        Check(buildPlan.Proposals.Any(p => p.Card == build && p.Sequence.Commands[1].Card.ArmyId == close.ArmyId),
            "frontline construction and recruitment choose the actual matchup even when a weaker recruit is already legal");
        Check(!TacticalPlanner.Plan(radar with { Cards = [build, close] }, new(), CancellationToken.None)
            .Proposals.Any(p => p.Card == build),
            "frontline construction is skipped when an equally useful recruit is already available without it");

        var expansion = board with { Areas = [board.Areas[0] with { Units = [], Neighbors = [1] },
            board.Areas[1] with { Units = [], Neighbors = [0, 2], StrategicValue = 0 },
            board.Areas[1] with { Id = 2, Units = [], Neighbors = [1], StrategicValue = 0 }] };
        var fast = Recruit(704, Unit(6, 3, movement: 3));
        var slow = Recruit(705, Unit(7, 3, movement: 1));
        var open = new TacticalProcurement(expansion, [0, 0, 0], CancellationToken.None);
        Check(open.Mission(expansion.Areas[0]).Expansion > 0 && open.RecruitValue(fast) > open.RecruitValue(slow),
            "open land favors movement and actual reachable occupations over a slower equivalent recruit");
        Check(open.RecruitValue(fast with { Money = 20 }) > open.RecruitValue(fast with { Money = 300 }),
            "expansion capability accounts for acquisition efficiency without a card-name preference");
        var defensive = new TacticalProcurement(board, [100, 0], CancellationToken.None);
        var attack = new TacticalImprovement([guard with { AttackBonus = 1 }]);
        var defence = new TacticalImprovement([guard with { Defence = 1 }]);
        Check(defensive.ImprovementValue(board.Areas[0], defence) > defensive.ImprovementValue(board.Areas[0], attack),
            "a threatened defence prioritizes actual incoming and counter damage reduction over an equal attack bonus");
        Check(plain.ImprovementValue(board.Areas[0], attack) > 0 && plain.ImprovementValue(board.Areas[0], defence) > 0,
            "siege preparation values both extra output and preservation of the assault unit");
        var peaceful = expansion with { Areas = expansion.Areas.Select(a => a.Id == 0 ? a with { Units = [guard] } : a).ToArray() };
        var quiet = new TacticalProcurement(peaceful, [0, 0, 0], CancellationToken.None);
        Check(quiet.ImprovementValue(peaceful.Areas[0], attack) < plain.ImprovementValue(board.Areas[0], attack)
            && quiet.ImprovementValue(peaceful.Areas[0], defence) < defensive.ImprovementValue(board.Areas[0], defence),
            "quiet expansion delays combat tactics instead of assigning every buff a generic unit-value bonus");
        var hurt = board with { Areas = [board.Areas[0] with { Units = [guard with { Hp = 20 },
            guard with { Key = 8, Slot = 1, Hp = 40 }] }, board.Areas[1]] };
        var heal = new TacticalProcurement(hurt, [100, 0], CancellationToken.None);
        var first = hurt.Areas[0].Units[0] with { Hp = 100 };
        var second = hurt.Areas[0].Units[1] with { Hp = 100 };
        double groupValue = heal.ImprovementValue(hurt.Areas[0], new([first, second]));
        Check(Math.Abs(groupValue - heal.ImprovementValue(hurt.Areas[0], new([first]))
            - heal.ImprovementValue(hurt.Areas[0], new([second]))) < .000001,
            "group supply values every healed unit rather than only the stack leader");
        Check(heal.ImprovementValue(hurt.Areas[0], new([first with { Level = 3, MaxHp = 120,
            Hp = 120, AttackBonus = 1, Defence = 1 }])) > 0,
            "level or commander acquisition can be evaluated from resolved HP attack and defence changes");
        Check(plain.ImprovementValue(board.Areas[0], new([guard])) == 0,
            "an acquisition with no actual capability change has no invented enhancement reward");
        // Keep printed stats identical: only the kill-movement trait differs.
        var harvestGuard = guard with { Definition = TacticalDefinitions.Copy(guard.Definition) };
        harvestGuard.Definition.combat.movementRestoreAfterKill = 1;
        var buffBoard = board with { PostAttackPlanning = true,
            Areas = [board.Areas[0] with { Units = [guard, harvestGuard with { Key = 901, Slot = 1 }] }, board.Areas[1]] };
        harvestGuard = buffBoard.Areas[0].Units[1];
        var buffs = new TacticalProcurement(buffBoard, [100, 0], CancellationToken.None);
        double Improve(TacticalUnit after) =>
            buffs.ImprovementValue(buffBoard.Areas[0], new([after]));
        Check(Improve(harvestGuard with { AttackBonus = 1 })
            > Improve(guard with { AttackBonus = 1 }),
            "v3 prioritizes real attack-tactic gains on a fighting harvester");
        Check(Improve(harvestGuard with { Defence = 1 })
            > Improve(guard with { Defence = 1 }),
            "v3 prioritizes real defence-tactic gains on a fighting harvester");
        Check(Improve(harvestGuard with { Level = 1, MaxHp = 120, Hp = 120 })
            > Improve(guard with { Level = 1, MaxHp = 120, Hp = 120 }),
            "ace promotion prioritizes the harvester's real HP and durability gains even without an attack bonus");
        Check(Improve(harvestGuard) == 0,
            "harvester priority never rewards an enhancement without actual gains");
        foreach (var kind in new[] { "attack", "defence", "promotion" })
        {
            TacticalUnit Improved(TacticalUnit unit) => kind switch
            {
                "attack" => unit with { AttackBonus = 1 },
                "defence" => unit with { Defence = 1 },
                _ => unit with { Level = 1, MaxHp = 120, Hp = 120 }
            };
            TacticalCard Enhancement(TacticalUnit unit) => new(9000, 0, unit.Slot, unit.Key,
                AiSpend.Enhancement, 0, 0, -1, 0, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION,
                Improvement: new([Improved(unit)]));
            var choices = new[] { Enhancement(guard), Enhancement(harvestGuard) };
            var chosen = TacticalPlanner.Plan(buffBoard with { Cards = choices }, new(), CancellationToken.None)
                .Proposals.First(p => p.Card?.Category == AiSpend.Enhancement);
            Check(chosen.Card.UnitKey == harvestGuard.Key,
                $"actual v3 {kind} enhancement selection prefers the equally capable harvester");
        }
        var oldBuffs = new TacticalProcurement(buffBoard with { PostAttackPlanning = false }, [100, 0], CancellationToken.None);
        Check(Math.Abs(oldBuffs.ImprovementValue(buffBoard.Areas[0], new([harvestGuard with { AttackBonus = 1 }]))
            - oldBuffs.ImprovementValue(buffBoard.Areas[0], new([guard with { AttackBonus = 1 }]))) < .000001,
            "v2 enhancement scoring remains unchanged by harvester priority");
        var quietBuffBoard = peaceful with { PostAttackPlanning = true,
            Areas = peaceful.Areas.Select(a => a.Id == 0 ? a with { Units = [guard, harvestGuard] } : a).ToArray() };
        var quietBuffs = new TacticalProcurement(quietBuffBoard, new double[3], CancellationToken.None);
        Check(Math.Abs(quietBuffs.ImprovementValue(quietBuffBoard.Areas[0], new([harvestGuard with { Defence = 1 }]))
            - quietBuffs.ImprovementValue(quietBuffBoard.Areas[0], new([guard with { Defence = 1 }]))) < .000001,
            "quiet rear harvesters do not monopolize enhancement purchases");
        Check(ReferenceEquals(plain.Mission(board.Areas[0]), plain.Mission(board.Areas[0])),
            "local task assessment is shared across recruitment and improvement alternatives");

        var island = expansion with { Areas = [expansion.Areas[0] with { Units = [guard] },
            expansion.Areas[1] with { Owner = 0, Alliance = 1, Sea = true }, expansion.Areas[2]] };
        var drop = fast with { Area = 2, Deployment = new(true), Money = 20 };
        double islandValue = new TacticalAirbornePlanner(island, [0, 0, 0], CancellationToken.None).Value(drop);
        Check(islandValue > 0 && new TacticalAirbornePlanner(peaceful, [0, 0, 0], CancellationToken.None).Value(drop) == 0,
            "airborne access has value across sea but does not replace a nearby ordinary land occupation");
        var contestedIsland = island with { Areas = island.Areas.Concat([board.Areas[1] with { Id = 3, Neighbors = [2],
            Units = [Unit(10, 8)] }]).Select(a => a.Id == 2 ? a with { Neighbors = [1, 3] } : a).ToArray() };
        Check(new TacticalAirbornePlanner(contestedIsland, [0, 0, 0, 0], CancellationToken.None).Value(drop) == 0
            && new TacticalAirbornePlanner(contestedIsland, [0, 0, 0, 0], CancellationToken.None)
                .Value(drop with { Recruit = strong.Recruit }) > 0,
            "remote deployment values the bound unit's real capabilities rather than assuming airborne always means infantry");
        Check(new TacticalAirbornePlanner(island, [0, 0, 0], CancellationToken.None)
            .Value(drop with { Area = 1 }) == 0,
            "a remote land deployment never chooses a sea tile");
        var fatal = island with { Areas = island.Areas.Concat([board.Areas[1] with { Id = 3, Neighbors = [2],
            Units = [Unit(9, 80)] }]).Select(a => a.Id == 2 ? a with { Neighbors = [1, 3] } : a).ToArray() };
        Check(new TacticalAirbornePlanner(fatal, [0, 0, 0, 1000], CancellationToken.None).Value(drop) == 0,
            "a weak airborne payload does not suicide into an overwhelming landing threat");
        var qualityPolicy = new AiPolicy();
        var role = new TacticalMission(0, 0, 0, 0, new HashSet<int>(), [], Harvest: 1);
        var cheapHarvester = Recruit(99001, Unit(41, 6, hp: 100), money: 20);
        cheapHarvester.Recruit.Definition.combat.movementRestoreAfterKill = 1;
        var toughHarvester = Recruit(99002, Unit(42, 6, hp: 300), money: 100);
        toughHarvester.Recruit.Definition.combat.movementRestoreAfterKill = 1;
        var weakAbility = new TacticalCapability(100, 0, 0, 100, 0, 0);
        var toughAbility = weakAbility with { Durability = 300 };
        double Net(TacticalCard card, TacticalCapability ability, double enemyPower) =>
            TacticalPreferences.RecruitValue(qualityPolicy, card, role with { HarvestEnemyPower = enemyPower }, ability, ability, 0)
                - (card.Money + card.Industry * 2) * qualityPolicy.CostWeight;
        Check(Net(cheapHarvester, weakAbility, 5) > Net(toughHarvester, toughAbility, 5)
            && Net(toughHarvester, toughAbility, 200) > Net(cheapHarvester, weakAbility, 200),
            "weak opposition favors economical harvesters while strong opposition can justify paying for real HP and durability");
        var higherOutput = weakAbility with { Output = 140 };
        double AttackGap(double power) => Net(cheapHarvester, higherOutput, power) - Net(cheapHarvester, weakAbility, power);
        Check(AttackGap(200) > AttackGap(5), "effective attack gains weigh more for harvest recruitment against stronger enemies");
        var normalDefinition = TacticalDefinitions.Copy(cheapHarvester.Recruit.Definition);
        normalDefinition.combat.movementRestoreAfterKill = 0;
        var normalRecruit = cheapHarvester with { Recruit = cheapHarvester.Recruit with { Definition = normalDefinition } };
        Check(Net(normalRecruit, weakAbility, 5) == Net(normalRecruit, weakAbility, 200),
            "harvester quality demand neither creates a harvest role for ordinary troops nor changes the shared purchase price");
        return checks;
    }
}
