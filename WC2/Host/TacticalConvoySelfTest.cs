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
        TacticalUnit Unit(int key, bool navy = false, bool ranged = false)
        {
            var def = new ArmyDef { id = 92000 + key, hp = navy ? 400 : 100, movement = 3,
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
        var loneFleet = Prepare(board with { Areas = areas.Select(a => a.Id == 4 ? a with { Units = [] } : a).ToArray() });
        Check(new TacticalConvoyPlanner(new(loneFleet, CancellationToken.None)).Proposals.Any(p => p.UnitKey == ship.Key
            && p.Reason.Contains("rear warship") && p.Destination == 2),
            "a strong rear fleet without a nearby transport still deploys toward the naval landing front");
        Check(!new TacticalConvoyPlanner(new(board with { PersistentPlanning = false }, CancellationToken.None)).Proposals.Any(),
            "v3 receives neither escort assignments nor v4 movement restrictions");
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
