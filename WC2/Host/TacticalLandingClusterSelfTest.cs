using WC2.AI;

namespace WC2;

internal static class TacticalLandingClusterSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Landing clusters: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var def = new ArmyDef { hp = 200, movement = 3, minAttack = 5, maxAttack = 5 };
        armydef_internal.SetDefaultCombatProfile(def.combat.attack);
        armydef_internal.SetDefaultCombatProfile(def.combat.counter);
        var troop = new TacticalUnit(70001, 0, def, 200, 200, 3, true,
            1 << (int)CARRIER, 0, 0, 0, 0, 100, 0, 0);
        int[][] links = [[1,3,4], [0,2], [1,5], [0], [0,7], [2,6], [5], [4], [], []];
        var areas = links.Select((ns, id) => new TacticalArea(id,
            id <= 3 || id == 9 ? 0 : id == 6 || id == 8 ? 1 : -1,
            id <= 3 || id == 9 ? 1 : id == 6 || id == 8 ? 2 : -1,
            true, id is not (3 or 6 or 7 or 8), false, id * 100, 0,
            NORMAL, NO_INSTALLATION, 0, 0, 0, ns,
            id is 1 or 2 or 3 ? [troop with { Key = troop.Key + id }] : [])).ToArray();
        var board = template with { Country = 0, Alliance = 1, Areas = areas,
            AdaptivePlanning = true, PersistentPlanning = true, PostAttackPlanning = true,
            LandingRegion = null, Campaign = null, CampaignState = null, Topology = null,
            LandingAccess = null, Maritime = null };
        var clusters = TacticalLandingClusters.Build(board, CancellationToken.None);
        Check(clusters.Length == 1 && clusters[0].DepartureLand.SequenceEqual(new[] { 3 }),
            "a safe departure land component stays attached while an empty detached navy region creates no landing cluster");
        var cluster = clusters[0];
        Check(cluster.InnerDepth[1] > cluster.InnerDepth[2] && cluster.Boundary.Contains(2),
            "initial landing depth is inward from the cluster boundary rather than distance from the homeland");
        Check(cluster.Faces.Contains(6) && cluster.Faces.Contains(7),
            "nearest plus two sea-turn landing faces include enemy and unowned coasts");
        var extendedAreas = areas.Select(a => a.Id == 5 ? a with { Neighbors = [2,6,10] } : a)
            .Concat(Enumerable.Range(10, 4).Select(id => areas[5] with
            {
                Id = id, Owner = -1, Alliance = -1, Sea = id != 13,
                Neighbors = id == 10 ? [5,11] : id == 13 ? [12] : [id - 1, id + 1]
            })).ToArray();
        Check(!TacticalLandingClusters.Build(board with { Areas = extendedAreas }, CancellationToken.None)
                .Single().Faces.Contains(13),
            "a coast beyond the shortest sea arrival time plus two is excluded from the cluster faces");
        Check(cluster.FaceDepth[1] > cluster.FaceDepth[2],
            "selected landing faces define a new outward depth for rear transports");
        var partial = board with { Areas = areas.Select(a => a.Id == 2 ? a with { Units = [] } : a).ToArray() };
        Check(TacticalLandingClusters.Build(partial, CancellationToken.None).Length == 1,
            "one wave landing does not dissolve a cluster that still contains sea passengers");
        var threatened = board with { Areas = areas.Select(a => a.Id == 3
            ? a with { Neighbors = [0,8] } : a).ToArray() };
        Check(TacticalLandingClusters.Build(threatened, CancellationToken.None).All(c => c.DepartureLand.Length == 0),
            "direct enemy land contact detaches the departure region without deleting its offshore wave");
        var done = threatened with { Areas = threatened.Areas.Select(a => a.Sea ? a with { Units = [] } : a).ToArray() };
        Check(TacticalLandingClusters.Build(done, CancellationToken.None).Length == 0,
            "a detached cluster dissolves when its last transported army leaves the sea");
        var attachedEmpty = board with { Areas = areas.Select(a => a with { Units = [] }).ToArray() };
        Check(TacticalLandingClusters.Build(attachedEmpty, CancellationToken.None).Single().DepartureLand.Length > 0,
            "a cluster still attached to a safe departure region can wait for future recruits without sea passengers");
        var split = board with { Areas = areas.Select(a => a.Id == 9
            ? a with { Units = [troop with { Key = 70020 }] } : a).ToArray() };
        Check(TacticalLandingClusters.Build(split, CancellationToken.None).Length == 2,
            "disconnected transport formations receive separate clusters rather than one national landing direction");
        var region = new TacticalLandingRegion(cluster.Faces, [], Clusters: clusters);
        var deep = new TacticalProposal(AiAction.Move, 1, 2, 0, troop.Key + 1, 500, "deep movement");
        var shallowMove = new TacticalProposal(AiAction.Move, 2, 5, 0, troop.Key + 2, 10, "shallow movement");
        var attack = new TacticalProposal(AiAction.Attack, 2, 6, 0, troop.Key + 2, 100, "combat");
        var landingOrder = TacticalLandingOrder.Rank(board with { LandingRegion = region }, [deep, attack, shallowMove]);
        Check(landingOrder.SequenceEqual(new[] { shallowMove, attack, deep }),
            "shallower landing moves execute before deeper moves without displacing combat slots");
        Check(TacticalLandingOrder.Rank(board with { LandingRegion = region }, landingOrder).SequenceEqual(landingOrder),
            "landing movement ordering is stable when evaluated again");
        var routes = new TacticalSeaRoutes(new(board with { LandingRegion = region }, CancellationToken.None, 100000), new double[areas.Length]);
        Check(routes.FindTransport(areas[2], areas[2].Units[0]) is { First: 5, Landing: 6 },
            "transport execution consumes its own cluster faces without requiring a single global landing goal");
        var defenderDef = TacticalDefinitions.Copy(def);
        defenderDef.hp = 400; defenderDef.minAttack = defenderDef.maxAttack = 1;
        defenderDef.combat.counter.range.minRange = 1000; defenderDef.combat.counter.range.maxRange = 0;
        var defender = troop with { Key = 71000, Definition = defenderDef, Hp = 400, MaxHp = 400 };
        int[][] passage = [[1,4], [0,2], [1,3], [2,6], [0,5], [4,6], [5,3]];
        var passageAreas = passage.Select((ns, id) => areas[0] with
        {
            Id = id, Owner = id == 0 ? 0 : id is 1 or 2 or 3 ? 1 : -1,
            Alliance = id == 0 ? 1 : id is 1 or 2 or 3 ? 2 : -1,
            Sea = id != 3, Neighbors = ns,
            Units = id == 0 ? [troop] : id is 1 or 2 ? [defender with { Key = defender.Key + id }] : []
        }).ToArray();
        var passageBoard = board with { Areas = passageAreas,
            Policy = board.Policy with { LandingRoutePlanningNodes = 65536 } };
        var bypass = TacticalLandingClusters.Build(passageBoard, CancellationToken.None).Single();
        Check(bypass.Faces.SequenceEqual(new[] { 3 }) && bypass.NextStep(0) == 4
            && bypass.FaceDepth[0] == 4 && !bypass.Route(0).Contains(1),
            "time search prefers a longer open corridor over clearing two enemy sea stacks on the shorter route");
        var forcedBoard = passageBoard with { Areas = passageAreas.Select(a => a.Id is 4 or 5 or 6
            ? a with { Enabled = false } : a).ToArray() };
        var forced = TacticalLandingClusters.Build(forcedBoard, CancellationToken.None).Single();
        Check(forced.Faces.Contains(3) && forced.CaptureDelay(1) > 0 && forced.CaptureDelay(2) > 0
            && forced.FaceDepth[0] == 3 + forced.CaptureDelay(1) + forced.CaptureDelay(2)
            && forced.Route(0).SequenceEqual(new[] { 0, 1, 2, 3 }),
            "an unavoidable route includes the clearance time of every enemy sea stack before the empty landing shore");
        Check(TacticalTransportPlanner.CanFightLanding(new(forcedBoard with
            { LandingRegion = new([3], [], Clusters: [forced]) }, CancellationToken.None, 100000), forcedBoard.Areas[0], troop),
            "transported land fire can participate against a selected sea-route blocker without requiring an occupied port");
        var focusedBoard = forcedBoard with { LandingRegion = new([3], [], Clusters: [forced]),
            Policy = forcedBoard.Policy with { CombatDepth = 3, CombatUnits = 12, CombatBranches = 8 } };
        Check(TacticalLandingBreakthroughPlanner.Plan(focusedBoard, new(), CancellationToken.None).Any(p =>
            p.Reason == "joint fire clears the selected landing route"
            && p.Sequence.Commands.Any(c => c.Action == AiAction.Attack && c.Target == 1)
            && p.Sequence.Commands.Where(c => c.Action == AiAction.Attack).All(c => c.Target == 1)),
            "selected-route clearance orders focus on the first actual sea blocker without an old single landing goal");
        var wounded = focusedBoard with { Areas = focusedBoard.Areas.Select(a => a.Id == 1
            ? a with { Units = [defender with { Hp = 1 }] } : a).ToArray(),
            Policy = focusedBoard.Policy with { CombatUnits = 1 } };
        var remote = troop with { Key = 72000, Definition = TacticalDefinitions.Copy(def), Hp = 2000, MaxHp = 2000 };
        remote.Definition.minAttack = remote.Definition.maxAttack = 100;
        wounded = wounded with { Areas = wounded.Areas.Select(a => a.Id == 6
            ? a with { Enabled = true, Owner = 0, Alliance = 1, Neighbors = [], Units = [remote] } : a).ToArray() };
        var localShot = TacticalCombatPlanner.Focus(wounded, [6,0], 1, new(), 65536, CancellationToken.None);
        Check(localShot?.Sequence.Commands.Any(c => c.Action == AiAction.Attack && c.UnitKey == troop.Key && c.Target == 1) == true,
            "a distant stronger unit cannot displace a ready local killer from a one-unit route-clearance search");
        var shoreEscort = troop with { Key = 73000, Definition = TacticalDefinitions.Copy(def) };
        shoreEscort.Definition.isNavy = true;
        var shoreCluster = new TacticalLandingCluster([4], [0], [4], forced.InnerDepth, forced.Faces,
            forced.FaceDepth, nextSteps: Enumerable.Range(0, forcedBoard.Areas.Length).Select(forced.NextStep).ToArray());
        var shore = wounded with { Areas = wounded.Areas.Select(a => a.Id == 0 ? a with { Sea = false }
            : a.Id == 4 ? a with { Enabled = true, Owner = 0, Alliance = 1, Neighbors = [1], Units = [shoreEscort] } : a).ToArray(),
            LandingRegion = new([3], [], Clusters: [shoreCluster]) };
        Check(TacticalLandingBreakthroughPlanner.Plan(shore, new(), CancellationToken.None).Any(p =>
                TacticalCoverGuard.Commands(p).Any(c => c.Action == AiAction.Attack && c.Target == 1 && c.UnitKey == shoreEscort.Key)),
            "shore-side troops generate route-clearing fire before the first transport can embark");
        var defendedShore = board with { Areas = areas.Select(a => a.Id == 6
            ? a with { Units = [defender with { Hp = 2000, MaxHp = 2000 }] } : a).ToArray(), Policy = passageBoard.Policy };
        var contested = TacticalLandingClusters.Build(defendedShore, CancellationToken.None).Single();
        Check(contested.FaceDepth[2] == 4 && contested.NextStep(2) == 1
            && !contested.Faces.Contains(6) && contested.Faces.Contains(7),
            $"a nearby strong land garrison loses to a slightly farther empty coast when depth uses occupation time (time={contested.FaceDepth[2]}, next={contested.NextStep(2)}, faces={string.Join(',',contested.Faces)}, delay={contested.CaptureDelay(6)})");
        Check(new TacticalLandingTimeEstimator(passageBoard, [0], CancellationToken.None)
            .Estimate(passageBoard.Areas[1], 1, 1).Complete == false,
            "an exhausted clearance forecast never labels an enemy route cell instantly passable");
        var strike = new TacticalCard(71020, 0, 0, -1, AiSpend.Strike, 0, 0, -1, 0, -1, 0,
            NO_CONSTRUCTION, NO_INSTALLATION, Strike: new TacticalStrikeProfile((int)COMBAT_AIRSTRIKE_PAYLOAD_AIRSTRIKE, 100, 100));
        var strikeBoard = passageBoard with
        {
            Areas = passageAreas.Select(a => a.Id == 1 ? a with { Units = [defender] } : a).ToArray(),
            Cards = [strike], Money = 100, Industry = 100
        };
        Check(new TacticalLandingTimeEstimator(strikeBoard, [0], CancellationToken.None)
            .Estimate(strikeBoard.Areas[1], 1, 4096).Complete,
            "an available generic strike capability participates in route clearance timing");
        var navyDef = TacticalDefinitions.Copy(def); navyDef.isNavy = true;
        var navy = troop with { Key = 72000, Definition = navyDef, Slot = 1 };
        var navyBoard = board with { LandingRegion = region, Areas = areas.Select(a => a.Id == 2
            ? a with { Units = [a.Units[0], navy] } : a).ToArray() };
        Check(!new TacticalConvoyPlanner(new(navyBoard, CancellationToken.None, 100000)).Allows(
            new(AiAction.Move, 2, 1, 1, navy.Key, 1000, "recall escort to rear", Destination: 1)),
            "a cluster rejects a navy recall that increases landing time without reducing real damage even when LandingGoal is absent");
        var unknown = new TacticalLandingCluster(cluster.Sea, cluster.DepartureLand, cluster.Boundary,
            cluster.InnerDepth, [], Enumerable.Repeat(TacticalLandingClusters.Far, areas.Length).ToArray());
        Check(new TacticalSeaRoutes(new(board with { LandingRegion = new([], [], Clusters: [unknown]) },
            CancellationToken.None, 100000), new double[areas.Length]).FindTransport(areas[2], areas[2].Units[0]) == null,
            "an unresolved cluster route does not silently reactivate an old independent landing search");
        return checks;
    }
}
