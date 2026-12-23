using WC2.AI;

namespace WC2;

internal static class TacticalProtectionSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Unit protection: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int hp, int maximum, int attack, bool closeCounter = true)
        {
            var definition = new ArmyDef { id = 987000 + checked((int)key), name = "unrelated-custom-unit-" + key,
                hp = maximum, movement = 3, minAttack = attack, maxAttack = attack };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definition.combat.counter.range.minRange = closeCounter ? (ushort)0 : (ushort)1500;
            return new(key, 0, definition, hp, maximum, 3, true, 0, 0, 0, 0, 0, 200, 0, 0);
        }
        var fragile = Unit(1, 30, 100, 8, false);
        var shield = Unit(2, 300, 300, 3) with { Slot = 1 };
        var enemy = Unit(3, 200, 200, 8);
        var board = template with { Country = 0, Alliance = 1, AdaptivePlanning = true, PostAttackPlanning = true,
            PersistentPlanning = false, GarrisonReserved = [], Cards = [], ExpansionSites = null, EnemyProduction = [],
            Campaign = null, Operational = null, Money = 1000, Industry = 1000,
            Policy = new() { Workers = 1, CombatDepth = 0, ProtectionPlanningNodes = 8192 },
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "opponent", 2, DEFEAT_TYPE.LAND)],
            Areas = [new(0, 0, 1, true, false, false, 0, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, [1], [fragile, shield]),
                new(1, 0, 1, true, false, false, 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, [0, 2], []),
                new(2, 1, 2, true, false, false, 200, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, [1], [enemy])] };
        Check(!TacticalEscortPriority.HasCloseCounter(fragile) && TacticalEscortPriority.HasCloseCounter(shield)
            && TacticalEscortPriority.Need(fragile) > TacticalEscortPriority.Need(shield),
            "unrelated custom IDs receive protection needs from HP and the actual close-counter range");
        var modestCover = Unit(60, 60, 100, 3) with { Slot = 1 };
        var valuableFragile = Unit(61, 110, 120, 8, false) with { Value = 1 };
        var rankArea = board.Areas[0] with { Units = [valuableFragile, modestCover] };
        var rankBoard = board with { Areas = [rankArea, board.Areas[1], board.Areas[2]] };
        Check(TacticalPositioning.Guard(new(rankBoard, CancellationToken.None), rankArea, [])
            ?.Sequence?.Commands.Last().UnitKey == modestCover.Key,
            "final stack sorting places an available close-counter screen above each sub-120HP non-counter unit even when its HP score is lower");
        var protection = new TacticalProtectionPlanner(board, [30, 40, 0], CancellationToken.None);
        Check(protection.Proposals().Any(p => p.UnitKey == shield.Key && p.Sequence.Commands.Last().Action == AiAction.Front),
            "an exposed fragile front unit gets an existing durable unit placed in front before general idle cleanup");
        var move = new TacticalProposal(AiAction.Move, 0, 1, 0, fragile.Key, 100, "advance", Destination: 1);
        protection.BeginCoordination();
        var group = protection.Coordinate(move);
        Check(group.Sequence?.Commands.Count == 3 && group.Sequence.Commands[0].UnitKey == shield.Key
            && group.Sequence.Commands[1].UnitKey == fragile.Key && group.Sequence.Commands[2].Action == AiAction.Front,
            "a fragile land advance brings the durable screen first and finishes with that screen on top");
        var waitingAreas = (TacticalArea[])board.Areas.Clone();
        waitingAreas[0] = waitingAreas[0] with { Units = [fragile with { Active = false, Movement = 0 }, shield] };
        var shieldMove = move with { UnitKey = shield.Key, Slot = shield.Slot };
        var waiting = new TacticalProtectionPlanner(board with { Areas = waitingAreas }, [30, 40, 0], CancellationToken.None).Coordinate(shieldMove);
        Check(waiting.Sequence == null && waiting.Score < shieldMove.Score,
            "a screen leaving an immobile fragile unit pays exposure cost without inventing movement for the follower");
        var quiet = new TacticalProtectionPlanner(board, [0, 0, 0], CancellationToken.None);
        Check(!quiet.Proposals().Any() && quiet.Coordinate(move) == move, "quiet land movement needs no compulsory escort");
        var battle = move with { Sequence = new([new(AiAction.Move, 0, 1, fragile.Key, 1), new(AiAction.Attack, 1, 2, fragile.Key)]) };
        Check(new TacticalProtectionPlanner(board, [30, 40, 0], CancellationToken.None).Coordinate(battle) == battle,
            "protection does not replace an existing move-and-attack battle plan with a movement-only cohort");
        var reinforce = (TacticalArea[])board.Areas.Clone();
        reinforce[0] = reinforce[0] with { Units = [shield with { Slot = 0 }] };
        reinforce[1] = reinforce[1] with { Units = [fragile] };
        var reinforcementBoard = board with { Areas = reinforce };
        Check(new TacticalProtectionPlanner(reinforcementBoard, [0, 40, 0], CancellationToken.None).Proposals()
            .Any(p => p.Action == AiAction.Move && p.UnitKey == shield.Key && p.Destination == 1),
            "a nearby spare durable unit can reinforce an exposed fragile unit");
        reinforce[0] = reinforce[0] with { StrategicValue = 500 };
        Check(!new TacticalProtectionPlanner(board with { Areas = reinforce }, [0, 40, 0], CancellationToken.None).Proposals()
            .Any(p => p.Action == AiAction.Move && p.Source == 0), "protecting one unit does not strip a valuable area's last garrison");

        var adequate = Unit(31, 100, 100, 3) with { Slot = 1 };
        var localCover = (TacticalArea[])board.Areas.Clone();
        localCover[0] = localCover[0] with { Units = [fragile, adequate] };
        localCover[1] = localCover[1] with { Units = [shield with { Slot = 0 }] };
        var reachOverNeighbor = TacticalDefinitions.Copy(enemy.Definition);
        reachOverNeighbor.combat.attack.range.maxRange = 2000;
        reachOverNeighbor.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        localCover[2] = localCover[2] with { Units = [enemy with { Definition = reachOverNeighbor }] };
        var localBoard = board with { Areas = localCover };
        var restoreCover = new TacticalProtectionPlanner(localBoard, [30, 0, 0], CancellationToken.None).Proposals().ToArray();
        Check(restoreCover.Any(p => p.UnitKey == adequate.Key && p.Action == AiAction.Front)
            && !restoreCover.Any(p => p.Source == 1 && p.Destination == 0),
            "restore an adequate local screen after firing rather than importing a stronger neighbor as a second escort");
        localCover[0] = localCover[0] with { Units = [adequate with { Slot = 0 }, fragile with { Slot = 1 }] };
        Check(!new TacticalProtectionPlanner(board with { Areas = localCover }, [30, 0, 0], CancellationToken.None).Proposals().Any(),
            "a fragile unit with enough existing protection does not attract another heavy escort");
        localCover[0] = localCover[0] with { Units = [shield with { Slot = 0 }, adequate, fragile with { Slot = 2 }] };
        localCover[1] = localCover[1] with { Units = [] };
        var surplus = new TacticalProtectionPlanner(board with { Areas = localCover }, [30, 40, 0], CancellationToken.None);
        Check(surplus.Coordinate(shieldMove) == shieldMove,
            "a strong unit can leave freely when the remaining local screen already covers the expected threat");
        var economicalGroup = new TacticalProtectionPlanner(board with { Areas = localCover }, [30, 40, 0], CancellationToken.None).Coordinate(move);
        Check(economicalGroup.Sequence?.Commands.First().UnitKey == adequate.Key,
            "a fragile advance uses the lower-opportunity adequate escort and leaves the stronger combat unit available");

        var guard = Unit(10, 400, 400, 1);
        var coverBoard = board with { Areas = [board.Areas[0] with { Units = [adequate with { Slot = 0 }, fragile with { Slot = 1 }] },
            board.Areas[1], localCover[2]] };
        var lastCoverMove = new TacticalCommand(AiAction.Move, 0, 1, adequate.Key, 1);
        Check(!TacticalCoverGuard.Allows(coverBoard, [lastCoverMove], CancellationToken.None),
            "a multi-step planner cannot move the last screen away from a threatened low-HP unit without close counters");
        Check(!TacticalCoverGuard.Allows(coverBoard, [lastCoverMove with { Destination = -1 }], CancellationToken.None),
            "a direct adjacent move without an explicit long-route destination obeys the same last-screen check");
        Check(TacticalCoverGuard.Allows(coverBoard, [lastCoverMove, new(AiAction.Move, 0, 1, fragile.Key, 1)], CancellationToken.None),
            "the last-screen guard still allows the screen and vulnerable unit to relocate together");
        var extraCover = coverBoard with { Areas = coverBoard.Areas.Select(a => a.Id == 0 ? a with { Units = a.Units.Append(shield).ToArray() } : a).ToArray() };
        Check(TacticalCoverGuard.Allows(extraCover, [lastCoverMove], CancellationToken.None),
            "one remaining adequate screen releases surplus armor instead of reserving two tanks");
        var harmless = coverBoard with { Areas = coverBoard.Areas.Select(a => a.Id == 2 ? a with { Units = [] } : a).ToArray() };
        Check(TacticalCoverGuard.Allows(harmless, [lastCoverMove], CancellationToken.None),
            "an unthreatened low-HP unit does not immobilize an escort in a safe rear area");
        var born = new TacticalCard(987100, 0, 0, -1, AiSpend.Reinforcement, 1, 0, adequate.Definition.id, 1, -1, 0,
            NO_CONSTRUCTION, NO_INSTALLATION, Recruit: adequate);
        Check(TacticalCoverGuard.Allows(coverBoard, [new(AiAction.Card, 0, 0, -1, Card: born, ProducesUnitKey: -310), lastCoverMove], CancellationToken.None),
            "a real replacement recruit in the sequence can relieve the previous last screen");
        var temporaryReplacement = TacticalProposalProjection.Apply(coverBoard,
            new(AiAction.Card, 0, 0, 0, -1, 1, "temporary replacement", born,
                Sequence: new([new(AiAction.Card, 0, 0, -1, Card: born, ProducesUnitKey: -310), new(AiAction.Move, 0, 1, -310, 1)])),
            new(coverBoard, CancellationToken.None));
        Check(!TacticalCoverGuard.Allows(temporaryReplacement, [lastCoverMove], CancellationToken.None),
            "a replacement that has actually left cannot masquerade as a retained screen");
        TacticalCommand[] bothLeave = [lastCoverMove, new(AiAction.Move, 0, 1, shield.Key, 1)];
        Check(TacticalCoverGuard.Allows(extraCover, bothLeave, CancellationToken.None),
            "the first of two departing screens is allowed without checking or buying a replacement for the later departure");
        var afterFirst = TacticalProposalProjection.Apply(extraCover,
            new(AiAction.Move, 0, 1, 0, adequate.Key, 100, "first screen leaves", Destination: 1,
                Sequence: new([lastCoverMove])), new(extraCover, CancellationToken.None));
        Check(!TacticalCoverGuard.Allows(afterFirst, [bothLeave[1]], CancellationToken.None),
            "only the actual last screen is checked after the earlier departure has settled");
        var healthyNoCounter = Unit(80, 100, 100, 8, false);
        var weakCounter = Unit(81, 10, 100, 3);
        var noOtherCounter = coverBoard with { Areas = coverBoard.Areas.Select(a => a.Id == 0
            ? a with { Units = [weakCounter, fragile with { Slot = 1 }, healthyNoCounter with { Slot = 2 }] } : a).ToArray() };
        Check(!TacticalCoverGuard.Screen(healthyNoCounter, fragile) && TacticalCoverGuard.Screen(weakCounter, fragile),
            "small non-counter HP cannot replace a close counter merely by exceeding the protected unit HP");
        Check(!TacticalCoverGuard.Allows(noOtherCounter, [new(AiAction.Move, 0, 1, weakCounter.Key, 1)], CancellationToken.None),
            "the last close-counter unit cannot leave a low-HP gun behind other high-HP units that also lack close counters");
        var healthyProtected = noOtherCounter with { Areas = noOtherCounter.Areas.Select(a => a.Id == 0
            ? a with { Units = a.Units.Select(u => u.Key == fragile.Key ? u with { Hp = u.MaxHp } : u).ToArray() } : a).ToArray() };
        Check(!TacticalCoverGuard.Allows(healthyProtected, [new(AiAction.Move, 0, 1, weakCounter.Key, 1)], CancellationToken.None),
            "full health above the old absolute threshold does not exempt a unit lacking close counters from last-screen protection");
        var anotherCounter = noOtherCounter with { Areas = noOtherCounter.Areas.Select(a => a.Id == 0
            ? a with { Units = [adequate, fragile with { Slot = 1 }, weakCounter with { Slot = 2 }] } : a).ToArray() };
        Check(TacticalCoverGuard.Allows(anotherCounter, [lastCoverMove], CancellationToken.None),
            "even a low-HP surviving close-counter unit means the departing unit is not the last screen");
        var originalMove = new TacticalProposal(AiAction.Move, 0, 1, 0, adequate.Key, 100, "release an escort", Destination: 1);
        var reliefBoard = coverBoard with { Cards = [], CoverRecruits = [born], Money = 10, Industry = 10 };
        var relief = new TacticalCoverReliefPlanner(reliefBoard, new(), CancellationToken.None).Relieve(originalMove);
        Check(relief.Action == AiAction.Card && relief.Sequence.Commands[0].Card.Id == born.Id
            && relief.Sequence.Commands[1].Action == AiAction.Front && relief.Sequence.Commands.Last() == lastCoverMove
            && TacticalCoverGuard.Allows(reliefBoard, relief.Sequence.Commands, CancellationToken.None),
            "affordable native cover recruitment is prepended before moving the previous last escort");
        var invalidReplacement = born with { Id = 987101, Recruit = healthyNoCounter };
        Check(new TacticalCoverReliefPlanner(reliefBoard with { CoverRecruits = [invalidReplacement] }, new(), CancellationToken.None)
            .Relieve(originalMove) == originalMove,
            "a non-counter recruit below the absolute HP cover threshold cannot be bought as a replacement screen");
        var leaveWeak = new TacticalProposal(AiAction.Move, 0, 1, 0, weakCounter.Key, 100, "last close counter leaves", Destination: 1);
        var cheaperWeakReplacement = born with { Id = 987102, Recruit = weakCounter with { Key = 82 } };
        var weakRelief = new TacticalCoverReliefPlanner(noOtherCounter with { Cards = [], CoverRecruits = [cheaperWeakReplacement] }, new(), CancellationToken.None)
            .Relieve(leaveWeak);
        Check(weakRelief.Action == AiAction.Card && weakRelief.Card.Id == cheaperWeakReplacement.Id,
            "a legal close-counter replacement can relieve the last screen without an arbitrary HP ratio requirement");
        Check(new TacticalCoverReliefPlanner(reliefBoard with { Money = 0 }, new(), CancellationToken.None).Relieve(originalMove) == originalMove,
            "insufficient treasury cannot invent a replacement or release the last escort");
        var crowded = reliefBoard with { Areas = reliefBoard.Areas.Select(a => a.Id == 0
            ? a with { Units = a.Units.Concat(Enumerable.Range(50, AREA_RENDER_ARMY_LIMIT - a.Units.Length)
                .Select(key => fragile with { Key = key })).ToArray() } : a).ToArray() };
        Check(new TacticalCoverReliefPlanner(crowded, new(), CancellationToken.None).Relieve(originalMove) == originalMove,
            "a full source stack cannot recruit a fictional replacement into a nonexistent slot");
        var fortBoard = board with { AdaptivePlanning = false, Areas = [
            board.Areas[0] with { Units = [guard], Neighbors = [1, 2, 3] },
            board.Areas[2] with { Id = 1, X = 100, Neighbors = [0], Units = [enemy] },
            board.Areas[2] with { Id = 2, X = 0, Y = 100, Neighbors = [0], Units = [enemy with { Key = 4 }] },
            board.Areas[2] with { Id = 3, X = -100, Neighbors = [0], Units = [enemy with { Key = 5 }] }] };
        var trench = new TacticalCard(987001, 0, 0, -1, AiSpend.Fortification, 10, 0, -1, 0, -1, 0, NO_CONSTRUCTION, ENTRENCHMENT);
        var fort = trench with { Id = 987002, Installation = FORT };
        var fortification = new TacticalFortificationAssessment(fortBoard, CancellationToken.None);
        double trenchValue = fortification.Score(fortBoard.Areas[0], trench, 120);
        Check(trenchValue > 85 && trenchValue > fortification.Score(fortBoard.Areas[0], fort, 120),
            "multiple attackers unable to cross trenches produce uncapped marginal defensive value rather than a permanently low generic score");
        var crossing = TacticalDefinitions.Copy(enemy.Definition);
        crossing.combat.traits |= ARMY_COMBAT_TRAIT_CROSS_ENTRENCHMENT;
        var crossingAreas = fortBoard.Areas.Select(a => a.Id == 0 ? a : a with
            { Units = a.Units.Select(u => u with { Definition = crossing }).ToArray() }).ToArray();
        Check(new TacticalFortificationAssessment(fortBoard with { Areas = crossingAreas }, CancellationToken.None)
            .Score(crossingAreas[0], trench, 120) < trenchValue,
            "enemy cross-entrenchment capability reduces the trench's actual attack-stopping benefit");
        var cannotHit = TacticalDefinitions.Copy(enemy.Definition); cannotHit.movement = 1;
        cannotHit.combat.attack.range.minRange = cannotHit.combat.attack.range.maxRange = 2000;
        var blindAreas = fortBoard.Areas.Select(a => a.Id == 0 ? a : a with
            { Units = a.Units.Select(u => u with { Definition = cannotHit, Movement = 1 }).ToArray() }).ToArray();
        Check(new TacticalFortificationAssessment(fortBoard with { Areas = blindAreas }, CancellationToken.None)
            .Score(blindAreas[0], trench, 10000) == 0,
            "high aggregate danger alone does not buy protection against enemies that cannot actually hit this tile");
        Check(ActionMovementRules.AttackOpportunities(enemy.Definition.combat.attack, 0, ENTRENCHMENT, 3) == 1
            && ActionMovementRules.AttackOpportunities(enemy.Definition.combat.attack, ARMY_COMBAT_TRAIT_CROSS_ENTRENCHMENT, ENTRENCHMENT, 3) == 3,
            "planning attack opportunities obey the same trench exhaustion rule as actual attacks");
        var plainRecruit = new TacticalCard(987003, 0, 0, -1, AiSpend.Reinforcement, 20, 0,
            enemy.Definition.id, 100, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: enemy);
        var crossRecruit = plainRecruit with { Id = 987004, Recruit = enemy with { Definition = crossing } };
        var trenchTarget = board with { Areas = [board.Areas[0] with { Neighbors = [1], Units = [guard] },
            board.Areas[2] with { Id = 1, Neighbors = [0], Installation = ENTRENCHMENT, Units = [guard with { Key = 20 }] }] };
        var procurement = new TacticalProcurement(trenchTarget, [100, 0], CancellationToken.None);
        Check(procurement.RecruitValue(crossRecruit) > procurement.RecruitValue(plainRecruit),
            "recruitment explicitly values useful follow-up attacks when only one otherwise identical unit can cross trenches");
        return checks;
    }
}
