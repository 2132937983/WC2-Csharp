using WC2.AI;

namespace WC2;

internal static class TacticalLandDepartureSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Land departures: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var def = new ArmyDef { id = 992001, hp = 300, movement = 3, minAttack = 3, maxAttack = 3 };
        armydef_internal.SetDefaultCombatProfile(def.combat.attack);
        armydef_internal.SetDefaultCombatProfile(def.combat.counter);
        var unit = new TacticalUnit(992001, 0, def, 300, 300, 3, true, 1 << (int)CARRIER, 0, 0, 0, 0, 100, 0, 0);
        int[][] links = [[1,6], [0,2], [1,3], [2,4], [3,5], [4,6], [0,5,7], [6]];
        var areas = links.Select((ns, id) => new TacticalArea(id, id < 4 ? 0 : id == 6 ? -1 : 1,
            id < 4 ? 1 : id == 6 ? -1 : 2, id != 7, id == 6, false, id * 100, 0,
            NORMAL, NO_INSTALLATION, 0, 0, 0, ns,
            id is 0 or 3 or 4 ? [unit with { Key = unit.Key + id }] : [])).ToArray();
        var attack = new TacticalStrategicOperation(3, 3, 4, StrategicGoal.Capture, StrategicApproach.Reinforce,
            0, 4, 300, 300, 100, 300, [0,1,2,3], [3], [0], "stalled land front",
            LastProgressTurn: 0, NeedsSiegeReinforcement: true);
        var board = template with { Country = 0, Alliance = 1, Turn = 4, Areas = areas,
            AdaptivePlanning = true, PersistentPlanning = true, PostAttackPlanning = true,
            Campaign = null, Operational = null, LandingRegion = null, LandingAccess = null, Maritime = null, Topology = null,
            CampaignState = new() { StrategicOperations = [attack] }, Cards = [], TransportCards = [],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
            Policy = new() { Workers = 1, LandingBypassProbability = 1 } };
        bool Bypass(TacticalSnapshot b, int source = 0, int target = 5) => TacticalLandingAccess.BypassTarget(b, target, source) >= 0;
        Check(!Bypass(board with { Turn = 0 }) && !Bypass(board with { Turn = 3 }) && Bypass(board),
            "blocked land attacks cannot launch a first-turn sea bypass and become eligible only after four idle turns");
        Check(!Bypass(board, 3), "a front-line unit cannot borrow the safe rear staging area's sea-bypass permission");
        Check(!Bypass(board with { Areas = areas.Select(a => a.Id == 7 ? a with { Enabled = true } : a).ToArray() }, 0, 7),
            "a blocked target cannot authorize departure toward an unrelated island with no finite land corridor");
        var departure = TacticalLandingAccess.Resolve(board).Departure;
        Check(departure.NormalLikelihood(0) > 0 && departure.NormalLikelihood(3) == 0
            && departure.NormalTarget(0, 7) && !departure.NormalTarget(0, 5),
            "safe rear troops may consider other islands but cannot use ordinary departure to bypass their current land front");
        var cluster = TacticalLandingClusters.Build(board, CancellationToken.None).Single();
        Check(cluster.DepartureLand.Length == 0 && cluster.LaunchLand.SequenceEqual([0]) && cluster.Faces.SequenceEqual([5]),
            "only the safe staged source and its specifically blocked landing face form the optional bypass cluster");
        Check(TacticalLandingClusters.Build(board with { Turn = 0 }, CancellationToken.None).Length == 0,
            "a distant blocked coast never turns first-turn fighting land into a normal departure cluster");
        Check(!Bypass(board with { Policy = board.Policy with { LandingBypassProbability = 0 } }),
            "bypass probability remains a preference after all physical and progress gates pass");
        Check(!Bypass(board with { CampaignState = new() { StrategicOperations = [attack with { Goal = StrategicGoal.Protect }] } })
            && !Bypass(board with { CampaignState = new() { StrategicOperations = [attack with { Maritime = true }] } }),
            "defence and maritime plans cannot trigger the stalled-land-attack bypass milestone");
        var threshold = board with { Areas = areas.Select(a => a.Id == 4 ? a with { Units = [unit with { Key = 992005, Hp = 200 }] } : a).ToArray() };
        Check(!Bypass(threshold) && Bypass(threshold with { Areas = threshold.Areas.Select(a => a.Id == 4
            ? a with { Units = [unit with { Key = 992005, Hp = 201 }] } : a).ToArray() }),
            "every passable land route must strictly exceed the cumulative 200HP barrier, excluding the landing target's own garrison");
        var open = board with { Areas = areas.Select(a => a.Id == 4 ? a with { Units = [] } : a).ToArray() };
        Check(TacticalLandingAccess.Resolve(open).Departure.HasFreeEnemyLand(0) && !Bypass(open),
            "an enemy empty tile reachable without clearing a defender prevents a land-front bypass");
        var separateWhite = board with { Areas = areas.Select(a => a.Id == 1 ? a with { Neighbors = [0,2,8] } : a)
            .Append(areas[7] with { Id = 8, Enabled = true, Neighbors = [1] }).ToArray() };
        Check(!Bypass(separateWhite), "a freely reachable empty flank also vetoes bypassing a different blocked target");
        Check(!TacticalSiegeAssaultPlanner.Stalled(board, attack)
            && TacticalSiegeAssaultPlanner.Stalled(board with { Turn = 5 }, attack),
            "the five-idle-turn assault milestone is distinct from the four-turn bypass milestone");
        Check(!TacticalLandAttackProgress.Stalled(board with { Turn = 7 }, attack, board.Policy.LandAttackReplanStallTurns)
            && TacticalLandAttackProgress.Stalled(board with { Turn = 8 }, attack, board.Policy.LandAttackReplanStallTurns),
            "the eight-turn reconsideration milestone belongs to the land offensive's idle clock");
        var offshore = board with { Turn = 0, Areas = areas.Select(a => a.Id == 6
            ? a with { Owner = 0, Alliance = 1, Units = [unit with { Key = 992007 }] } : a).ToArray() };
        Check(TacticalLandingClusters.Build(offshore, CancellationToken.None).Any(c => c.Sea.Contains(6)
            && c.Faces.Length > 0 && c.LaunchLand.Length == 0),
            "detaching the fighting mainland preserves existing offshore passengers and their landing faces");
        TacticalSnapshot Corridor(int distance) => board with { CampaignState = new(), Turn = 0,
            Areas = Enumerable.Range(0, distance + 1).Select(id => areas[0] with { Id = id,
                Owner = id == 0 ? 0 : id == distance ? 1 : -1, Alliance = id == 0 ? 1 : id == distance ? 2 : -1,
                Units = id == 0 ? [unit] : [], Neighbors = new[] { id - 1, id + 1 }.Where(n => n >= 0 && n <= distance).ToArray() }).ToArray() };
        var nearby = TacticalLandingAccess.Resolve(Corridor(4)).Departure;
        var distant = TacticalLandingAccess.Resolve(Corridor(7)).Departure;
        Check(!new TacticalSecondFrontAccess(Corridor(4), CancellationToken.None).HasDirectContact(0)
            && nearby.NormalLikelihood(0) > 0 && nearby.NormalLikelihood(0) < distant.NormalLikelihood(0)
            && distant.NormalLikelihood(0) < 1,
            "non-border regions on the same continent still use nearest land-enemy distance instead of unconditional departure");
        Check(nearby.NearestEnemy(0) == 4 && distant.NearestEnemy(0) == 7
            && nearby.NormalLikelihood(0, 3) < distant.NormalLikelihood(0, 3)
            && distant.NormalLikelihood(0, 6) < distant.NormalLikelihood(0, 3),
            "nearer land enemies continuously reduce departure preference, while faster land units retain a stronger reason to stay");
        Check(Enumerable.Range(0, 20).Select(_ => nearby.Normal(0, 3)).Distinct().Count() == 1,
            "replanning a same-turn departure cannot reroll its stable regional willingness");
        var alliedBuffer = Corridor(2) with { Areas = Corridor(2).Areas.Select(a => a.Id == 1
            ? a with { Owner = 2, Alliance = 1 } : a).ToArray() };
        var bufferedAccess = TacticalLandingAccess.Resolve(alliedBuffer);
        Check(bufferedAccess.Departure.NearestEnemy(0) == 2
            && bufferedAccess.Departure.NormalLikelihood(0) == TacticalLandingAccess.Resolve(Corridor(2)).Departure.NormalLikelihood(0)
            && bufferedAccess.Departure.NormalLikelihood(0) < nearby.NormalLikelihood(0),
            "a one-tile allied buffer still exposes the nearby continental enemy and does not grant island departure preference");
        Check(!bufferedAccess.Departure.HasFreeEnemyLand(0)
            && !bufferedAccess.SecondFront.SameCorridor(0, 2)
            && !double.IsFinite(bufferedAccess.BarrierHp(2)),
            "counting allied land for enemy proximity does not authorize marching or bypass corridors through it");
        var island = alliedBuffer with { Areas = alliedBuffer.Areas.Select(a => a.Id == 1 ? a with { Sea = true } : a).ToArray() };
        Check(TacticalLandingAccess.Resolve(island).Departure.NearestEnemy(0) == TacticalLandDeparture.Unreachable
            && TacticalLandingAccess.Resolve(island).Departure.NormalLikelihood(0) == 1,
            "a real sea separation still preserves unrestricted island departure preference");
        return checks;
    }
}
