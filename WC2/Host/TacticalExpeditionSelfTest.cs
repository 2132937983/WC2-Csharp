using WC2.AI;

namespace WC2;

internal static class TacticalExpeditionSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Coastal expedition: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int hp, bool navy = false, int range = 1000)
        {
            var def = new ArmyDef { id = 85000 + checked((int)key), name = "expedition-" + key, hp = hp,
                movement = 3, minAttack = 4, maxAttack = 4, isNavy = navy };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            def.combat.attack.range.maxRange = (ushort)range;
            def.combat.counter.range.maxRange = 1000;
            return new(key, 0, def, hp, hp, 3, true, 0, 0, 0, 0, 0, hp, 0, 0);
        }
        TacticalRecruitCost Draft(int id, int money, TacticalUnit unit) =>
            new(id, unit.Definition.id, money, 0, unit.Hp + 40, unit);
        var passenger = Unit(1, 100);
        var light = Draft(85101, 100, Unit(2, 120, navy: true));
        var heavy = Draft(85102, 300, Unit(3, 400, navy: true));
        var carrier = new TacticalCard(85103, 0, 0, passenger.Key, AiSpend.Enhancement,
            20, 0, -1, 0, (int)CARRIER, 0, NO_CONSTRUCTION, NO_INSTALLATION);
        var areas = new TacticalArea[]
        {
            new(0, 0, 1, true, false, false, 0, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [1], [passenger]),
            new(1, 1, 2, true, true, false, 100, 0, PORT, NO_INSTALLATION, 6, 0, 0, [0, 2], [], StrategicValue: 100),
            new(2, 1, 2, true, false, false, 200, 0, LARGE_CITY, NO_INSTALLATION, 7, 0, 0, [1], [Unit(4, 100)])
        };
        var board = template with { Country = 0, Alliance = 1, PostAttackPlanning = true, Money = 2000, Industry = 1000,
            Areas = areas, Cards = [], TransportCards = [carrier], SupportMoved = [], GarrisonReserved = [],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
            Policy = template.Policy with { CombatDepth = 0, Workers = 1 },
            Expeditions = new(new() { [1] = new([light, heavy]) }, []) };
        TacticalProposal Port(TacticalSnapshot s) => new TacticalExpeditionPlanner(s, new double[s.Areas.Length], CancellationToken.None)
            .Plan(new()).FirstOrDefault(p => p.Reason.Contains("seize port"));
        var seize = Port(board);
        Check(seize?.Sequence.Commands.Count == 3 && seize.Sequence.Commands[0].Card == carrier
            && seize.Sequence.Commands[1].Destination == 1 && seize.Sequence.Commands[2].Card.Id == heavy.CardId,
            "a sea port itself is an embarkation objective: transport, actual port capture, then an affordable high-HP ship");
        Check(board.Areas[1].Owner == 1 && board.Areas[0].Units[0].Cards == 0,
            "port planning neither captures a live port nor applies free transport cards");
        var poor = board with { Money = 150, Industry = 0 };
        Check(Port(poor)?.Sequence.Commands.Last().Card.Id == light.CardId,
            "a tight naval expedition chooses the affordable ship instead of demanding an expensive flagship");
        Check(Port(board with { Money = 110, Industry = 0 })?.Sequence.Commands.Count == 2,
            "port capture remains a valid sea objective when transport is affordable but the paired ship is not");
        Check(Port(board with { Policy = board.Policy with { ReinforcementShare = 0 } })?.Sequence.Commands.Count == 2,
            "disabling recruitment cancels the ship purchase without cancelling port capture");
        var portOnly = board with { Areas = [areas[0], areas[1], areas[2] with { Sea = true, Enabled = false, Units = [] }] };
        Check(Port(portOnly)?.Sequence.Commands.Count == 3,
            "transport, port capture and naval recruitment need no enemy land or cross-strait breakthrough target");
        Check(Port(portOnly with { Expeditions = null })?.Sequence.Commands.Count == 2,
            "a sea port is considered even when no unlocked or affordable navy can be previewed there");
        Check(Port(board with { PostAttackPlanning = false }) == null,
            "port seizure packages are v3-only and leave legacy and v2 planning intact");
        foreach (var illegal in new[] { areas[1] with { Enabled = false }, areas[1] with { Units = [Unit(5, 100, navy: true)] },
            areas[1] with { Owner = 2, Alliance = 1 }, areas[1] with { Spectator = true } })
            Check(Port(board with { Areas = [areas[0], illegal, areas[2]] }) == null,
                "a disabled, occupied, allied or spectator port is not an empty capture route");
        var landContact = board with { Areas = [areas[0] with { Neighbors = [1, 2] }, areas[1], areas[2] with { Neighbors = [0, 1] }] };
        Check(Port(landContact) == null, "a coastal unit does not abandon an adjacent land engagement to seize a port");
        var captured = board with { Areas = [areas[0] with { Units = [] }, areas[1] with { Owner = 0, Alliance = 1,
            Units = [passenger with { Movement = 0, Cards = 1 << (int)CARRIER }] }, areas[2]] };
        Check(new TacticalExpeditionPlanner(captured, [0, 0, 0], CancellationToken.None).Plan(new())
            .Any(p => p.Reason.Contains("commission navy") && p.Card.Id == heavy.CardId),
            "a spent passenger holding a captured port can still commission the naval foothold");
        var idlePort = captured with { Areas = captured.Areas.Select(a => a.Id == 2
            ? a with { Owner = 0, Alliance = 1, Units = [] } : a).ToArray() };
        Check(!new TacticalExpeditionPlanner(idlePort, [0, 0, 0], CancellationToken.None).Plan(new())
            .Any(p => p.Reason.Contains("commission navy")),
            "a port with no useful hostile shore or firing target receives no automatic naval foothold purchase");
        var longRoute = board with { Areas = [areas[0], areas[1] with { Type = NORMAL, Neighbors = [0, 2] },
            areas[1] with { Id = 2, Neighbors = [1, 3] }, areas[2] with { Id = 3, Neighbors = [2] }],
            Expeditions = new(new() { [2] = new([light, heavy]) }, []) };
        var sailing = Port(longRoute);
        Check(sailing?.Sequence.Commands.Count == 2 && sailing.Sequence.Commands.Last().Destination == 1,
            "a multi-turn port expedition buys transport and takes one legal sea step without drafting before arrival");
        Check(!new TacticalExpeditionPlanner(board, [0, 1000, 0], CancellationToken.None).Plan(new())
            .Any(p => p.Reason.Contains("seize port")), "a future ship does not justify sailing through overwhelming current fire");
        Check(TacticalPlanner.Plan(board, new(), CancellationToken.None).Proposals.Any(p => p.Reason.Contains("seize port")),
            "the real planner retains the port expedition as a selectable package");

        var shore = board with { Areas = [areas[0], areas[1] with { Type = NORMAL }, areas[2]], Expeditions = null };
        var rocket = Unit(6, 100, range: 3000);
        var rifle = Unit(7, 100);
        var fire = new TacticalOverseasSupport(shore, CancellationToken.None);
        Check(fire.RecruitBonus(shore.Areas[0], rocket) > 0 && fire.RecruitBonus(shore.Areas[0], rifle) == 0,
            "cross-strait procurement favors real useful range rather than a hardcoded rocket or artillery name");
        var projectile = TacticalDefinitions.Copy(rocket.Definition);
        projectile.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        var projectedRocket = rocket with { Definition = projectile };
        double normalFire = new TacticalOverseasSupport(shore, CancellationToken.None).RecruitBonus(shore.Areas[0], projectedRocket);
        var radar = shore with { Areas = shore.Areas.Select(a => a.Id == 2 ? a with { Installation = RADAR } : a).ToArray() };
        Check(new TacticalOverseasSupport(radar, CancellationToken.None).RecruitBonus(radar.Areas[0], projectedRocket) < normalFire,
            "overseas fire support uses the existing radar and damage rules");
        var strike = new TacticalCard(85104, 2, 0, -1, AiSpend.Strike, 10, 0, -1, 30, -1, 0,
            NO_CONSTRUCTION, NO_INSTALLATION, Strike: new((int)COMBAT_AIRSTRIKE_PAYLOAD_AIRSTRIKE, 4, 4));
        Check(fire.StrikeBonus(strike, 100) == 20 && fire.StrikeBonus(strike, 0) == 0,
            "existing air strikes get a coastal breakthrough premium only when they have positive damage value");

        var build = new TacticalCard(85105, 0, 0, -1, AiSpend.Construction, 20, 0, -1, 0, -1, 0, AIRPORT, NO_INSTALLATION);
        var drop = new TacticalCard(85106, 2, 0, -1, AiSpend.Reinforcement, 30, 0, passenger.Definition.id,
            140, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: passenger, Deployment: new(true),
            LandingRecruitments: new([Draft(85107, 10, Unit(8, 180))]));
        var airBoard = shore with { Areas = shore.Areas.Select(a => a.Id == 2 ? a with { Units = [] } : a).ToArray(),
            Cards = [build], Expeditions = new(new(), [new(build, drop)]) };
        var airPlan = new TacticalExpeditionPlanner(airBoard, [0, 0, 0], CancellationToken.None).Plan(new())
            .FirstOrDefault(p => p.Reason.Contains("build airfield"));
        Check(airPlan?.Sequence.Commands.Count == 3 && airPlan.Sequence.Commands[0].Card == build
            && airPlan.Sequence.Commands[1].Card == drop && airPlan.Sequence.Commands[2].Card.Area == 2,
            "an airport package builds, drops the configured payload overseas, then drafts a legal local reinforcement");
        Check(!new TacticalExpeditionPlanner(airBoard with { Money = 40, Industry = 0 }, [0, 0, 0], CancellationToken.None)
            .Plan(new()).Any(p => p.Reason.Contains("build airfield")),
            "an airport is not built for an overseas operation the remaining budget cannot fund");
        Check(!new TacticalExpeditionPlanner(airBoard with { Areas = [areas[0], shore.Areas[1], areas[2]] },
            [0, 0, 0], CancellationToken.None).Plan(new()).Any(p => p.Reason.Contains("build airfield")),
            "an airport plan cannot drop onto a still-occupied enemy landing");
        Check(new TacticalExpeditionPlanner(airBoard with { Cards = [drop], Expeditions = null }, [0, 0, 0], CancellationToken.None)
            .Deployment(drop, new())?.Sequence.Commands.Count == 2,
            "already available airlift also supports landing followed by immediate local recruitment");
        var armorScreen = Unit(9, 400) with { Cards = 1 << (int)CARRIER };
        var screened = board with { Areas = [areas[0] with { Units = [passenger with { Cards = 1 << (int)CARRIER }, armorScreen] },
            areas[1], areas[2] with { Units = [] }], TransportCards = [] };
        TacticalProposal Screen(TacticalSnapshot s, double[] threat) => TacticalLandingScreenPlanner.Plan(
            new(s, CancellationToken.None), threat, new()).FirstOrDefault();
        var escort = Screen(screened, [0, 80, 0]);
        Check(escort?.Sequence.Commands.Count == 3 && escort.Sequence.Commands[0].UnitKey == armorScreen.Key
            && escort.Sequence.Commands.Last().Action == AiAction.Front,
            "a transportable high-HP land unit leads the crossing and is explicitly placed above the passenger as a mobile screen");
        Check(Screen(screened with { Areas = [screened.Areas[0] with { Units = [screened.Areas[0].Units[0]] },
            areas[1], screened.Areas[2]] }, [0, 80, 0]) == null,
            "a fragile lone passenger cannot invent an escort to cross a dangerous sea tile");
        Check(Screen(screened, [0, 1000, 0]) == null,
            "even a high-HP escort does not authorize an overwhelming sea exposure");
        Check(Screen(screened with { Areas = [screened.Areas[0] with { StrategicValue = 200 }, areas[1], screened.Areas[2]] },
            [0, 80, 0]) == null, "a paired crossing cannot empty a mandatory high-value garrison");
        var untransported = screened with { Money = 30, Industry = 0, Areas = [screened.Areas[0] with
            { Units = screened.Areas[0].Units.Select(u => u with { Cards = 0 }).ToArray() }, areas[1], screened.Areas[2]],
            TransportCards = [carrier, carrier with { UnitKey = armorScreen.Key, Slot = 1 }] };
        Check(Screen(untransported, [0, 80, 0]) == null,
            "both ground units' transport purchases must fit the same remaining budget");
        var atSea = screened with { Areas = [screened.Areas[0] with { Units = [] }, screened.Areas[1] with
            { Owner = 0, Alliance = 1, Units = screened.Areas[0].Units }, screened.Areas[2]] };
        Check(Screen(atSea, [0, 0, 0])?.Sequence.Commands.Any(c => c.Destination == 2 && c.UnitKey == armorScreen.Key) == true,
            "a mobile land screen accompanies the passenger onto the hostile shore instead of remaining an abstract offshore fleet");
        var seaEscort = board with { Areas = [areas[0] with { Neighbors = [2], Units = [passenger with { Cards = 1 << (int)CARRIER }] },
            areas[1] with { Owner = 0, Alliance = 1, Type = NORMAL, Neighbors = [2], Units = [heavy.Recruit] },
            areas[1] with { Id = 2, Type = NORMAL, Neighbors = [0, 1, 3] },
            areas[2] with { Id = 3, Neighbors = [2], Units = [] }], Expeditions = null };
        Check(Screen(seaEscort, [0, 0, 80, 0])?.Sequence.Commands[0].UnitKey == heavy.Recruit.Key,
            "an existing mobile navy can provide the same actual screen without requiring port capture or a fixed ship class");
        return checks;
    }
}
