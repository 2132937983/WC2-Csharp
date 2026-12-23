using WC2.AI;

namespace WC2;

internal static class TacticalConvoySelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Convoy coordination: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, bool navy = false, bool ranged = false)
        {
            var def = new ArmyDef { id = 92000 + checked((int)key), hp = navy ? 400 : 100, movement = 3,
                minAttack = 6, maxAttack = 6, isNavy = navy };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            def.combat.attack.range.shape = COMBAT_RANGE_GRAPH;
            def.combat.attack.range.minRange = ranged ? (ushort)1500 : (ushort)0;
            def.combat.attack.range.maxRange = ranged ? (ushort)2000 : (ushort)1000;
            return new(key, 0, def, def.hp, def.hp, 3, true, navy ? 0 : 1 << (int)CARRIER,
                0, 0, 0, 0, 100, 350, 0);
        }
        var ship = Unit(1, navy: true);
        var passenger = Unit(2);
        var defender = Unit(3);
        var rocket = Unit(4, ranged: true);
        var customLongFire = Unit(9);
        customLongFire.Definition.combat.attack.range.shape = COMBAT_RANGE_CIRCLE;
        customLongFire.Definition.combat.attack.range.maxRange = 2000;
        Check(TacticalAmphibiousRoles.FireSupport(customLongFire),
            "a custom long-radius unit with an unrelated army ID also receives the ranged support role");
        var areas = Enumerable.Range(0, 7).Select(id => new TacticalArea(id, id == 6 ? 1 : 0,
            id == 6 ? 2 : 1, true, id is > 0 and < 6, false, id * 100, 0, NORMAL, NO_INSTALLATION,
            0, 0, 0, new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 7).ToArray(),
            id == 0 ? [Unit(5)] : id == 1 ? [ship] : id == 4 ? [passenger] : id == 6 ? [defender] : [])).ToArray();
        var board = template with { Country = 0, Alliance = 1, Areas = areas, Turn = 1,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND, 300), new(1, "enemy", 2, DEFEAT_TYPE.LAND, 100)],
            Money = 1000, Industry = 1000, MoneyIncome = 300, IndustryIncome = 0,
            PostAttackPlanning = true, PersistentPlanning = true, Cards = [], TransportCards = [], LandingCosts = [],
            CampaignState = new() { Operations = [new(AiOperationKind.Landing, 0, 6, 0, 0, 5, 100)] },
            Policy = template.Policy with { Workers = 1, CombatDepth = 0 } };
        TacticalSnapshot Prepare(TacticalSnapshot b)
        {
            b = b with { Maritime = TacticalMaritimeCampaign.Assess(b, CancellationToken.None) };
            return b with { Campaign = new(b, CancellationToken.None) };
        }
        board = Prepare(board);
        var coordinator = new TacticalConvoyPlanner(new(board, CancellationToken.None));
        Check(coordinator.Proposals.Any(p => p.Sequence.Commands.Any(c => c.UnitKey == ship.Key && c.Destination == 2)),
            "a rear warship more than the old local screening radius away receives a real route toward the waiting transports");
        var runAhead = new TacticalProposal(AiAction.Move, 4, 5, 0, passenger.Key, 99999, "run ahead", Destination: 5);
        Check(!coordinator.Allows(runAhead),
            "unrelated transport movement cannot run ahead while its assigned escort is approaching");
        var root = TacticalPlanner.Plan(board, new(), CancellationToken.None);
        Check(root.Proposals.First().CoordinatedConvoy && root.Proposals.First().OperationPriority == 1
            && root.Proposals.First().Sequence.Commands.Any(c => c.UnitKey == ship.Key && c.Destination == 2),
            "actual root selection moves the rear escort before optional independent sailing");
        var resting = Prepare(board with { Areas = areas.Select(a => a.Id == 1 ? a with { Units = [] }
            : a.Id == 2 ? a with { Units = [ship with { Active = false, Movement = 0 }] } : a).ToArray() });
        var wait = new TacticalConvoyPlanner(new(resting, CancellationToken.None));
        Check(wait.Proposals.Any(p => p.Action == AiAction.Hold && p.UnitKey == passenger.Key) && !wait.Allows(runAhead),
            "after the escort spends its sea step the transport waits rather than undoing coordination later in the same turn");
        var joined = Prepare(board with { Areas = areas.Select(a => a.Id == 1 ? a with { Units = [] }
            : a.Id == 4 ? a with { Units = [ship, passenger with { Slot = 1 }] } : a).ToArray() });
        var joint = new TacticalConvoyPlanner(new(joined, CancellationToken.None)).Proposals
            .First(p => p.Reason.Contains("assembled"));
        Check(joint.Sequence.Commands.Count(c => c.Action == AiAction.Move && c.Destination == 5) == 2,
            "an assembled escort and assault transport advance together on the next sea step");
        var onePoint = joined with { Areas = joined.Areas.Select(a => a.Id == 4
            ? a with { Units = a.Units.Select(u => u.Key == ship.Key ? u with { Movement = 1 } : u).ToArray() } : a).ToArray() };
        var committedEscort = new TacticalConvoyPlanner(new(onePoint, CancellationToken.None, 100000));
        Check(!committedEscort.Allows(new(AiAction.Attack, 4, 6, 0, ship.Key, 99999, "unrelated naval fire")),
            "an escort with a legal forward convoy move reserves its last action point instead of firing and stranding the transports");
        Check(!new TacticalConvoyPlanner(new(joined, CancellationToken.None, 100000)).Allows(
            new(AiAction.Attack, 4, 6, 0, ship.Key, 99999, "repeated naval fire", Sequence:
                new(Enumerable.Range(0, ship.Movement).Select(_ => new TacticalCommand(AiAction.Attack, 4, 6, ship.Key))))),
            "the escort action-point reservation accounts for all shots in a combined combat sequence");
        var stalled = onePoint with { Areas = onePoint.Areas.Select(a => a.Id == 5
            ? a with { Owner = 1, Alliance = 2, Units = [defender] } : a).ToArray() };
        Check(new TacticalConvoyPlanner(new(stalled, CancellationToken.None, 100000))
            .Allows(new(AiAction.Attack, 4, 5, 0, ship.Key, 100, "clear actual obstruction")),
            "a blocked convoy still releases naval action points for clearing the actual route obstruction");
        var clearanceBoard = stalled with { AdaptivePlanning = true, Topology = null, Campaign = null, CampaignState = null,
            Maritime = null, LandingAccess = null, Areas = stalled.Areas.Select(a => a.Id == 5
            ? a with { Units = [defender with { Hp = 1 }] } : a.Id == 6 ? a with { Units = [] }
            : a.Id == 4 ? a with { Neighbors = [3,5,2] } : a.Id == 2 ? a with { Neighbors = [4,6] } : a).ToArray() };
        var steps = Enumerable.Repeat(-1, clearanceBoard.Areas.Length).ToArray(); steps[4] = 5; steps[5] = 6;
        var depth = Enumerable.Repeat(TacticalLandingClusters.Far, clearanceBoard.Areas.Length).ToArray();
        depth[4] = 2; depth[5] = 1; depth[2] = 1; depth[6] = 0;
        clearanceBoard = clearanceBoard with { LandingRegion = new([6], [], Clusters:
            [new TacticalLandingCluster([4], [], [4], depth, [6], depth, nextSteps: steps)]) };
        var clearance = new TacticalProposal(AiAction.Attack, 4, 5, 0, ship.Key, 100, "kill route blocker");
        var detourEscort = new TacticalConvoyPlanner(new(clearanceBoard, CancellationToken.None, 100000));
        Check(detourEscort.Proposals.Any(p => TacticalCoverGuard.Commands(p).Any(c => c.Action == AiAction.Move
                && c.UnitKey == ship.Key && c.Destination == 2))
            && !detourEscort.Allows(clearance with { Target = 6 }),
            "the regression really reserves the escort's last AP for a legal alternative route and rejects unrelated fire: "
                + string.Join(";", detourEscort.Proposals.Select(p => p.Reason + "->" + p.Destination)));
        Check(detourEscort.Allows(clearance)
            && TacticalProposalProjection.Apply(clearanceBoard, clearance, new(clearanceBoard, CancellationToken.None, 100000))
                ?.Areas[5].Owner == clearanceBoard.Country,
            "a last-AP kill opens the selected sea route even while an alternative convoy move is available");
        var partialWave = joined with { AdaptivePlanning = true, Areas = joined.Areas.Select(a => a.Id == 4
            ? a with { Units = [ship, passenger with { Slot = 1 }, passenger with { Key = 24, Slot = 2, Active = false, Movement = 0 }] }
            : a.Id == 6 ? a with { Units = [] } : a).ToArray() };
        Check(new TacticalConvoyPlanner(new(partialWave, CancellationToken.None, 100000)).Proposals.Any(p =>
                p.Sequence.Commands.Any(c => c.UnitKey == ship.Key && c.Action == AiAction.Move)
                && p.Sequence.Commands.Any(c => c.UnitKey == passenger.Key && c.Action == AiAction.Move)
                && p.Sequence.Commands.All(c => c.UnitKey != 24)),
            "a spent passenger does not prevent ready assault troops and their escort from advancing safely");
        var spearhead = passenger with { Key = 25, Slot = 2, Hp = 160, MaxHp = 160,
            Definition = TacticalDefinitions.Copy(passenger.Definition) };
        spearhead.Definition.minAttack = spearhead.Definition.maxAttack = 30;
        var limitedWave = partialWave with { Areas = partialWave.Areas.Select(a => a.Id == 4
            ? a with { Units = [ship, passenger with { Slot = 1 }, spearhead] }
            : a.Id == 5 ? a with { Units = [passenger with { Key = 26 }, passenger with { Key = 27, Slot = 1 }] } : a).ToArray() };
        var limitedMove = new TacticalConvoyPlanner(new(limitedWave, CancellationToken.None, 100000)).Proposals
            .FirstOrDefault(p => p.Reason.Contains("assembled"));
        Check(limitedMove != null && limitedMove.Destination == 5
            && limitedMove.Sequence.Commands.Any(c => c.Action == AiAction.Move && c.UnitKey == spearhead.Key)
            && limitedMove.Sequence.Commands.All(c => c.UnitKey != passenger.Key)
            && TacticalProposalProjection.Apply(limitedWave, limitedMove, new(limitedWave, CancellationToken.None, 100000)) != null,
            "a capacity-limited forward wave admits its stronger high-HP assault unit first and leaves safe rear troops for a later batch");
        var loneFleet = Prepare(board with { Areas = areas.Select(a => a.Id == 4 ? a with { Units = [] } : a).ToArray() });
        Check(new TacticalConvoyPlanner(new(loneFleet, CancellationToken.None)).Proposals.Any(p => p.UnitKey == ship.Key
            && p.Reason.Contains("rear warship") && p.Destination == 2),
            "a strong rear fleet without a nearby transport still deploys toward the naval landing front");
        Check(!new TacticalConvoyPlanner(new(board with { PersistentPlanning = false }, CancellationToken.None)).Proposals.Any(),
            "v3 receives neither escort assignments nor v4 movement restrictions");

        // With no committed landing, friendly-front reinforcement is a real
        // transport mission, not just a rendezvous followed by a different route.
        var homeAreas = areas.Append(areas[6] with { Id = 7, Neighbors = [0], Units = [defender] })
            .Select(a => a.Id == 0 ? a with { Neighbors = [1, 7] }
                : a.Id == 1 ? a with { Units = [] }
                : a.Id == 4 ? a with { Units = [ship, passenger with { Slot = 1 }] }
                : a.Id == 6 ? a with { Units = [] } : a).ToArray();
        var home = board with { Areas = homeAreas, Campaign = null, CampaignState = new(), Maritime = null };
        var homeRules = new TacticalRules(home, CancellationToken.None, 100000);
        var homeRoutes = new TacticalSeaRoutes(homeRules, new double[8]);
        Check(homeRoutes.Find(homeAreas[4], passenger) is { First: 5, Landing: 6, Friendly: false }
            && homeRoutes.FindTransport(homeAreas[4], passenger) is { First: 3, Landing: 0, Friendly: true },
            "an optional friendly-front reinforcement route remains distinct from the generic enemy-coast route");
        Check(new TacticalConvoyPlanner(new(home, CancellationToken.None)).Proposals.Any(p =>
            p.Reason.Contains("assembled") && p.Destination == 3),
            "the assembled convoy follows the transport's friendly-coast mission instead of reversing toward another enemy coast");
        var returnBoard = home;
        for (int step = 0; step < 4; step++)
        {
            var transportRules = new TacticalRules(returnBoard, CancellationToken.None, 100000);
            var transport = TacticalTransportPlanner.Plan(transportRules,
                returnBoard.Areas.Where(a => a.Owner == returnBoard.Country), new double[8], new()).First();
            var returnConvoy = new TacticalConvoyPlanner(new(returnBoard, CancellationToken.None, 100000));
            var proposal = returnConvoy.Proposals.FirstOrDefault(p => p.Reason.Contains("assembled")) ?? transport;
            Check(returnConvoy.Allows(proposal), "friendly-return step " + step + " is accepted by convoy coordination");
            returnBoard = TacticalProposalProjection.Apply(returnBoard, proposal,
                new(returnBoard, CancellationToken.None, 100000));
            Check(returnBoard != null, "friendly-return step " + step + " is executable under real movement and capacity rules");
            returnBoard = returnBoard with { Areas = returnBoard.Areas.Select(a => a with
            {
                Units = a.Units.Select(u => u with { Active = true, Movement = 3 }).ToArray()
            }).ToArray() };
        }
        Check(returnBoard.Areas[0].Units.Any(u => u.Key == passenger.Key)
            && returnBoard.Areas[1].Units.Any(u => u.Key == ship.Key),
            "the transport reaches friendly land across successive turns while its naval escort remains at sea");
        var atHome = home with { Areas = home.Areas.Select(a => a.Id == 4 ? a with { Units = [] }
            : a.Id == 1 ? a with { Units = [ship with { Active = false, Movement = 0 }, passenger] } : a).ToArray() };
        Check(!new TacticalConvoyPlanner(new(atHome, CancellationToken.None)).Proposals.Any(p =>
                p.Action == AiAction.Hold && p.UnitKey == passenger.Key)
            && TacticalTransportPlanner.Plan(new(atHome, CancellationToken.None), atHome.Areas,
                new double[8], new()).Any(p => p.UnitKey == passenger.Key && p.Destination == 0),
            "an adjacent friendly landing does not wait for an exhausted escort or force the ship ashore: "
                + string.Join(";", TacticalTransportPlanner.Plan(new(atHome, CancellationToken.None), atHome.Areas,
                    new double[8], new()).Select(p => $"{p.Action}:u={p.UnitKey}:{p.Target}/{p.Destination}:{p.Reason}")));
        var crowdedAreas = home.Areas.Append(home.Areas[2] with { Id = 8, Neighbors = [4, 2], Units = [] })
            .Select(a => a.Id == 2 ? a with { Neighbors = [1, 3, 8] }
                : a.Id == 3 ? a with { Units = [passenger with { Key = 23 }] }
                : a.Id == 4 ? a with { Neighbors = [3, 5, 8], Units = [ship,
                    passenger with { Key = 20, Slot = 1 }, passenger with { Key = 21, Slot = 2 },
                    passenger with { Key = 22, Slot = 3 }] } : a).ToArray();
        var crowded = home with { Areas = crowdedAreas };
        var detour = new TacticalConvoyPlanner(new(crowded, CancellationToken.None, 100000)).Proposals
            .FirstOrDefault(p => p.Reason.Contains("assembled"));
        Check(detour != null && detour.Destination is 3 or 8
            && detour.Sequence.Commands.Count(c => c.Action == AiAction.Move) is >= 2 and <= 4
            && TacticalProposalProjection.Apply(crowded, detour, new(crowded, CancellationToken.None, 100000)) != null,
            "a crowded convoy uses a legal capacity-limited wave or a forward detour toward the same friendly coast");
        var deadEnd = crowded with { Areas = crowded.Areas.Select(a => a.Id == 2 ? a with { Neighbors = [1, 3] }
            : a.Id == 3 ? a with { Units = [passenger with { Key = 24 }, passenger with { Key = 25, Slot = 1 },
                passenger with { Key = 26, Slot = 2 }] }
            : a.Id == 4 ? a with { Units = [ship, passenger] }
            : a.Id == 8 ? a with { Neighbors = [4] } : a).ToArray() };
        Check(!new TacticalConvoyPlanner(new(deadEnd, CancellationToken.None, 100000)).Proposals
            .Any(p => p.Reason.Contains("assembled")),
            "a blocked escort does not call a dead-end move a detour by routing straight back through its source");
        var safeRear = home with { AdaptivePlanning = true, Areas = home.Areas.Select(a => a.Id == 1
            ? a with { Units = [ship with { Active = false, Movement = 0 }] }
            : a.Id == 4 ? a with { Units = [passenger] } : a).ToArray() };
        var safeProgress = new TacticalConvoyPlanner(new(safeRear, CancellationToken.None, 100000)).Proposals
            .FirstOrDefault(p => p.Reason.Contains("safe rear transports"));
        Check(safeProgress?.Destination == 3
            && TacticalProposalProjection.Apply(safeRear, safeProgress, new(safeRear, CancellationToken.None, 100000)) != null,
            "v5 rear transports take a verified safe mission step instead of waiting for a distant exhausted escort");
        Check(new TacticalSeaRoutes(new(safeRear, CancellationToken.None, 100000), Enumerable.Repeat(10000d,8).ToArray())
            .FindTransport(safeRear.Areas[4],passenger) is { First: 3, Friendly: true },
            "abstract regional firepower cannot veto a v5 sea route whose actual next stop is safe");
        var safeWithScreen = safeRear with { Areas = safeRear.Areas.Select(a => a.Id == 1
            ? a with { Units = [] } : a.Id == 4 ? a with { Units = [ship with { Movement = 0, Active = false }, passenger] } : a).ToArray() };
        var independent = new TacticalProposal(AiAction.Move, 4, 3, 1, passenger.Key, 100, "verified safe passage", Destination: 3,
            Sequence: new([new(AiAction.Move, 4, 3, passenger.Key, 3)]));
        var waitingScreen = new TacticalConvoyPlanner(new(safeWithScreen, CancellationToken.None, 100000));
        Check(waitingScreen.Allows(independent)
            && TacticalLandingScreenPlanner.FilterGroups([independent], safeWithScreen, null, new double[8]).Any(),
            "safe transports can progress past both convoy and grouping guards while their exhausted screen stays with the source");
        Check(!TacticalLandingScreenPlanner.FilterGroups([independent with { UnitKey = ship.Key,
            Sequence = new([new(AiAction.Move, 4, 3, ship.Key, 3)]) }], safeWithScreen, null, new double[8]).Any(),
            "safe independent transport passage does not release the real screen away from passengers");
        var rearEscort = safeRear with { Areas = safeRear.Areas.Select(a => a.Id == 1 ? a with { Units = [] }
            : a.Id == 5 ? a with { Units = [ship] } : a).ToArray() };
        Check(new TacticalConvoyPlanner(new(rearEscort,CancellationToken.None,100000)).Proposals.Any(p =>
                p.UnitKey == passenger.Key && p.Destination == 3 && p.Reason.Contains("safe rear transports")),
            "an immediately available escort behind the route does not pull safe transports backward from their coast objective");
        var strongerPassenger = passenger with { Hp = 200, MaxHp = 200 };
        var lightScreen = safeWithScreen with { Areas = safeWithScreen.Areas.Select(a => a.Id == 4
            ? a with { Units = [ship with { Hp = 40, Active = false, Movement = 0 }, strongerPassenger,
                rocket with { Hp = 35, Slot = 2 }] } : a).ToArray() };
        Check(TacticalLandingScreenPlanner.FilterGroups([independent],lightScreen,null,new double[8]).Any(),
            "a strong transported tank is not mistaken for the naval screen that remains beside another passenger");
        var threatShip = Unit(40, navy: true);
        threatShip.Definition.minAttack = threatShip.Definition.maxAttack = 40;
        threatShip.Definition.combat.attack.range.maxRange = 3000;
        var unsafeRear = safeRear with { Areas = safeRear.Areas.Select(a => a.Id == 5
            ? a with { Owner = 1, Alliance = 2, Units = [threatShip] } : a).ToArray() };
        Check(!new TacticalConvoyPlanner(new(unsafeRear, CancellationToken.None, 100000)).Proposals
            .Any(p => p.Reason.Contains("safe rear transports")),
            "a real naval threat still prevents unsupported rear-transport progress");
        Check(new TacticalSeaRoutes(new(unsafeRear,CancellationToken.None,100000),new double[8])
            .FindTransport(unsafeRear.Areas[4],passenger)==null,
            "a zero abstract pressure estimate cannot hide actual damage on a v5 transport's next sea stop");

        var fragile = passenger with { Key = 10, Hp = 15 };
        var healthy = passenger with { Hp = 300, MaxHp = 300 };
        var competing = Prepare(board with { Areas = areas.Select(a => a.Id == 3 ? a with { Units = [fragile] }
            : a.Id == 4 ? a with { Units = [healthy] } : a).ToArray() });
        var allocation = new TacticalConvoyPlanner(new(competing, CancellationToken.None));
        Check(allocation.Proposals.Any(p => p.ConvoyRendezvous == 3)
            && !allocation.Allows(new(AiAction.Move, 3, 4, 0, fragile.Key, 999, "fragile runs ahead", Destination: 4))
            && allocation.Allows(runAhead),
            "one scarce escort is assigned to fragile troops before a healthier group closer to the landing point");
        Check(TacticalEscortPriority.Need(fragile) > TacticalEscortPriority.Need(healthy)
            && TacticalEscortPriority.Need(passenger, 200) > TacticalEscortPriority.Need(passenger),
            "escort need follows remaining survivability wounds and actual incoming fire rather than protected HP totals");
        var woundedCommander = rocket with { Hp = 400, MaxHp = 1500, Cards = rocket.Cards | (1 << (int)COMMANDER) };
        Check(TacticalEscortPriority.Need(rocket with { Hp = 100, MaxHp = 100 }) > TacticalEscortPriority.Need(woundedCommander),
            "a full-health low-absolute-HP support unit takes escort priority over a wounded but still high-HP commander support ship");
        var robustSupport = rocket with { Hp = 250, MaxHp = 300 };
        Check(TacticalEscortPriority.CanOperateUnescorted(robustSupport, ship, 0)
            && !TacticalEscortPriority.CanOperateUnescorted(robustSupport, ship, 1)
            && !TacticalEscortPriority.CanOperateUnescorted(rocket, ship, 0)
            && !TacticalEscortPriority.CanOperateUnescorted(healthy, ship, 0),
            "only unthreatened support above sixty percent of the candidate shield HP may waive escort");
        var released = Prepare(competing with { Areas = competing.Areas.Select(a => a.Id == 1 ? a with { Units = [] }
            : a.Id == 4 ? a with { Units = [ship, robustSupport with { Slot = 1 }] } : a).ToArray() });
        // Isolate escort allocation from the separate no-recall rule at a locked beach.
        released = released with { Campaign = null };
        var freed = new TacticalConvoyPlanner(new(released, CancellationToken.None));
        Check(freed.Proposals.Any(p => p.ConvoyRendezvous == 4
            && p.Sequence.Commands.Any(c => c.UnitKey == fragile.Key && c.Destination == 4)),
            "a shield beside safe robust support is freed to protect a fragile assault transport");
        var exposed = new TacticalConvoyPlanner(new(released, CancellationToken.None), pressure: [0, 0, 0, 0, 100, 0, 0]);
        Check(!exposed.Proposals.Any(p => p.ConvoyRendezvous == 3
            && p.Sequence.Commands.Any(c => c.UnitKey == ship.Key && c.Destination == 3)),
            "actual enemy exposure keeps robust support from releasing its local shield");
        var localComparison = Prepare(released with { Areas = released.Areas.Select(a => a.Id == 1
            ? a with { Units = [ship with { Key = 40, Hp = 1000, MaxHp = 1000 }] }
            : a.Id == 3 ? a with { Units = [] } : a).ToArray() });
        Check(new TacticalConvoyPlanner(new(localComparison, CancellationToken.None)).Allows(
            new(AiAction.Move, 4, 5, 0, ship.Key, 999, "release local shield", Destination: 5)),
            "support exemption compares its actual local shield rather than an unrelated stronger rear warship");
        var existingCover = Prepare(competing with { Areas = competing.Areas.Select(a => a.Id == 1 ? a with { Units = [] }
            : a.Id == 4 ? a with { Units = [ship, healthy with { Slot = 1 }] } : a).ToArray() });
        Check(new TacticalConvoyPlanner(new(existingCover, CancellationToken.None)).Proposals.Any(p =>
            p.ConvoyRendezvous == 4 && p.Sequence.Commands.Any(c => c.UnitKey == fragile.Key && c.Destination == 4)
                && !p.Sequence.Commands.Any(c => c.UnitKey == ship.Key && c.Action == AiAction.Move)),
            "fragile troops may join a fleet already shielding healthy troops instead of being denied its spare protection capacity");

        var rocketBoard = Prepare(board with { Areas = areas.Select(a => a.Id == 1 ? a with { Units = [] }
            : a.Id == 4 ? a with { Units = [] } : a.Id == 5 ? a with { Units = [rocket] } : a).ToArray() });
        var support = new TacticalFireSupportPlanner(new(rocketBoard, CancellationToken.None), new double[7]);
        Check(support.IsSupport(rocket.Key) && support.Position(rocket.Key, -1) == 4
            && support.Proposals.Any(p => p.UnitKey == rocket.Key && p.Destination == 4),
            "a minimum-range rocket at the shore backs up one legal sea step into its two-hop firing ring");
        Check(support.Proposals.All(rocketBoard.Campaign.Allows),
            "the landing-distance lock permits an explicit ranged firing-position correction");
        Check(!support.Allows(new(AiAction.Move, 5, 6, 0, rocket.Key, 999, "force rocket ashore", Destination: 6)),
            "a fire-support battery is not forced to land into the objective instead of supporting it");
        var protectedRocket = rocketBoard with { Areas = rocketBoard.Areas.Select(a => a.Id == 5
            ? a with { Units = [ship, rocket with { Slot = 1 }] } : a).ToArray() };
        Check(TacticalLandingScreenPlanner.FilterGroups(support.Proposals, protectedRocket, support).Any(),
            "a rocket can recover its actual minimum range without dragging the close naval shield away from shore");
        var station = Prepare(board with { Areas = areas.Select(a => a.Id == 4 ? a with { Units = [rocket] } : a).ToArray() });
        var stationSupport = new TacticalFireSupportPlanner(new(station, CancellationToken.None), new double[7]);
        var escort = new TacticalConvoyPlanner(new(station, CancellationToken.None), stationSupport);
        Check(stationSupport.MayStay(rocket.Key, 4) && escort.Proposals.Any(p => p.Sequence.Commands
            .Any(c => c.UnitKey == ship.Key && c.Destination == 2)),
            "a ranged battery already in its firing cell also receives an approaching rear naval escort");
        var guarded = Prepare(station with { Areas = station.Areas.Select(a => a.Id == 1 ? a with { Units = [] }
            : a.Id == 4 ? a with { Units = [ship, rocket with { Slot = 1 }] } : a).ToArray() });
        var guardedSupport = new TacticalFireSupportPlanner(new(guarded, CancellationToken.None), new double[7]);
        var guardedConvoy = new TacticalConvoyPlanner(new(guarded, CancellationToken.None), guardedSupport);
        Check(!guardedConvoy.Allows(new(AiAction.Move, 4, 5, 0, ship.Key, 999, "leave battery", Destination: 5)),
            "a navy guarding a stationary ranged battery cannot wander away while the battery is firing");

        var carrier = Unit(6, navy: true);
        carrier.Definition.combat.attack.mode = COMBAT_ATTACK_AIRSTRIKE;
        carrier.Definition.combat.attack.range.shape = COMBAT_RANGE_CIRCLE;
        carrier.Definition.combat.attack.range.radiusFromCountry = true;
        carrier.Definition.combat.attack.range.minRange = 0;
        carrier.Definition.combat.attack.range.maxInclusive = false;
        var payload = new ArmyDef { id = 99901, armyType = "airstrike", minAttack = 6, maxAttack = 6 };
        carrier = carrier with { Payload = payload };
        var carrierBoard = Prepare(board with { Areas = areas.Select(a => a.Id == 4 ? a with { Units = [] }
            : a.Id == 5 ? a with { Units = [carrier] } : a).ToArray() });
        var carrierSupport = new TacticalFireSupportPlanner(new(carrierBoard, CancellationToken.None), [0, 0, 0, 0, 300, 1000, 0]);
        Check(carrierSupport.IsSupport(carrier.Key) && carrierSupport.Position(carrier.Key, -1) == 3,
            "a strike carrier chooses a safe offshore cell within its real country-defined air radius");
        var carrierConvoy = new TacticalConvoyPlanner(new(carrierBoard, CancellationToken.None), carrierSupport);
        Check(carrierConvoy.Proposals.Any(p => p.Sequence.Commands.Any(c => c.UnitKey == ship.Key))
            && carrierSupport.Proposals.Any(p => carrierConvoy.Allows(p)),
            "a carrier gets an escort approach without being forced to sit exposed while the distant escort catches up");
        var mixed = Prepare(carrierBoard with { Areas = carrierBoard.Areas.Select(a => a.Id == 5
            ? a with { Units = [carrier, fragile with { Slot = 1 }] } : a).ToArray() });
        var mixedSupport = new TacticalFireSupportPlanner(new(mixed, CancellationToken.None), new double[7]);
        var mixedConvoy = new TacticalConvoyPlanner(new(mixed, CancellationToken.None), mixedSupport);
        Check(mixedConvoy.Proposals.Any(p => p.ConvoyRendezvous == 5 && p.Sequence.Commands.Any(c => c.UnitKey == ship.Key))
            && !mixedConvoy.Allows(new(AiAction.Move, 5, 4, 1, fragile.Key, 999, "leave fragile troop", Destination: 4)),
            "a high-HP carrier sharing a source cannot monopolize escort selection ahead of fragile land troops");

        // An empty nearby island used to suppress every sea passenger's fire.
        var emptyIsland = station.Areas.Append(station.Areas[6] with { Id = 7, Neighbors = [4], Units = [] })
            .Select(a => a.Id == 4 ? a with { Neighbors = [3, 5, 7] } : a).ToArray();
        var shotBoard = station with { Areas = emptyIsland };
        Check(TacticalTransportPlanner.CanFightLanding(new(shotBoard, CancellationToken.None), shotBoard.Areas[4], rocket),
            "an empty neighboring landing does not suppress a standoff rocket's useful shore fire");
        var portBoard = station with { Areas = station.Areas.Select(a => a.Id == 6
            ? a with { Sea = true, Type = PORT } : a).ToArray() };
        Check(TacticalTransportPlanner.CanFightLanding(new(portBoard, CancellationToken.None), portBoard.Areas[4], rocket),
            "a transported fire-support unit may join an occupied port battle even though the port is a sea tile");
        var vacantPort = portBoard with { Areas = portBoard.Areas.Select(a => a.Id == 5
            ? a with { Units = [passenger] } : a.Id == 6 ? a with { Units = [] } : a).ToArray() };
        var portCapture = TacticalTransportPlanner.Plan(new(vacantPort, CancellationToken.None),
            [vacantPort.Areas[5]], new double[7], new()).FirstOrDefault(p => p.Reason.Contains("cleared port"));
        Check(portCapture?.Destination == 6 && new TacticalConvoyPlanner(new(vacantPort, CancellationToken.None)).Allows(portCapture)
            && TacticalProposalProjection.Apply(vacantPort, portCapture, new(vacantPort, CancellationToken.None))?.Areas[6].Owner == 0,
            "an embarked assault unit actually captures a cleared enemy port rather than waiting for a land-only landing route");
        var groupedPort = vacantPort with { AdaptivePlanning = true, Campaign = null,
            Areas = vacantPort.Areas.Select(a => a.Id == 5
                ? a with { Units = [ship with { Key = 60 }, passenger with { Slot = 1 }] }
                : a.Id is 1 or 4 ? a with { Units = [] } : a).ToArray() };
        var wholeEntry = new TacticalConvoyPlanner(new(groupedPort, CancellationToken.None, 100000)).Proposals
            .FirstOrDefault(p => p.PortOccupation && p.Destination == 6);
        Check(wholeEntry != null && wholeEntry.Sequence.Commands.Count(c => c.Action == AiAction.Move) == 2
            && TacticalLandingScreenPlanner.FilterGroups([wholeEntry], groupedPort, null, new double[7]).Any()
            && TacticalProposalProjection.Apply(groupedPort, wholeEntry,
                new(groupedPort, CancellationToken.None, 100000))?.Areas[6].Units.Length == 2,
            "a screen and transport enter a cleared port as one executable group instead of rejecting both independent entries");
        var portBattery = station with { Areas = station.Areas.Select(a => a.Id == 1
            ? a with { Owner = 1, Alliance = 2, Units = [defender with { Key = 75 }] }
            : a.Id == 3 ? a with { Type = PORT, Owner = -1, Alliance = -1 }
            : a.Id == 4 ? a with { Units = [ship, rocket with { Slot = 1 }] } : a).ToArray() };
        var portSupport = new TacticalFireSupportPlanner(new(portBattery, CancellationToken.None, 100000), [0,0,0,0,100,0,0]);
        var batteryEntry = new TacticalProposal(AiAction.Move, 4, 3, 0, ship.Key, 100, "coordinated port capture",
            Destination: 3, Sequence: new([new(AiAction.Move,4,3,ship.Key,3), new(AiAction.Move,4,3,rocket.Key,3)]),
            CoordinatedConvoy: true, PortOccupation: true);
        Check(portSupport.IsSupport(rocket.Key) && !portSupport.CanMoveTo(rocket,4,3,true)
            && portSupport.Allows(batteryEntry) && !portSupport.Allows(batteryEntry with { PortOccupation = false }),
            "an explicitly escorted port occupation may give a battery new useful fire while unrelated movement retains its old support-position lock");
        var shoreGun = Unit(50) with { Movement = 1 };
        var seaGun = Unit(51, ranged: true) with { Movement = 1 };
        var navalGun = Unit(52, navy: true) with { Movement = 1 };
        var portDefender = Unit(53, navy: true) with { Hp = 80 };
        portDefender.Definition.combat.counter.range.minRange = 1000;
        portDefender.Definition.combat.counter.range.maxRange = 0;
        var jointPort = board with { Campaign = null, CampaignState = new(), Maritime = null,
            Areas = [areas[0] with { Id = 0, Neighbors = [3], Units = [shoreGun] },
                areas[1] with { Id = 1, Neighbors = [2], Units = [seaGun] },
                areas[2] with { Id = 2, Neighbors = [1, 3], Units = [navalGun] },
                areas[6] with { Id = 3, Sea = true, Type = PORT, Neighbors = [0, 2], Units = [portDefender] }],
            Policy = board.Policy with { CombatDepth = 3, CombatUnits = 12, CombatBranches = 8 } };
        var jointPortPlan = TacticalCombatPlanner.Plan(jointPort, [0, 1, 2], new double[4], new(), 100000,
            CancellationToken.None).First();
        Check(new[] { 50, 51, 52 }.All(key => jointPortPlan.Sequence.Commands.Any(c =>
                c.Action == AiAction.Attack && c.UnitKey == key && c.Target == 3)),
            "one port-clearing battle combines shore artillery transported fire support and naval fire through shared targeting rules");
        var assault = Unit(7);
        assault.Definition.combat.movementRestoreAfterKill = 1;
        assault = assault with { Movement = 1 };
        var assaultAreas = areas.Append(areas[6] with { Id = 7, Neighbors = [5], Units = [] })
            .Select(a => a.Id is 1 or 4 ? a with { Units = [] }
                : a.Id == 5 ? a with { Neighbors = [4, 6, 7], Units = [assault] }
                : a.Id == 6 ? a with { Units = [defender with { Hp = 10, Value = 1000 },
                    defender with { Key = 8, Slot = 1, Hp = 10, Value = 1000 }] } : a).ToArray();
        var assaultBoard = Prepare(board with { Areas = assaultAreas,
            Policy = board.Policy with { CombatDepth = 3, CombatUnits = 12, CombatBranches = 8 } });
        Check(TacticalTransportPlanner.CanFightLanding(new(assaultBoard, CancellationToken.None), assaultAreas[5], assault),
            "an assault transport may clear the committed beach even when another adjacent enemy island is empty");
        var assaultPlan = TacticalCombatPlanner.Plan(assaultBoard, [5], new double[8], new(), 131072,
            CancellationToken.None).First();
        Check(assaultPlan.Sequence.Commands.Count(c => c.UnitKey == assault.Key && c.Action == AiAction.Attack && c.Target == 6) == 2
            && assaultPlan.Sequence.Commands.Any(c => c.UnitKey == assault.Key && c.Action == AiAction.Move && c.Destination == 6),
            "the same one-AP landing unit harvests both shore defenders using real kill movement restoration and then lands");
        foreach (var u in new[] { rocket, carrier })
        {
            var rules = new TacticalRules(board, CancellationToken.None, 100000);
            var origins = rules.FiringOrigins(6, u).ToHashSet();
            Check(Enumerable.Range(0, areas.Length).All(id => origins.Contains(id) == rules.Targets(id, u).Contains(6)),
                "inverse firing-position geometry agrees with actual attack targeting for " + (u == rocket ? "minimum-range graph fire" : "country-radius strikes"));
        }
        var directed = board with { Areas = areas.Select(a => a with { Neighbors = a.Neighbors.Where(n => n > a.Id).ToArray() }).ToArray() };
        var directedRules = new TacticalRules(directed, CancellationToken.None, 100000);
        Check(directedRules.FiringOrigins(6, rocket).SequenceEqual([4])
            && directedRules.Targets(4, rocket).Contains(6) && !directedRules.Targets(6, rocket).Contains(4),
            "directed sea links use inverse graph traversal instead of assuming symmetric attack paths");
        return checks;
    }
}
