using WC2.AI;

namespace WC2;

/// <summary>Small deterministic combat puzzles, independent of rendering and live RNG.</summary>
internal static class TacticalCombatSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Tactical combat: " + message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int attack, int hp = 100, int movement = 3, bool refund = false,
            bool counter = true, double value = 100, int bonus = 0, int cards = 0)
        {
            var definition = new ArmyDef
            {
                id = 10000 + checked((int)key), name = "combat-test-" + key, hp = 100,
                movement = movement, minAttack = attack, maxAttack = attack
            };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definition.combat.attack.range.maxRange = 1000;
            definition.combat.counter.range.minRange = (ushort)(counter ? 0 : 1000);
            definition.combat.counter.range.maxRange = (ushort)(counter ? 1000 : 0);
            definition.combat.movementRestoreAfterKill = refund ? 1 : 0;
            return new(key, 0, definition, hp, 100, movement, true, cards, 0, bonus, 0, 0, value, 0, 0);
        }
        TacticalSnapshot Board(int[][] links, int[] owners, params TacticalUnit[][] units)
        {
            var areas = links.Select((neighbors, id) => new TacticalArea(id, owners[id], owners[id] + 1,
                true, false, false, id * 100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, neighbors,
                units[id].Select((u, slot) => u with { Slot = slot }).ToArray())).ToArray();
            return template with
            {
                Country = 0, Alliance = 1, Areas = areas, Cards = [], Money = 1000, Industry = 1000,
                Countries = [new(0, "own", 1, DEFEAT_TYPE.CORE), new(1, "enemy", 2, DEFEAT_TYPE.CORE)],
                Policy = template.Policy with
                {
                    ExtinctionBonus = 0, Workers = 1, CombatDepth = 3, CombatBeamWidth = 4,
                    CombatBranches = 8, CombatPlanningNodes = 65536
                }
            };
        }
        TacticalProposal Best(TacticalSnapshot board, params int[] own) =>
            TacticalCombatPlanner.Plan(board, own, new double[board.Areas.Length], new AiBudgetState(),
                board.Policy.CombatPlanningNodes, CancellationToken.None)
                .OrderByDescending(p => p.Score).FirstOrDefault();

        var lowCounter = Board([[1, 2], [0], [0]], [0, 1, 1],
            [Unit(0, 3)], [Unit(1, 1)], [Unit(2, 6)]);
        Check(Best(lowCounter, 0)?.Target == 1,
            "equal-value fire favors the enemy with lower retaliation");

        // Gun hits for 30 without retaliation; the harvester hits for 50. Alone
        // neither kills the 80 HP screen, but gun -> harvester can open a chain.
        var support = Unit(0, 6, movement: 1);
        support.Definition.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        var harvester = Unit(1, 10, movement: 1, refund: true);
        var weakScreen = Unit(2, 1, hp: 80, counter: false);
        var reserve = Unit(3, 1, hp: 30, counter: false);
        var preparation = Board([[2, 3], [2, 3], [0, 1], [0, 1]], [0, 0, 1, 0],
            [support], [harvester], [weakScreen, reserve], []);
        var prepare = Best(preparation, 0, 1);
        Check(prepare?.Source == 0 && prepare.Target == 2 && prepare.Reason.Contains("harvests"),
            "support fire opens a kill for the one-point harvester before it spends its action");

        var screen = Unit(1, 1, hp: 20, counter: false);
        var valuable = Unit(2, 8, counter: false, value: 400);
        var stacked = Board([[1], [0]], [0, 1], [Unit(0, 8)], [screen, valuable]);
        var stackPlan = Best(stacked, 0);
        Check(stackPlan != null && stackPlan.Reason.Contains("3 hits"),
            "clearing the front unit exposes the next stack member for later fire");
        Check(stacked.Areas[1].Units.Length == 2 && stacked.Areas[1].Units[0].Hp == 20
            && stacked.Areas[0].Units[0].Movement == 3,
            "hypothetical stack deaths and action costs do not mutate the original board");
        var harvestStack = Board([[1], [0]], [0, 1], [Unit(0, 8, movement: 1, refund: true)],
            [Unit(1, 1, hp: 20, counter: false), Unit(2, 1, hp: 20, counter: false)]);
        Check(Best(harvestStack, 0)?.Reason.Contains("2 harvests") == true,
            "kill refund preserves a harvester's next hit against a surviving stack");
        Check(new[] { 2, 3 }.All(movement =>
        {
            var ready = (TacticalArea[])harvestStack.Areas.Clone();
            ready[0] = ready[0] with { Units = [Unit(0, 8, movement: movement, refund: true)] };
            return Best(harvestStack with { Areas = ready }, 0)?.Reason.Contains("2 harvests") == true;
        }), "harvest planning includes units with multiple action points, not just one-point finishers");
        var trenches = (TacticalArea[])harvestStack.Areas.Clone();
        trenches[1] = trenches[1] with { Installation = ENTRENCHMENT };
        Check(Best(harvestStack with { Areas = trenches }, 0)?.Reason.Contains("1 hits") == true,
            "trench exhaustion overrides a predicted kill refund");
        var advance = Board([[1], [0, 2], [1]], [0, 1, 1],
            [Unit(0, 8, movement: 1, refund: true)], [Unit(1, 1, hp: 20, counter: false)],
            [Unit(2, 1, hp: 20, counter: false)]);
        Check(Best(advance, 0)?.Reason.Contains("1 hits") == true,
            "occupying a cleared tile spends the refund instead of inventing another attack");

        var focus = Board([[1, 2], [0], [0]], [0, 1, 1],
            [Unit(0, 6)], [Unit(1, 1, value: 40, counter: false)], [Unit(2, 5, value: 400, counter: false)]);
        Check(Best(focus, 0)?.Target == 2, "favorable trades can focus a high-value enemy instead of its cheap wing");
        var riskyAreas = (TacticalArea[])focus.Areas.Clone();
        riskyAreas[2] = riskyAreas[2] with { Units = [Unit(2, 40, value: 400)] };
        Check(Best(focus with { Areas = riskyAreas }, 0)?.Target == 1,
            "high-value focus is rejected when retaliation destroys the attacker");

        var commander = Unit(0, 3, bonus: 5, cards: 1 << (int)COMMANDER);
        var mobile = Board([[1], [0, 2], [1]], [0, 0, 1], [commander], [], [Unit(2, 2)]);
        Check(Best(mobile, 0, 1)?.Action == AiAction.Move,
            "a strong commander may maneuver to a firing position rather than remain a static guard");
        var pressure = new double[] { 0, 70, 0 };
        var field = TacticalReinforcement.Build(mobile, pressure, CancellationToken.None);
        Check(TacticalReinforcement.Gain(mobile.Areas[0], mobile.Areas[1], commander, field, pressure) > 0,
            "commander combat strength participates in reinforcement demand");

        var recruitBoard = Board([[1], [0]], [0, 1], [], [Unit(1, 1, hp: 20, counter: false)]);
        var recruit = Unit(-1, 5);
        var recruitCard = new TacticalCard(999, 0, 0, -1, AiSpend.Reinforcement,
            10, 0, recruit.Definition.id, 150, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, recruit);
        recruitBoard = recruitBoard with { Cards = [recruitCard] };
        var purchase = Best(recruitBoard, 0);
        Check(purchase?.Action == AiAction.Card && purchase.Card == recruitCard
            && purchase.Reason.StartsWith("recruit for combat"),
            "a freshly recruited unit's same-turn attack is included in the purchase comparison");
        Check(recruitBoard.Areas[0].Units.Length == 0 && recruitBoard.Money == 1000,
            "virtual recruitment creates no live unit and spends no real resources");
        Check(Best(recruitBoard with { Policy = recruitBoard.Policy with { ReinforcementShare = 0 } }, 0) == null,
            "tactical recruitment respects disabled spending categories");
        Check(Best(recruitBoard with { Money = 0 }, 0) == null,
            "combat output never authorizes an unaffordable purchase");
        var blockedRecruit = recruit with { Movement = 0, Active = false };
        var dormant = recruitBoard with { Cards = [recruitCard with { Recruit = blockedRecruit }] };
        Check(Best(dormant, 0) == null,
            "a unit unable to act this turn receives no imaginary immediate combat value");
        var draftSupport = preparation with
        {
            Areas = preparation.Areas.Select(a => a.Id == 0 ? a with { Units = [] } : a).ToArray(),
            Cards = [recruitCard with { Recruit = support, ArmyId = support.Definition.id }]
        };
        Check(Best(draftSupport, 0, 1)?.Action == AiAction.Card,
            "recruiting support is valued for opening an existing harvester's same-turn kill chain");

        var fortActor = Unit(0, 3);
        fortActor.Definition.combat.traits |= ARMY_COMBAT_TRAIT_RECV_FORT_SECOND_COUNTER;
        var fortified = Board([[1], [0]], [0, 1], [fortActor], [Unit(1, 4)]);
        var fortAreas = (TacticalArea[])fortified.Areas.Clone();
        fortAreas[1] = fortAreas[1] with { Installation = FORT };
        fortified = fortified with { Areas = fortAreas };
        var fortRules = new TacticalRules(fortified, CancellationToken.None);
        var fortForecast = fortRules.Forecast(fortified.Areas[0], fortified.Areas[1], fortActor, fortified.Areas[1].Units[0]);
        Check(fortForecast.Counter == 40 && fortForecast.Damage == 10,
            "fort extra retaliation adds a second counter packet without another attacker hit");
        var surround = Board([[3], [2, 3], [1], [0, 1]], [0, 1, 0, 0],
            [Unit(0, 4)], [Unit(1, 6)], [Unit(2, 2)], []);
        Check(TacticalEncirclement.MoveValue(surround, surround.Areas[0], surround.Areas[3], surround.Areas[0].Units[0]) > 20,
            "occupying the missing flank receives proactive encirclement value");
        Check(TacticalEncirclement.MoveValue(surround, surround.Areas[2], surround.Areas[3], surround.Areas[2].Units[0]) <= 0,
            "moving an existing ring unit to another flank does not invent an encirclement");
        var closed = (TacticalArea[])surround.Areas.Clone();
        closed[0] = closed[0] with { Units = [] };
        closed[3] = closed[3] with { Units = surround.Areas[0].Units };
        TacticalEncirclement.Refresh(closed, 0, 3);
        Check(closed[1].Units[0].AttackBonus == surround.Areas[1].Units[0].AttackBonus - 1
            && closed[1].Units[0].Morale == (int)MORALE_UPSET,
            "shared encirclement rule changes virtual enemy morale and follow-up counter strength");

        Check(Best(preparation with { Policy = preparation.Policy with { CombatDepth = 0 } }, 0, 1) == null,
            "XML depth zero disables the fine combat layer");
        var limited = preparation with { Policy = preparation.Policy with { CombatPlanningNodes = 128 } };
        Check(Equals(Best(limited, 0, 1), Best(limited, 0, 1)),
            "quota exhaustion returns stable partial results");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        bool cancelled = false;
        try
        {
            _ = TacticalCombatPlanner.Plan(preparation, [0, 1], new double[4], new(), 65536,
                cancellation.Token).ToArray();
        }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "fine planning observes cancellation without a live-state operation");
        var rocket = Unit(0, 6, counter: false);
        rocket.Definition.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        rocket.Definition.combat.attack.range.minRange = 2000;
        rocket.Definition.combat.attack.range.maxRange = 2000;
        var retreat = Board([[1, 2], [0, 3], [0], [1]], [0, 1, 0, 1],
            [rocket], [Unit(1, 20)], [], [Unit(3, 1, counter: false)]);
        var retreatPlan = TacticalPlanner.Plan(retreat, new(), CancellationToken.None).Proposals.First();
        Check(retreatPlan.Action == AiAction.Move && retreatPlan.Destination == 2,
            "a minimum-range unit retreats to a firing position instead of ignoring an enemy in its face");
        var armor = Unit(2, 4) with { Active = false, Movement = 0, Defence = 3 };
        var guardBoard = Board([[1], [0]], [0, 1],
            [rocket with { Active = false, Movement = 0 }, armor], [Unit(1, 6)]);
        TacticalProposal FinalGuard(TacticalSnapshot board) => TacticalPositioning.Guard(
            new(board, CancellationToken.None), board.Areas[0], []);
        Check(!TacticalPlanner.Plan(guardBoard, new(), CancellationToken.None).Proposals.Any(p => p.Action == AiAction.Front),
            "ordinary action planning never schedules end-of-turn stack sorting");
        var defense = FinalGuard(guardBoard);
        Check(defense?.Action == AiAction.Front && defense.Slot == 1,
            "an inactive armored guard can replace a fragile ranged unit at the front of a stack");

        var quietGuard = Board([[1], [0]], [0, 0],
            [Unit(0, 100, hp: 25) with { Active = false, Movement = 0, Defence = 100 },
                armor with { Hp = 95, MaxHp = 300, Defence = 0 }], []);
        var quietDefense = FinalGuard(quietGuard);
        Check(quietDefense?.Action == AiAction.Front && quietDefense.Slot == 1,
            "absolute remaining HP dominates counter output, HP percentage and extreme defence even on a quiet tile");
        var tiedGuard = quietGuard with
        {
            Areas = quietGuard.Areas.Select(a => a.Id == 0 ? a with
            {
                Units = [armor with { Slot = 0, Defence = 0 }, armor with { Key = 4, Slot = 1, Defence = 2 }]
            } : a).ToArray()
        };
        Check(FinalGuard(tiedGuard)?.Slot == 1,
            "defence breaks a close HP contest for the defensive front");
        var settledGuard = tiedGuard with
        {
            Areas = tiedGuard.Areas.Select(a => a.Id == 0 ? a with
            {
                Units = a.Units.Reverse().Select((u, slot) => u with { Slot = slot }).ToArray()
            } : a).ToArray()
        };
        Check(FinalGuard(settledGuard) == null,
            "an already sorted exhausted stack does not swap repeatedly");

        var expansion = Board([[1], [0, 2], [1, 3], [2]], [0, 1, 1, 1],
            [Unit(0, 3)], [], [], []);
        var expansionPlan = TacticalPlanner.Plan(expansion, new(), CancellationToken.None);
        Check(expansionPlan.Proposals.First().Reason == "safe expansion"
            && expansionPlan.Proposals.First().Action == AiAction.Move,
            "quiet unoccupied territory is taken rather than idling for recovery");
        var nearbyEnemy = expansion with
        {
            Areas = expansion.Areas.Select(a => a.Id == 3 ? a with { Units = [Unit(4, 3)] } : a).ToArray()
        };
        Check(!TacticalExpansion.QuietCapture(new(nearbyEnemy, CancellationToken.None), nearbyEnemy.Areas[1]),
            "an enemy two hops away prevents batching an occupation as quiet expansion");
        Check(!TacticalExpansion.QuietCapture(new(expansion, CancellationToken.None, 1), expansion.Areas[1]),
            "an exhausted safety scan never authorizes quiet expansion");
        var captureOrder = expansionPlan.Proposals.First();
        var secondCapture = captureOrder with { Source = 4, Target = 5, Destination = 5, UnitKey = 5 };
        var conflictingCapture = secondCapture with { Source = 6, UnitKey = 6, Destination = captureOrder.Destination };
        var independent = TacticalAiController.ExpansionOrders(expansionPlan with
        {
            Proposals = [captureOrder, secondCapture, conflictingCapture, secondCapture with { Destination = 7 }]
        }, captureOrder);
        Check(independent.Length == 2 && independent[0].UnitKey == captureOrder.UnitKey
            && independent[1].UnitKey == 5,
            "quiet expansion batches distinct units and destinations without duplicate routes");

        var carrier = new TacticalCard(500, 0, 0, 0, AiSpend.Enhancement, 0, 0, -1,
            1000, (int)CARRIER, 0, NO_CONSTRUCTION, NO_INSTALLATION);
        var inland = Board([[1], [0]], [0, 1], [Unit(0, 6)], [Unit(1, 4)]);
        inland = inland with { Cards = [carrier] };
        Check(!TacticalPlanner.Plan(inland, new(), CancellationToken.None).Proposals.Any(p => p.Card?.Buff == (int)CARRIER),
            "a high-value unit in land combat does not receive a speculative transport buff");
        var coast = Board([[1], [0, 2], [1]], [0, 1, 1], [Unit(0, 6)], [], []);
        var water = (TacticalArea[])coast.Areas.Clone();
        water[1] = water[1] with { Sea = true };
        coast = coast with { Areas = water, Cards = [carrier] };
        Check(TacticalPlanner.Plan(coast, new(), CancellationToken.None).Proposals
            .Any(p => p.Card?.Buff == (int)CARRIER && p.Sequence?.Commands.Count == 2),
            "a transport purchase is paired with an actual sea leg and a useful landing corridor");

        var frontline = Board([[1], [0]], [0, 1], [], [Unit(1, 6)]);
        var construction = new TacticalCard(600, 0, 0, -1, AiSpend.Construction,
            5, 0, -1, 0, -1, 0, INDUSTRY, NO_INSTALLATION);
        var reinforcement = new TacticalCard(601, 0, 0, -1, AiSpend.Reinforcement,
            20, 0, -1, 150, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION);
        var threatened = frontline with { Cards = [construction, reinforcement] };
        var urgent = TacticalPlanner.Plan(threatened, new(), CancellationToken.None);
        Check(urgent.Proposals.Any(p => p.Card?.Category == AiSpend.Reinforcement)
            && !urgent.Proposals.Any(p => p.Card?.Category == AiSpend.Construction),
            "an exposed frontline drafts available defenders instead of buying independent industry");
        var unlock = frontline with { Cards = [construction with { Followup = new(601, 100, 20, 0, 150) }] };
        Check(TacticalPlanner.Plan(unlock, new(), CancellationToken.None).Proposals
            .Any(p => p.Card?.Category == AiSpend.Construction && p.Sequence?.Commands.Count == 2),
            "frontline construction requires an affordable immediately following recruitment order");
        Check(!TacticalPlanner.Plan(unlock with { Money = 10 }, new(), CancellationToken.None).Proposals
            .Any(p => p.Card?.Category == AiSpend.Construction),
            "a frontline build is rejected when it would leave too little money for its promised defender");
        var anchored = Unit(3, 40);
        anchored.Definition.movement = 0;
        var supportRoute = Board([[1], [0, 2], [1, 3], [2, 4], [3]], [0, 0, 0, 1, 1],
            [Unit(0, 4)], [], [], [anchored], []);
        Check(TacticalPlanner.Plan(supportRoute, new(), CancellationToken.None).Proposals
            .Any(p => p.Action == AiAction.Move && p.Reason == "capture / reinforce / recover")
            && !TacticalPlanner.Plan(supportRoute with { SupportMoved = [0] }, new(), CancellationToken.None).Proposals
                .Any(p => p.Action == AiAction.Move && p.Reason == "capture / reinforce / recover"),
            "a completed support route prevents repeat repositioning in the same turn");
        var vulnerable = Unit(3, 1, counter: false);
        vulnerable.Definition.movement = 0;
        var openFire = (TacticalArea[])supportRoute.Areas.Clone();
        openFire[3] = openFire[3] with { Units = [vulnerable] };
        Check(TacticalPlanner.Plan(supportRoute with { Areas = openFire, SupportMoved = [0] }, new(), CancellationToken.None)
            .Proposals.Any(p => p.Sequence?.Commands.Any(c => c.Action == AiAction.Attack) == true),
            "support commitment still permits movement to attack a newly available target");

        var ordinary = Unit(30, 4);
        var durable = ordinary with { Key = 31, Hp = 200, MaxHp = 200 };
        var eliteRecruit = ordinary with { Key = 32, Level = 2, AttackBonus = 2, Defence = 2,
            Cards = (1 << (int)ASSAULT) | (1 << (int)DEFENCE) };
        Check(TacticalUnitStrength.Evaluate(durable).Power > TacticalUnitStrength.Evaluate(ordinary).Power,
            "equal-output units with more absolute HP have greater sustained strength");
        Check(TacticalUnitStrength.Evaluate(eliteRecruit).Power > TacticalUnitStrength.Evaluate(ordinary).Power
            && TacticalUnitStrength.Evaluate(ordinary with { Hp = 10 }).Power < TacticalUnitStrength.Evaluate(ordinary).Power,
            "strength recognizes upgraded buffed recruits and the lost output of wounded units");

        var easyContact = Board([[1, 2], [0], [0, 3], [2]], [0, 1, 1, 1],
            [eliteRecruit], [Unit(33, 1, counter: false)], [], []);
        var dangerousContact = Board([[1, 2], [0], [0]], [0, 1, 0],
            [ordinary], [Unit(33, 40)], []);
        foreach (int depth in new[] { 0, 3 })
        {
            var easyPlan = TacticalPlanner.Plan(easyContact with
                { Policy = easyContact.Policy with { CombatDepth = depth } }, new(), CancellationToken.None);
            Check(easyPlan.Proposals.First().Action == AiAction.Attack
                && !easyPlan.Proposals.Any(p => p.UnitKey == eliteRecruit.Key
                    && p.Action == AiAction.Move && p.Sequence == null),
                $"depth {depth}: a strong new recruit takes favorable contact fire before empty land or support");
            var dangerPlan = TacticalPlanner.Plan(dangerousContact with
                { Policy = dangerousContact.Policy with { CombatDepth = depth } }, new(), CancellationToken.None);
            Check(!dangerPlan.Proposals.Any(p => p.UnitKey == ordinary.Key && p.Action == AiAction.Move),
                $"depth {depth}: a stronger adjacent enemy does not generate an unpaired melee retreat or support move");
        }
        var nearThreat = Board([[1], [0, 2], [1, 3], [2]], [0, 0, 1, 1],
            [ordinary], [], [anchored], []);
        Check(!TacticalPlanner.Plan(nearThreat, new(), CancellationToken.None).Proposals
            .Any(p => p.Action == AiAction.Move && p.Sequence == null && p.Reason == "capture / reinforce / recover"),
            "enemies within two hops prevent redeploying the local reserve into another sector");
        Check(TacticalPlanner.Plan(nearThreat, new(), CancellationToken.None).Proposals
            .Any(p => p.Action == AiAction.Move && p.Reason == "local frontline reinforcement"),
            "a reserve two hops from enemies may reinforce its own immediate battle rather than remain frozen");
        var noCloseFire = ordinary with { Definition = TacticalDefinitions.Copy(ordinary.Definition) };
        noCloseFire.Definition.combat.attack.range.maxRange = 0;
        var unavailable = dangerousContact with
        {
            Areas = dangerousContact.Areas.Select(a => a.Id == 0 ? a with { Units = [noCloseFire] } : a).ToArray()
        };
        Check(TacticalPositioning.ContactRisk(new(unavailable, CancellationToken.None), unavailable.Areas[0], noCloseFire) == 0,
            "a missing attack capability is not mistaken for a minimum-range blind spot");

        var unordered = Board([[1], [0]], [0, 0],
            [Unit(40, 3, hp: 100) with { Active = false }, Unit(41, 3, hp: 20) with { Active = false },
                Unit(42, 3, hp: 70) with { Active = false }], []);
        var sorting = FinalGuard(unordered);
        var sortedUnits = unordered.Areas[0].Units.ToList();
        foreach (var order in sorting.Sequence.Commands)
        {
            var moving = sortedUnits.Single(u => u.Key == order.UnitKey);
            sortedUnits.Remove(moving); sortedUnits.Insert(0, moving);
        }
        Check(sortedUnits.Select(u => u.Hp).SequenceEqual(new[] { 100, 70, 20 }),
            "full defensive sorting repairs lower slots even with the correct unit already on top");
        var reserveAreas = unordered.Areas.Select(a => a with { StrategicValue = a.Id == 1 ? 500 : 10 }).ToArray();
        var reserves = new TacticalGarrison(reserveAreas);
        Check(reserves.Anchor == 1 && reserves.Reserved.Count == 1,
            "sector retains a partial reserve and selects its anchor by original area value");
        var reserveBoard = supportRoute with
        {
            Areas = supportRoute.Areas.Select(a => a.Id == 0 ? a with { StrategicValue = 500 } : a).ToArray()
        };
        Check(!TacticalPlanner.Plan(reserveBoard, new(), CancellationToken.None).Proposals
            .Any(p => p.Action == AiAction.Move && p.Sequence == null),
            "a high-value rear sector does not release its last garrison for support");
        var garrisonCard = recruitCard with { Area = 1, Money = 0, Industry = 0 };
        var vacant = unordered with { Areas = reserveAreas, Cards = [garrisonCard] };
        Check(TacticalPlanner.Plan(vacant, new(), CancellationToken.None).Proposals
            .Any(p => p.Card == garrisonCard && p.Score >= 45),
            "an empty highest-value sector anchor receives explicit garrison recruitment priority");
        var aa = construction with { Category = AiSpend.Fortification, Installation = ANTIAIRCRAFT };
        Check(TacticalFortification.Score(unordered, unordered.Areas[0], aa, 100) == 0,
            "danger alone never makes an anti-air machine gun compulsory");
        var formations = Board([[1, 2], [0], [0]], [0, 0, 1], [], [Unit(50, 20)], [Unit(51, 20)]);
        Check(TacticalFortification.Score(formations, formations.Areas[0], aa, 100) > 0,
            "anti-air emplacement can support an interposition tile between two strong formations");
        Check(TacticalFortification.Score(dangerousContact, dangerousContact.Areas[0],
            aa with { Installation = ENTRENCHMENT }, 100) > 0
            && TacticalFortification.Score(dangerousContact, dangerousContact.Areas[0],
                aa with { Installation = FORT }, 100) > 0,
            "entrenchment and fort compete as protection for actual contact defenders");
        var landCorridor = Board([[1, 3], [0, 2], [1], [0]], [0, 1, 1, 1],
            [ordinary], [], [anchored], []);
        var corridorSea = landCorridor.Areas.Select(a => a.Id == 3 ? a with { Sea = true } : a).ToArray();
        landCorridor = landCorridor with { Areas = corridorSea };
        Check(TacticalTransportPlanner.HasLandFront(new(landCorridor, CancellationToken.None), landCorridor.Areas[0]),
            "land fronts behind empty hostile territory still defer new sea commitments");
        var clearedLand = landCorridor with
        {
            Areas = landCorridor.Areas.Select(a => a.Id == 2 ? a with { Units = [] } : a).ToArray()
        };
        Check(TacticalTransportPlanner.HasLandFront(new(clearedLand, CancellationToken.None), clearedLand.Areas[0]),
            "undefended hostile land remains a land objective after the last enemy unit is removed");

        var breakthrough = Board([[1, 3], [0, 2], [1], [0]], [0, 1, 1, 1],
            [Unit(60, 15)], [], [Unit(61, 2)], [Unit(62, 1, counter: false)]);
        foreach (int mode in new[] { 0, 1 })
        {
            var probing = breakthrough with { Policy = breakthrough.Policy with { OccupationThreatMode = mode } };
            var risk = TacticalOccupation.Assess(new(probing, CancellationToken.None), probing.Areas[0],
                probing.Areas[1], probing.Areas[0].Units[0]);
            Check(risk.Complete && risk.Attackers >= 1 && risk.Damage < 70,
                $"occupation mode {mode} recognizes limited local retaliation against a strong breakthrough unit");
            Check(TacticalPlanner.Plan(probing, new(), CancellationToken.None).Proposals.Any(p =>
                p.Action == AiAction.Move && p.Destination == 1
                && p.Sequence?.Commands.Any(c => c.Action == AiAction.Attack && c.Target == 2) == true),
                $"occupation mode {mode} allows taking an empty firing lane and then attacking a new local target");
        }
        var noMovement = Unit(63, 20);
        noMovement.Definition.movement = 0;
        noMovement.Definition.combat.attack.range.maxRange = 1000;
        var blockedThreat = Board([[1], [0, 2], [1, 3], [2]], [0, 1, 0, 1],
            [Unit(60, 15)], [], [], [noMovement]);
        var advanced = blockedThreat with { Policy = blockedThreat.Policy with { OccupationThreatMode = 1 } };
        var advancedRisk = TacticalOccupation.Assess(new(advanced, CancellationToken.None), advanced.Areas[0],
            advanced.Areas[1], advanced.Areas[0].Units[0]);
        var basicRisk = TacticalOccupation.Assess(new(blockedThreat, CancellationToken.None), blockedThreat.Areas[0],
            blockedThreat.Areas[1], blockedThreat.Areas[0].Units[0]);
        Check(advancedRisk.Complete && advancedRisk.Attackers == 0 && basicRisk.Attackers == 1,
            "advanced occupation risk excludes nearby enemies unable to move or attack next turn");
        var valuablePair = reserveAreas.Select(a => a with
        {
            StrategicValue = 150,
            Units = [Unit(70 + a.Id, 4) with { Slot = 0 }]
        }).ToArray();
        Check(new TacticalGarrison(valuablePair, threshold: 80).Reserved.Count == 2,
            "every above-threshold valuable tile retains a defender rather than sharing only one sector anchor");
        var economy = recruitBoard with { Cards = [construction with { Money = 50, Industry = 0, EconomicGain = 10 }] };
        var rear = economy with { Areas = economy.Areas.Select(a => a.Id == 1 ? a with { Units = [], Owner = 0, Alliance = 1 } : a).ToArray() };
        Check(TacticalPlanner.Plan(rear, new(), CancellationToken.None).Proposals.Any(p => p.Card?.EconomicGain == 10),
            "safe rear construction receives actual future-income value instead of only a fixed low score");
        var firingGroup = Board([[2], [2], [0, 1]], [0, 0, 1], [Unit(80, 4)], [Unit(81, 8)], [Unit(82, 5)]);
        var groupRules = new TacticalRules(firingGroup, CancellationToken.None);
        var groupShot = groupRules.Forecast(firingGroup.Areas[0], firingGroup.Areas[2],
            firingGroup.Areas[0].Units[0], firingGroup.Areas[2].Units[0]);
        Check(TacticalCombatPlanner.Initiative(groupRules, firingGroup.Areas[0], firingGroup.Areas[2],
            firingGroup.Areas[0].Units[0], groupShot) > 0,
            "a ready local concentration adds attack initiative rather than rewarding assembly alone");
        Check(TacticalCombatPlanner.Initiative(groupRules, firingGroup.Areas[0], firingGroup.Areas[2],
            firingGroup.Areas[0].Units[0], groupShot with { DeathChance = 1 }) == 0,
            "attack initiative never rewards a near-certain sacrifice");
        var memoRules = new TacticalRules(firingGroup, CancellationToken.None, workLimit: 10);
        var targets = memoRules.Targets(0, firingGroup.Areas[0].Units[0]).ToArray();
        for (int i = 0; i < 100; i++) _ = memoRules.Targets(0, firingGroup.Areas[0].Units[0]).ToArray();
        Check(!memoRules.Exhausted && targets.Contains(2),
            "repeated identical range queries reuse the complete set without consuming another search quota");
        var marchRules = new TacticalRules(expansion, CancellationToken.None, workLimit: 12);
        var march = marchRules.Reachable(expansion.Areas[0], expansion.Areas[0].Units[0]);
        for (int i = 0; i < 100; i++) _ = marchRules.Reachable(expansion.Areas[0], expansion.Areas[0].Units[0]);
        Check(!marchRules.Exhausted && march.ContainsKey(1),
            "identical movement queries reuse a complete route set within an immutable board");
        Check(TacticalTransportPlanner.LandSearchHorizon(3, 2) == 5
            && TacticalUnitStrength.MaximumMovement(ordinary with { Movement = 1 }) == ordinary.Definition.movement,
            "embarkation land-search horizon uses unit maximum movement plus the configured offset");
        var distantLand = Board([[1], [0, 2], [1, 3], [2, 4], [3]], [0, 0, 0, 0, 1],
            [ordinary], [], [], [], []);
        Check(!TacticalTransportPlanner.HasLandObjective(new(distantLand, CancellationToken.None),
                distantLand.Areas[0], ordinary, 3)
            && TacticalTransportPlanner.HasLandObjective(new(distantLand, CancellationToken.None),
                distantLand.Areas[0], ordinary, 4),
            "bounded land search permits a sea comparison while still finding undefended hostile land within the horizon");
        var blockedLand = distantLand with
        {
            Areas = distantLand.Areas.Select(a => a.Id == 1 ? a with { Enabled = false } : a).ToArray()
        };
        Check(!TacticalTransportPlanner.HasLandObjective(new(blockedLand, CancellationToken.None),
                blockedLand.Areas[0], ordinary, 30),
            "disabled land corridors never suppress a valid overseas mission");
        var valuableSiege = firingGroup with
        {
            Areas = firingGroup.Areas.Select(a => a.Id == 2 ? a with { StrategicValue = 300, Type = CAPITAL } : a).ToArray()
        };
        var siegeRules = new TacticalRules(valuableSiege, CancellationToken.None);
        Check(TacticalCombatPlanner.Initiative(siegeRules, valuableSiege.Areas[0], valuableSiege.Areas[2],
            valuableSiege.Areas[0].Units[0], groupShot)
            > TacticalCombatPlanner.Initiative(groupRules, firingGroup.Areas[0], firingGroup.Areas[2],
                firingGroup.Areas[0].Units[0], groupShot),
            "overwhelming ready forces receive additional capture initiative against a valuable surrounded objective");
        foreach (int depth in new[] { 0, 3 })
            Check(TacticalPlanner.Plan(valuableSiege with
                { Policy = valuableSiege.Policy with { CombatDepth = depth } }, new(), CancellationToken.None)
                .Proposals.First().Action == AiAction.Attack,
                $"depth {depth}: a concentrated siege attacks a high-value objective rather than merely holding the ring");
        var twoGaps = Board([[1, 2], [0, 3], [0, 4], [1, 4], [2, 3]], [1, 0, 0, 0, 0],
            [Unit(90, 4)], [], [], [Unit(91, 8)], [Unit(92, 8)]);
        var ringPlan = TacticalEncirclementPlanner.Plan(new(twoGaps, CancellationToken.None),
            [1, 3], new double[5]).FirstOrDefault();
        Check(ringPlan?.Sequence?.Commands.Count == 2
            && ringPlan.Sequence.Commands.Select(c => c.Destination).Order().SequenceEqual(new[] { 1, 2 }),
            "coordinated encirclement submits both gaps together and can borrow a nearby reserve across a sector boundary");
        var eliteAnchor = valuablePair[0] with
        {
            Units = [ordinary with { Key = 100, Slot = 0, Value = 40 },
                eliteRecruit with { Key = 101, Slot = 1, Value = 200 }]
        };
        var retained = new TacticalGarrison([eliteAnchor]);
        Check(retained.Reserved.Contains(100) && !retained.Reserved.Contains(101),
            "a sufficient low-cost guard releases the elite unit for local offensive work");
        var passenger = Unit(110, 6, cards: 1 << (int)CARRIER);
        var sailing = Board([[1], [0, 2, 4], [1, 3], [2], [1, 5], [4, 6], [5]],
            [0, 0, 0, 1, 0, 0, 1], [], [passenger], [], [], [], [], []);
        sailing = sailing with { Areas = sailing.Areas.Select(a => a.Id is 1 or 2 or 4 or 5
            ? a with { Sea = true } : a.Id == 0 ? a with { Type = CAPITAL, City = 100 }
                : a.Id == 6 ? a with { City = 100, Industry = 100 } : a).ToArray() };
        var voyage = TacticalPlanner.Plan(sailing, new(), CancellationToken.None);
        Check(voyage.Proposals.First().Action == AiAction.Move && voyage.Proposals.First().Target == 2
            && !voyage.Proposals.Any(p => p.Action == AiAction.Move && p.Target == 0),
            "passengers choose the nearest hostile landing rather than returning to a valuable friendly shore or chasing a distant city");
        var advancedVoyage = sailing with { Areas = sailing.Areas.Select(a => a.Id == 1 ? a with { Units = [] }
            : a.Id == 2 ? a with { Units = [passenger] } : a).ToArray() };
        Check(TacticalPlanner.Plan(advancedVoyage, new(), CancellationToken.None).Proposals.First().Target == 3,
            "after a sea hop the next decision keeps reducing distance to a hostile landing rather than reversing course");
        var noCoast = sailing with { Areas = sailing.Areas.Select(a => a.Id is 3 or 6
            ? a with { Enabled = false } : a).ToArray() };
        Check(TacticalPlanner.Plan(noCoast, new(), CancellationToken.None).Proposals.First().Target == 0,
            "after ruling out hostile landings a passenger may return to a legal friendly coast");
        var rearCity = Board([[1], [0, 2], [1, 3], [2]], [0, 0, 0, 1], [], [], [], [Unit(115, 5)]);
        rearCity = rearCity with { Areas = rearCity.Areas.Select(a => a.Id == 0
            ? a with { StrategicValue = 100, Type = LARGE_CITY } : a).ToArray(),
            Cards = [recruitCard with { Area = 0, Money = 80, Industry = 0 }], Money = 100 };
        var constrained = new AiBudgetState { OpeningMoney = 100 };
        Check(TacticalPlanner.Plan(rearCity, constrained, CancellationToken.None).Proposals.Any(p => p.Card != null),
            "valuable rear cities threatened within three hops can recruit using emergency reserves before direct contact");
        Check(TacticalGarrison.NearbyThreat(rearCity, rearCity.Areas[0] with { StrategicValue = 1 }) == 0,
            "three-hop emergency garrison logic applies only above the configured value threshold");
        var stableForecast = new TacticalRules(firingGroup, CancellationToken.None);
        var plain = stableForecast.Forecast(firingGroup.Areas[0], firingGroup.Areas[2],
            firingGroup.Areas[0].Units[0], firingGroup.Areas[2].Units[0]);
        var fortifiedTarget = firingGroup.Areas[2] with { Installation = FORT };
        var protection = stableForecast.Forecast(firingGroup.Areas[0], fortifiedTarget,
            firingGroup.Areas[0].Units[0], firingGroup.Areas[2].Units[0]);
        Check(protection.Damage < plain.Damage,
            "forecast memoization distinguishes changed defensive context at the same area id");
        var traffic = distantLand with { Areas = distantLand.Areas.Select(a => a.Id == 1 ? a with
            { Units = Enumerable.Range(0, AREA_RENDER_ARMY_LIMIT).Select(i => Unit(130 + i, 3) with { Slot = i }).ToArray() } : a).ToArray() };
        Check(!TacticalTransportPlanner.HasLandObjective(new(traffic, CancellationToken.None),
            traffic.Areas[0], ordinary, 10),
            "a full friendly choke point blocks the land objective and does not falsely forbid embarkation");
        var seaOnly = distantLand with { Areas = distantLand.Areas.Select(a => a.Id == 4 ? a with { Sea = true } : a).ToArray() };
        Check(!TacticalTransportPlanner.HasLandObjective(new(seaOnly, CancellationToken.None),
            seaOnly.Areas[0], ordinary with { Cards = 1 << (int)CARRIER }, 10),
            "hostile sea never counts as the hostile land objective even for a transport-capable unit");
        var threeHopThreat = rearCity with { Areas = rearCity.Areas.Select(a => a.Id == 0 ? a with
            { Units = [Unit(140, 2)] } : a).ToArray() };
        Check(TacticalPlanner.Plan(threeHopThreat, constrained, CancellationToken.None).Proposals
            .Any(p => p.Card != null && p.Score >= 100),
            "one token guard does not prevent emergency reinforcement of a valuable city threatened within three hops");
        var coastRings = Board([[1, 3], [0, 2, 5], [1], [0, 4, 6], [3], [1], [3]],
            [0, 0, 1, 0, 1, 0, 0], [], [], [Unit(150, 4)], [], [Unit(151, 4)], [], []);
        coastRings = coastRings with { Areas = coastRings.Areas.Select(a => a.Id is 1 or 4 or 5
            ? a with { Sea = true } : a).ToArray() };
        var coastalRules = new TacticalRules(coastRings, CancellationToken.None);
        var ringIds = coastalRules.Distances(0, 2, coastalRings: true).Select(p => p.Id).ToHashSet();
        Check(ringIds.Contains(1) && ringIds.Contains(3) && ringIds.Contains(5) && ringIds.Contains(6)
            && !ringIds.Contains(2) && !ringIds.Contains(4),
            "occupation rings include every immediate neighbor but expand outer rings only within the frontier node's sea-land domain");
        Check(TacticalExpansion.QuietNeighborhood(coastalRules, coastRings.Areas[0]),
            "outer-ring enemies requiring another sea-land transition do not falsely make an occupation unsafe");
        var immediateSea = coastRings with { Areas = coastRings.Areas.Select(a => a.Id == 1
            ? a with { Units = [Unit(152, 4)], Owner = 1, Alliance = 2 } : a).ToArray() };
        Check(!TacticalExpansion.QuietNeighborhood(new(immediateSea, CancellationToken.None), immediateSea.Areas[0]),
            "an immediate hostile sea neighbor still participates in occupation safety checks");
        var onlySeaBridge = distantLand with { Areas = distantLand.Areas.Select(a => a.Id == 1
            ? a with { Sea = true } : a).ToArray() };
        Check(!TacticalTransportPlanner.HasLandObjective(new(onlySeaBridge, CancellationToken.None),
            onlySeaBridge.Areas[0], ordinary with { Cards = 1 << (int)CARRIER }, 20),
            "hostile land beyond a sea bridge is never classified as land-reachable even when the unit already has transport");
        var raidBoard = Board([[1], [0, 2], [1]], [0, 1, 1], [Unit(160, 5, movement: 2)], [], [Unit(161, 10)]);
        var raidRules = new TacticalRules(raidBoard, CancellationToken.None);
        var raid = TacticalCaptureRaid.Plan(raidRules, raidBoard.Areas[0], raidBoard.Areas[1],
            raidBoard.Areas[0].Units[0], 1, 1, 100);
        Check(raid?.Sequence?.Commands.Count == 2 && raid.Sequence.Commands[0].Destination == 1
            && raid.Sequence.Commands[1].Destination == 0,
            "an exposed occupation can be submitted with a same-turn withdrawal instead of leaving the unit there");
        Check(TacticalCaptureRaid.Plan(raidRules, raidBoard.Areas[0], raidBoard.Areas[1],
            raidBoard.Areas[0].Units[0], 0, 1, 100) == null,
            "a capture-and-withdraw mission requires real movement remaining for the return leg");
        var voyageAreas = Enumerable.Range(0, 15).Select(id => new TacticalArea(id, id == 14 ? 1 : 0,
            id == 14 ? 2 : 1, true, id is > 0 and < 14, false, id * 100, 0, NORMAL,
            NO_INSTALLATION, 3, 0, 0, new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 15).ToArray(),
            id == 1 ? new[] { passenger } : [])).ToArray();
        var longVoyage = sailing with { Areas = voyageAreas };
        var longRoute = new TacticalSeaRoutes(new(longVoyage, CancellationToken.None), new double[15])
            .Find(voyageAreas[1], passenger);
        Check(longRoute?.Landing == 14 && longRoute.Value.First == 2 && !longRoute.Value.Friendly,
            "multi-turn hostile landings beyond six sea hops take priority over a nearby friendly return");
        var reserveChain = Board([[1], [0, 2], [1, 3], [2]], [0, 0, 0, 0],
            [Unit(170, 4)], [Unit(171, 4)], [Unit(172, 4)], [Unit(173, 4)]);
        reserveChain = reserveChain with { Areas = reserveChain.Areas.Select(a => a with { StrategicValue = 10 }).ToArray() };
        Check(TacticalGarrison.RegionalReserves(reserveChain, CancellationToken.None).Length == 1,
            "connected land retains one regional quarter reserve instead of freezing every one-unit scheduling sector");
        var assault = Board([[1], [0, 2], [1]], [1, 0, 0], [Unit(180, 5)],
            [Unit(181, 15), Unit(182, 15), Unit(183, 15)], [Unit(184, 15)]);
        assault = assault with { Areas = assault.Areas.Select(a => a.Id == 0
            ? a with { StrategicValue = 300 } : a).ToArray() };
        var forces = new TacticalRules(assault, CancellationToken.None).Siege(assault.Areas[0]);
        Check(forces.Overwhelming && forces.OwnFront > 0 && forces.OwnRear > 0,
            "siege awareness combines the contact formation with usable two-hop rear elites");
        var relief = Board([[1], [0, 2], [1, 3], [2]], [1, 0, 0, 0], [Unit(190, 3)],
            [Unit(191, 1, hp: 10), Unit(192, 15), Unit(193, 15), Unit(194, 15)],
            [Unit(195, 20), Unit(196, 1), Unit(197, 1), Unit(198, 1)], []);
        relief = relief with { Areas = relief.Areas.Select(a => a.Id == 0
            ? a with { StrategicValue = 300 } : a).ToArray() };
        var relieving = TacticalSiegeRelief.Plan(new(relief, CancellationToken.None), [1, 2, 3]).FirstOrDefault();
        Check(relieving?.Sequence?.Commands.Count >= 3 && relieving.Sequence.Commands[0].Destination == 3
            && relieving.Sequence.Commands.Any(c => c.UnitKey == 191 && c.Destination == 2)
            && relieving.Sequence.Commands.Any(c => c.UnitKey == 195 && c.Destination == 1),
            "siege-only relief first creates rear capacity, then withdraws a wounded unit and fills its front slot with an elite");
        Check(!TacticalSiegeRelief.Plan(new(relief with { Areas = relief.Areas.Select(a => a.Id == 0
            ? a with { StrategicValue = 1 } : a).ToArray() }, CancellationToken.None), [1, 2, 3]).Any(),
            "recursive vacancy creation never runs as ordinary low-value movement");
        var fronts = Board([[1, 5], [0, 2], [1], [4, 5], [3], [0, 3]], [1, 0, 0, 1, 0, 1],
            [Unit(200, 5)], [Unit(201, 15), Unit(202, 15), Unit(203, 15)], [Unit(204, 15)],
            [Unit(205, 100)], [Unit(206, 15)], []);
        fronts = fronts with { Areas = fronts.Areas.Select(a => a.Id == 0 ? a with { StrategicValue = 300 } : a).ToArray() };
        var committed = new TacticalRules(fronts, CancellationToken.None).Siege(fronts.Areas[0]);
        Check(committed.EnemyRear == 0 && committed.Overwhelming,
            "another enemy front outside the configured approach neighborhood is not duplicated as this assault's reserve threat");
        var enemyReserves = fronts with { Areas = fronts.Areas.Select(a => a.Id == 5
            ? a with { Units = [Unit(207, 40)] } : a).ToArray() };
        var reinforced = new TacticalRules(enemyReserves, CancellationToken.None).Siege(enemyReserves.Areas[0]);
        Check(reinforced.EnemyRear > 0 && !reinforced.Overwhelming,
            "an uncommitted mobile enemy reserve changes the actual siege force assessment");
        var costlyShot = new CombatForecast(5, 10, 0, 1, true);
        var assaultActor = assault.Areas[1].Units[0];
        double assaultUtility = TacticalCombatPlanner.HitUtility(assault, new(assault, CancellationToken.None),
            assault.Areas[1], assault.Areas[0], assaultActor, costlyShot);
        var ordinaryTrade = assault with { Areas = assault.Areas.Select(a => a.Id == 0
            ? a with { StrategicValue = 1 } : a).ToArray() };
        Check(assaultUtility > TacticalCombatPlanner.HitUtility(ordinaryTrade, new(ordinaryTrade, CancellationToken.None),
            ordinaryTrade.Areas[1], ordinaryTrade.Areas[0], assaultActor, costlyShot),
            "an overwhelming high-value siege accepts more loss than the same exchange in ordinary combat");
        var landFirst = Board([[1, 2], [0], [0, 3], [2]], [0, 1, 0, 1],
            [Unit(220, 5, cards: 1 << (int)CARRIER)], [], [], []);
        landFirst = landFirst with { Areas = landFirst.Areas.Select(a => a.Id == 2 ? a with { Sea = true } : a).ToArray() };
        Check(TacticalPlanner.Plan(landFirst, new(), CancellationToken.None).Proposals.Any(p =>
                p.Action == AiAction.Move && p.Target == 1)
            && !TacticalPlanner.Plan(landFirst, new(), CancellationToken.None).Proposals.Any(p =>
                p.Action == AiAction.Move && p.Target == 2),
            "transport-capable land units occupy adjacent hostile land instead of bypassing the land check through generic sea capture");
        var busyLand = landFirst with { Areas = landFirst.Areas.Select(a => a.Id == 1 ? a with { Busy = true } : a).ToArray() };
        Check(TacticalTransportPlanner.HasLandObjective(new(busyLand, CancellationToken.None), busyLand.Areas[0],
            busyLand.Areas[0].Units[0], 5)
            && !TacticalPlanner.Plan(busyLand, new(), CancellationToken.None).Proposals.Any(p => p.Target == 2 && p.Action == AiAction.Move),
            "a settling hostile land neighbor remains an objective and does not justify premature embarkation");
        var surroundFirst = Board([[1, 2], [0, 3], [0, 4], [1, 4], [2, 3]], [1, 0, 0, 0, 0],
            [Unit(230, 3, value: 1000)], [Unit(231, 15), Unit(232, 15)], [], [], [Unit(233, 8)]);
        surroundFirst = surroundFirst with { Areas = surroundFirst.Areas.Select(a => a.Id == 0
            ? a with { StrategicValue = 300 } : a).ToArray() };
        foreach (int depth in new[] { 0, 3 })
            Check(TacticalPlanner.Plan(surroundFirst with { Policy = surroundFirst.Policy with { CombatDepth = depth } },
                new(), CancellationToken.None).Proposals.First().EncirclementTarget == 0,
                $"depth {depth}: a feasible split to complete the ring precedes even a high-scoring direct siege attack");
        var blockedRing = surroundFirst with { Areas = surroundFirst.Areas.Select(a => a.Id == 2
            ? a with { Enabled = false } : a).ToArray() };
        Check(TacticalPlanner.Plan(blockedRing, new(), CancellationToken.None).Proposals.First().Action == AiAction.Attack,
            "when the encirclement cannot be completed normal attack and siege planning remain available");
        var sixGapAreas = Enumerable.Range(0, 13).Select(id => new TacticalArea(id, id == 0 ? 1 : 0,
            id == 0 ? 2 : 1, true, false, false, id * 100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0,
            id == 0 ? Enumerable.Range(1, 6).ToArray() : id <= 6 ? new[] { 0, id + 6 } : new[] { id - 6 },
            id == 0 ? [Unit(240, 3)] : id > 6 ? [Unit(240 + id, 5)] : [])).ToArray();
        var sixGaps = surroundFirst with { Areas = sixGapAreas };
        Check(TacticalEncirclementPlanner.Plan(new(sixGaps, CancellationToken.None), Enumerable.Range(1, 12).ToArray(),
            new double[13]).FirstOrDefault()?.Sequence?.Commands.Count == 6,
            "a full six-sided target can be encircled when distinct legal reserves can fill every gap");
        var coastalRing = twoGaps with { Areas = twoGaps.Areas.Select(a => a.Id is 2 or 4
            ? a with { Sea = true, Units = a.Units.Select(u => u with { Cards = 1 << (int)CARRIER }).ToArray() }
            : a).ToArray() };
        Check(TacticalEncirclementPlanner.Plan(new(coastalRing, CancellationToken.None), [1, 3], new double[5])
            .Any(p => p.EncirclementTarget == 0 && p.Sequence.Commands.Any(c => c.Source == 4 && c.Destination == 2)),
            "coordinated encirclement combines a transported sea flank with a land flank across sectors");
        var blockade = Board([[1, 2], [0], [0, 3], [2, 4], [3]], [1, 0, 0, 0, 0],
            [Unit(280, 4)], [Unit(281, 5)], [], [], [passenger]);
        blockade = blockade with { Areas = blockade.Areas.Select(a => a.Id >= 2 ? a with { Sea = true } : a).ToArray() };
        var blockadeRules = new TacticalRules(blockade, CancellationToken.None);
        var blockadeRoute = new TacticalSeaRoutes(blockadeRules, new double[5]).Find(blockade.Areas[4], passenger);
        Check(blockadeRoute?.First == 3 && blockadeRoute.Value.Landing == 2,
            "multi-turn sea routing approaches an empty coastal ring gap even when the enemy shore is occupied");
        var heldRing = blockade with { Areas = blockade.Areas.Select(a => a.Id == 2 ? a with { Units = [passenger] }
            : a.Id == 4 ? a with { Units = [] } : a).ToArray() };
        Check(TacticalEncirclement.HoldsSeaRing(new(heldRing, CancellationToken.None), heldRing.Areas[2])
            && !TacticalTransportPlanner.Plan(new(heldRing, CancellationToken.None), [heldRing.Areas[2]],
                new double[5], new()).Any(),
            "the sole coastal blockader holds the completed ring instead of sailing away to seek a landing");
        var missingLandFlank = blockade with { Areas = blockade.Areas.Select(a => a.Id == 1 ? a with { Units = [] } : a).ToArray() };
        Check(!TacticalEncirclement.ClosesSeaGap(new(missingLandFlank, CancellationToken.None), missingLandFlank.Areas[2]),
            "a sea gap is not advertised as completing a ring when an uncovered land flank remains");
        var embarkRing = Board([[1, 2], [0, 2], [0, 1]], [1, 0, 0],
            [Unit(290, 4)], [Unit(291, 5), Unit(292, 5)], []);
        var transport = new TacticalCard(990, 1, 1, 292, AiSpend.Enhancement, 10, 0, -1,
            0, (int)CARRIER, 0, NO_CONSTRUCTION, NO_INSTALLATION);
        embarkRing = embarkRing with { Areas = embarkRing.Areas.Select(a => a.Id == 2 ? a with { Sea = true } : a).ToArray(),
            TransportCards = [transport] };
        var embarkPlan = TacticalCoastalEncirclement.Plan(new(embarkRing, CancellationToken.None),
            [embarkRing.Areas[1]], new double[3], new(), []).Single();
        Check(embarkPlan.Action == AiAction.Card && embarkPlan.Sequence.Commands.Count == 2
            && embarkPlan.Sequence.Commands[1].Embarkation && embarkPlan.Sequence.Commands[1].EncirclementTarget == 0,
            "a land unit can buy transport and embark directly to finish the coastal ring despite an adjacent land enemy");
        var strippedRing = embarkRing with { Areas = embarkRing.Areas.Select(a => a.Id == 1
            ? a with { Units = [a.Units[1]] } : a).ToArray() };
        Check(!TacticalCoastalEncirclement.Plan(new(strippedRing, CancellationToken.None),
            [strippedRing.Areas[1]], new double[3], new(), []).Any(),
            "embarkation cannot finish a ring by vacating its only land-side guard");
        Check(!TacticalCoastalEncirclement.Plan(new(embarkRing with { Money = 0 }, CancellationToken.None),
            [embarkRing.Areas[1]], new double[3], new(), []).Any(),
            "a coastal ring never invents transport when the paired purchase is unaffordable");
        var airFront = Board([[1], [0]], [0, 1],
            [Unit(410, 6, hp: 100, movement: 2)], [Unit(411, 18)]) with
        { AdaptivePlanning = true, PostAttackPlanning = true, PersistentPlanning = false };
        var sortie = new TacticalCard(975000, 1, 0, -1, AiSpend.Strike, 10, 0, -1, 30, -1, 0,
            NO_CONSTRUCTION, NO_INSTALLATION, Strike: new(1, 6, 6));
        airFront = airFront with { Cards = [sortie] };
        TacticalProposal[] AirPlans(TacticalSnapshot input, AiBudgetState spending = null) =>
            TacticalCombatPlanner.Plan(input, [0, 1], new double[2], spending ?? new(),
                input.Policy.CombatPlanningNodes, CancellationToken.None)
                .Where(p => p.Sequence?.Commands.Any(c => c.Card?.Strike != null) == true).ToArray();
        var airPlans = AirPlans(airFront);
        Check(airPlans.Any(p => p.Sequence.Commands.Count(c => c.Card?.Strike != null) == 2
                && p.Sequence.Commands.Any(c => c.Action == AiAction.Attack && c.Target == 1)),
            "two paid air sorties can suppress a dangerous front before same-target ground concentration");
        Check(airPlans.All(p => p.Sequence.Commands.Where(c => c.Action == AiAction.Attack).All(c => c.Target == 1)),
            "air preparation never borrows the payoff of an unrelated easy ground target");
        Check(airPlans.All(p => p.CombatFunding != null && p.CombatFunding.ImmediatePurchases == 1
            && p.CombatFunding.Purchases == p.Sequence.Commands.Count(c => c.Card != null)),
            "strategic attack alternatives identify the first paid random attack as immediate and later sorties as conditional budget candidates");
        var budgetAir = airFront with { Areas = [airFront.Areas[0], airFront.Areas[1] with { Units = [Unit(411, 6)] }] };
        var budgetSorties = AirPlans(budgetAir);
        var shortSortie = budgetSorties.Where(p => p.CombatFunding.Purchases == 1).OrderByDescending(p => p.Score).First();
        var longSortie = budgetSorties.Where(p => p.CombatFunding.Purchases == 2).OrderByDescending(p => p.Score).First();
        var sortieFunding = TacticalBudgetAllocation.Resolve(budgetAir with { CompetingBudgets = true, Money = 10,
            Policy = budgetAir.Policy with { EmergencyReserveFraction = 0 } }, new(),
            [shortSortie with { Score = 100 }, longSortie with { Score = 200 }], CancellationToken.None);
        Check(sortieFunding.Requests.Any(r => r.Purpose == TacticalFundingPurpose.CombatContingency && r.Money == 10)
            && sortieFunding.Proposals.Single().Sequence == shortSortie.Sequence,
            "strategic fire uses the same ordinary contingency budget and falls back to a separately planned single sortie when the second is denied");
        Check(AirPlans(airFront with { Money = 10 }).All(p => p.Sequence.Commands.Count(c => c.Card?.Strike != null) <= 1)
            && AirPlans(airFront with { Cards = [sortie with { Repeatable = false }] })
                .All(p => p.Sequence.Commands.Count(c => c.Card?.Strike != null) <= 1)
            && AirPlans(airFront, new() { Strikes = new() { [1] = 2 } }).Length == 0,
            "air preparation shares actual funds, one-use availability and the existing per-target sortie limit");
        var projectedAir = TacticalProposalProjection.Apply(airFront,
            new(AiAction.Card, 1, 1, 0, -1, 0, "two sorties", sortie,
                Sequence: new([new(AiAction.Card, 1, 1, -1, Card: sortie), new(AiAction.Card, 1, 1, -1, Card: sortie)])),
            new(airFront, CancellationToken.None));
        Check(projectedAir?.Money == airFront.Money - 20 && projectedAir.Areas[1].Units[0].Hp == 40
            && airFront.Areas[1].Units[0].Hp == 100,
            "air-support projection deducts both real prices and expected damage without mutating the original board");
        var fresh = Unit(412, 12, movement: 2);
        fresh.Definition.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        var draft = new TacticalCard(975001, 0, 0, -1, AiSpend.Reinforcement, 20, 0, fresh.Definition.id,
            100, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: fresh);
        var economical = airFront with { Cards = [sortie, draft] };
        var choices = TacticalCombatPlanner.Plan(economical, [0, 1], new double[2], new(),
            economical.Policy.CombatPlanningNodes, CancellationToken.None).ToArray();
        var retainedRecruit = choices.FirstOrDefault(p => p.Card?.Recruit != null && p.Sequence?.Commands.Any(c => c.Action == AiAction.Attack) == true);
        Check(retainedRecruit != null && choices.Where(p => p.Sequence?.Commands.Any(c => c.Card?.Strike != null) == true)
                .All(p => p.Score < retainedRecruit.Score),
            "at comparable output and price a low-loss recruit-and-fight plan beats consumable air suppression and retains the new army");
        Check(TacticalStrategyAttackRules.Capabilities(draft).CreatesFriendlyUnits
            && !TacticalStrategyAttackRules.Capabilities(sortie).CreatesFriendlyUnits,
            "retained friendly armies are queried as an attack-method capability rather than guessed from a card name or ID");
        var strategyField = new TacticalCard(975002, 0, 0, -1, AiSpend.Construction, 25, 0, -1, 0, -1, 0, AIRPORT, NO_INSTALLATION);
        var distant = airFront with { Cards = [], Expeditions = new(new(), [new(strategyField, sortie)]) };
        var preparedPlans = AirPlans(distant);
        Check(preparedPlans.Any(p => p.Sequence.Commands[0].Card == strategyField
                && p.Sequence.Commands.Count(c => c.Card?.Strike != null) == 2)
            && AirPlans(distant with { Money = 20 }).Length == 0,
            "an out-of-range strategic attack includes its verified airport preparation and full setup cost in the battle plan");
        Check(preparedPlans.All(p => p.Sequence.Commands.Count(c => c.Card == strategyField) == 1
                && p.Sequence.Commands.Where(c => c.Card != null).Sum(c => c.Card.Money) <= distant.Money),
            "multiple strategic shots share one paid preparation instead of building an airport per shot or omitting its price");
        Check(preparedPlans.All(p => p.CombatFunding.ImmediatePurchases == 2),
            "an airport plus the first sortie remain one immediate commitment before any optional later sortie budget");
        var healActor = Unit(60, 10, hp: 4, movement: 3);
        var healField = Board([[1], [0]], [0, 1], [healActor], [Unit(61, 1, hp: 160, counter: false, value: 500)])
            with { AdaptivePlanning = true, PostAttackPlanning = true };
        var combatHeal = new TacticalCard(976001, 0, 0, healActor.Key, AiSpend.Enhancement, 1, 0, -1, 0, -1, 96,
            NO_CONSTRUCTION, NO_INSTALLATION, Repeatable: false, HealingProfile: new(96, false, true));
        healField = healField with { Cards = [combatHeal] };
        var healBattle = Best(healField, 0);
        Check(healBattle?.Sequence.Commands[0].Card == combatHeal
            && healBattle.Sequence.Commands.Skip(1).Any(c => c.Action == AiAction.Attack),
            "combat search restores a wounded unit's damage dice before firing when that beats attacking without supply");
        var healedResult = TacticalProposalProjection.Apply(healField, healBattle, new(healField, CancellationToken.None, 100000));
        Check(healedResult != null && healedResult.Money == healField.Money - combatHeal.Money
            && healField.Areas[0].Units[0].Hp == 4 && healField.Areas[0].Units[0].Movement == 3,
            "heal-and-fire projection pays once and leaves the original board HP AP and treasury untouched");
        Check(Best(healField with { Money = 0 }, 0).Sequence.Commands.All(c => c.Card != combatHeal),
            "combat supply is unavailable when its real cost cannot be paid");
        var spentHealer = healField with { Areas = healField.Areas.Select(a => a.Id == 0
            ? a with { Units = [healActor with { Movement = 0 }] } : a).ToArray() };
        Check(Best(spentHealer, 0) == null,
            "healing cannot invent an attack after all action points have been spent");
        var volley = Board([[1], [0]], [0, 1], [Unit(62, 12, movement: 3, value: 10)],
            [Unit(63, 8, hp: 500, value: 1000)]) with { AdaptivePlanning = true, PostAttackPlanning = true,
                Policy = healField.Policy with { CombatDepth = 4 } };
        var midHeal = combatHeal with { UnitKey = 62 };
        var volleyPlan = Best(volley with { Cards = [midHeal] }, 0);
        var volleyOrders = volleyPlan.Sequence.Commands.ToArray();
        int supplyIndex = Array.FindIndex(volleyOrders, c => c.Card == midHeal);
        Check(supplyIndex > 0 && volleyOrders.Take(supplyIndex).Any(c => c.Action == AiAction.Attack)
            && volleyOrders.Skip(supplyIndex + 1).Any(c => c.Action == AiAction.Attack),
            "combat search can fire first then supply wounded attackers and resume firing in the same plan");
        return checks;
    }
}
