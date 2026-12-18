using WC2.AI;

namespace WC2;

internal static class TacticalLandingAccessSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Landing land access: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var definition = new ArmyDef { id = 975100, hp = 200, movement = 3, minAttack = 5, maxAttack = 5 };
        armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
        armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
        var unit = new TacticalUnit(1, 0, definition, 200, 200, 3, true, 1 << (int)CARRIER,
            0, 0, 0, 0, 100, 0, 0);
        int[][] links = [[1, 3], [0, 2], [1, 3], [0, 2]];
        var areas = links.Select((neighbors, id) => new TacticalArea(id, id is 0 or 3 ? 0 : 1,
            id is 0 or 3 ? 1 : 2, true, id == 3, false, id * 100, 0, NORMAL, NO_INSTALLATION,
            0, 0, 0, neighbors, id == 0 ? [unit] : id == 3 ? [unit with { Key = 3 }] : [],
            StrategicValue: id == 2 ? 500 : 0)).ToArray();
        var board = template with
        {
            Country = 0,
            Alliance = 1,
            Turn = 5,
            Areas = areas,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND, 500), new(1, "enemy", 2, DEFEAT_TYPE.LAND, 50),
                new(2, "ally", 1, DEFEAT_TYPE.LAND)],
            Policy = new() { Workers = 1, CombatDepth = 0 },
            LandingArmorReferenceHp = 130,
            Money = 1000,
            Industry = 500,
            MoneyIncome = 500,
            IndustryIncome = 0,
            PostAttackPlanning = true,
            PersistentPlanning = true,
            AdaptivePlanning = false,
            Cards = [],
            TransportCards = [],
            LandingCosts = [],
            CoverRecruits = [],
            EnemyProduction = [],
            ExpansionSites = null,
            LocalProductionSites = null,
            LandingAccess = null,
            Campaign = null,
            Maritime = null,
            Operational = null,
            CampaignState = new()
        };
        var open = new TacticalLandingAccess(board);
        Check(open.Threshold == 200 && open.BarrierHp(2) == 0 && !open.Allows(2)
            && new TacticalLandingAccess(board with { LandingArmorReferenceHp = 1000 }).Threshold == 200,
            "an open land corridor favors land attack; the default fixed 200 HP threshold is independent of armor definitions");
        TacticalSnapshot Blocked(int hp) => board with
        {
            Areas = areas.Select(a => a.Id == 1
            ? a with { Units = [unit with { Key = 10, Hp = hp, MaxHp = hp }] } : a).ToArray()
        };
        var hard = Blocked(201);
        var blocked = new TacticalLandingAccess(hard);
        Check(blocked.BarrierHp(2) == 201 && blocked.Allows(2) && !blocked.Allows(1)
            && !new TacticalLandingAccess(Blocked(200)).Allows(2),
            "all land routes must exceed the configured HP threshold; a directly adjacent defender is not itself a bypassable obstacle");
        var stacked = hard with
        {
            Areas = hard.Areas.Select(a => a.Id == 1 ? a with
            { Units = [unit with { Key = 10, Hp = 101 }, unit with { Key = 11, Hp = 100, Slot = 1 }] } : a).ToArray()
        };
        Check(new TacticalLandingAccess(stacked).BarrierHp(2) == 201,
            "route resistance includes the current HP of every stack layer instead of only the front or maximum HP");
        var defendedTarget = board with
        {
            Areas = areas.Select(a => a.Id == 2
            ? a with { Units = [unit with { Hp = 2000, MaxHp = 2000 }] } : a).ToArray()
        };
        Check(!new TacticalLandingAccess(defendedTarget).Allows(2),
            "a target's own garrison cannot justify a sea bypass that must fight that same garrison anyway");
        var alternative = hard with
        {
            Areas = hard.Areas.Select(a => a.Id == 0 ? a with { Neighbors = [1, 3, 4] }
            : a.Id == 2 ? a with { Neighbors = [1, 3, 4] } : a)
            .Append(areas[1] with { Id = 4, Neighbors = [0, 2] }).ToArray()
        };
        Check(!new TacticalLandingAccess(alternative).Allows(2),
            "one genuinely open alternative land route defeats the all-paths-blocked condition");
        Check(new TacticalLandingAccess(alternative with
        {
            Areas = alternative.Areas.Select(a => a.Id == 4
            ? a with { Units = [unit with { Hp = 300, MaxHp = 300 }] } : a).ToArray()
        }).Allows(2),
            "two separate blocked routes are compared by minimum cumulative HP rather than summing all paths");
        var viaAlly = board with { Areas = areas.Select(a => a.Id == 1 ? a with { Owner = 2, Alliance = 1 } : a).ToArray() };
        Check(new TacticalLandingAccess(viaAlly).Allows(2)
            && double.IsPositiveInfinity(new TacticalLandingAccess(viaAlly).BarrierHp(2))
            && TacticalMaritimeCampaign.Assess(viaAlly, CancellationToken.None).Active,
            "a corridor through allied land creates neither a direct national border nor an available land route");
        foreach (int corridorOwner in new[] { -1, 3 })
        {
            var corridor = board with
            {
                Countries = board.Countries.Append(new TacticalCountry(3, "neutral", (int)NEUTRAL, DEFEAT_TYPE.LAND)).ToArray(),
                Areas = areas.Select(a => a.Id == 1 ? a with
                {
                    Owner = corridorOwner,
                    Alliance = corridorOwner < 0 ? -1 : (int)NEUTRAL,
                    Units = []
                } : a).ToArray()
            };
            var access = new TacticalLandingAccess(corridor);
            Check(access.BarrierHp(2) == 0 && !access.Allows(2) && Prepare(corridor).Campaign.Landing == null,
                $"owner={corridorOwner}: an empty unowned or neutral corridor connects the enemy by land instead of authorizing landing");
            if (corridorOwner >= 0)
            {
                var defended = corridor with
                {
                    Areas = corridor.Areas.Select(a => a.Id == 1
                    ? a with { Units = [unit with { Key = 11, Hp = 201, MaxHp = 201 }] } : a).ToArray()
                };
                Check(new TacticalLandingAccess(defended).BarrierHp(2) == 201
                    && TacticalLandingAccess.BypassTarget(defended, 2) == 2 && Prepare(defended).Campaign.LandingGoal == 2,
                    "a neutral corridor's actual garrison HP enters the same 200 HP land-obstruction calculation and bypass execution marker");
            }
        }
        Check(new TacticalLandingAccess(hard with { Policy = board.Policy with { LandingLandBarrierExtraHp = 202 } }).Allows(2) == false,
            "the configurable HP threshold changes bypass eligibility through policy alone");
        Check(new TacticalLandingAccess(board with { Areas = areas.Select(a => a.Id == 1 ? a with { Enabled = false } : a).ToArray() }).Allows(2),
            "disabled land cannot establish a direct border or a viable land corridor");
        var tank = new ArmyDef { armyType = "tank", hp = 110 };
        var heavy = new ArmyDef { armyType = "heavytank", hp = 130 };
        Check(TacticalLandingAccess.ArmorReference([tank, heavy]) == 130
            && TacticalLandingAccess.ArmorReference([tank, heavy, new ArmyDef { armyType = "infantry", hp = 9999 }]) == 130,
            "armor reference uses base definitions rather than current commander unit HP");
        TacticalSnapshot Prepare(TacticalSnapshot snapshot)
        {
            if (snapshot.AdaptivePlanning)
                return TacticalLongTermPlanning.Prepare(snapshot with { Campaign = null }, CancellationToken.None);
            snapshot = snapshot with
            {
                LandingAccess = TacticalLandingAccess.Resolve(snapshot),
                Maritime = TacticalMaritimeCampaign.Assess(snapshot, CancellationToken.None)
            };
            return snapshot with { Campaign = new(snapshot, CancellationToken.None) };
        }
        var planned = Prepare(hard);
        Check(planned.Campaign.LandingGoal == 2 && Prepare(board).Campaign.Landing == null,
            "actual persistent planning admits a blocked-road bypass and rejects the same target when the road is open");
        var cleared = Prepare(board with { CampaignState = planned.Campaign.State });
        Check(cleared.Campaign.Landing == null && cleared.Campaign.State.LandingLossTurn == -1,
            "clearing a land obstruction cancels the obsolete sea objective without pretending the assault force was wiped out");
        Check(new TacticalSeaRoutes(new(board, CancellationToken.None), new double[4]).Find(board.Areas[0], unit) == null
            && new TacticalSeaRoutes(new(board, CancellationToken.None), new double[4]).Find(board.Areas[3], unit)?.Landing == 2,
            "optional fresh sea missions obey the same gate while existing sea passengers may still land safely");
        var indexed = hard with { LandingAccess = blocked };
        var seaChange = indexed with
        {
            Areas = indexed.Areas.Select(a => a.Id == 3
            ? a with { Owner = -1, Alliance = -1, Units = [] } : a.Id == 0 ? a with { Units = [] } : a).ToArray()
        };
        Check(ReferenceEquals(TacticalLandingAccess.Resolve(seaChange), blocked)
            && !ReferenceEquals(TacticalLandingAccess.Resolve(indexed with { Areas = board.Areas }), blocked),
            "sea ownership and own stack changes reuse the land field while changed enemy HP invalidates it");
        Check(!ReferenceEquals(TacticalLandingAccess.Resolve(indexed with { AdaptivePlanning = true }), blocked),
            "switching planning versions rebuilds the landing access capabilities");
        int[][] secondLinks = [[1], [0, 2], [1, 3], [2, 4], [3]];
        var island = board with
        {
            AdaptivePlanning = true,
            Policy = board.Policy with { SeaControlMaxPlans = 0 },
            Areas = secondLinks.Select((neighbors, id) => areas[0] with
            {
                Id = id,
                Neighbors = neighbors,
                Sea = id == 3,
                Owner = id is 0 or 4 ? 0 : id == 3 ? -1 : 1,
                Alliance = id is 0 or 4 ? 1 : id == 3 ? -1 : 2,
                Units = id is 0 or 4 ? [unit with { Key = 100 + id }] : [],
                StrategicValue = id == 2 ? 500 : 0
            }).ToArray()
        };
        var second = new TacticalLandingAccess(island);
        Check(second.BarrierHp(2) == 0 && !second.Allows(2) && second.SecondFront.Opens(2, 4)
            && !second.SecondFront.Opens(2, 0) && second.SecondFront.Sources(island).SequenceEqual([4]),
            "second fronts bypass no HP gate but must embark from another safe island instead of the fighting mainland");
        var secondPlan = Prepare(island);
        Check(secondPlan.Campaign.Landing is { Target: 2, Origin: 4, SecondFront: true }
            && TacticalLandingAccess.BypassTarget(secondPlan, 2) == 2,
            "persistent planning selects the actual separate island source for an open-corridor second front");
        foreach (int owner in new[] { -1, 3, 2 })
        {
            var corridor = island with
            {
                Areas = island.Areas.Select(a => a.Id == 1 ? a with
                { Owner = owner, Alliance = owner == 2 ? 1 : owner == 3 ? (int)NEUTRAL : -1 } : a).ToArray()
            };
            // Keep a genuine hostile front at home while varying the transit corridor.
            corridor = corridor with
            {
                Areas = corridor.Areas.Select(a => a.Id == 0 ? a with { Neighbors = [1, 5] } : a)
                .Append(island.Areas[1] with { Id = 5, Neighbors = [0] }).ToArray()
            };
            Check(new TacticalLandingAccess(corridor).SecondFront.Opens(2, 4) == (owner != 2),
                $"second-front transit owner={owner}: neutral and unowned land connect fronts; allied land does not");
        }
        var unsafeIsland = island with
        {
            Areas = island.Areas.Select(a => a.Id == 4 ? a with { Neighbors = [3, 5] } : a)
            .Append(island.Areas[1] with { Id = 5, Neighbors = [4] }).ToArray()
        };
        Check(!new TacticalLandingAccess(unsafeIsland).SecondFront.Opens(2, 4),
            "an island with its own hostile land front cannot supply the second-front exception");
        var discretionary = hard with
        {
            AdaptivePlanning = true,
            Policy = hard.Policy with { LandingLandBypassPreference = .001, SeaControlMaxPlans = 0 }
        };
        Check(TacticalLandingAccess.Resolve(discretionary).Allows(2) && Prepare(discretionary).Campaign.Landing == null,
            "exceeding the land HP barrier grants eligibility without forcing an inferior sea campaign");
        return checks;
    }
}
