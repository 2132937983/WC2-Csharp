using WC2.AI;

namespace WC2;

internal static class TacticalLandingSupportSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Landing support: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var definition = new ArmyDef { id = 975200, hp = 200, movement = 3, minAttack = 4, maxAttack = 4 };
        armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
        armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
        var troop = new TacticalUnit(1, 0, definition, 200, 200, 3, true, 1 << (int)CARRIER, 0, 0, 0, 0, 200, 0, 0);
        int[][] links = [[1], [0, 2], [1]];
        var board = template with
        {
            Country = 0,
            Alliance = 1,
            AdaptivePlanning = true,
            PersistentPlanning = true,
            Policy = new() { Workers = 1, CombatDepth = 0 },
            Money = 1000,
            Industry = 500,
            Areas = links.Select((neighbors, id) => new TacticalArea(id, 0, 1, true, id == 0, false,
                id * 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, neighbors,
                id == 0 ? Enumerable.Range(1, 3).Select(key => troop with { Key = key, Slot = key - 1 }).ToArray() : [])).ToArray(),
            Cards = [],
            CoverRecruits = [],
            TransportCards = [],
            Campaign = null,
            CampaignState = new(),
            Maritime = null,
            Operational = null,
            LandingAccess = null,
            LocalProductionSites = null,
            Expeditions = null,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND)],
            GarrisonReserved = []
        };
        TacticalCommand Land(long key) => new(AiAction.Move, 0, 1, key, 1);
        Check(TacticalLandingBatches.Allows(board, [Land(1), Land(2)])
            && !TacticalLandingBatches.Allows(board, [Land(1), Land(2), Land(3)]),
            "one proposed landing batch is bounded without changing native stack capacity");
        var recruit = new TacticalCard(975200, 1, 0, -1, AiSpend.Reinforcement, 10, 0, definition.id, 1,
            -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: troop);
        var occupied = board with
        {
            Cards = [recruit],
            Areas = board.Areas.Select(a => a.Id == 1 ? a with
            { Units = Enumerable.Range(10, AREA_RENDER_ARMY_LIMIT - 1).Select(key => troop with { Key = key }).ToArray() } : a).ToArray()
        };
        Check(!TacticalLandingBatches.HasRoom(occupied, occupied.Areas[1])
            && !TacticalLandingBatches.Allows(occupied, [Land(1)])
            && TacticalLandingBatches.HasRoom(occupied with { Money = 0 }, occupied.Areas[1]),
            "an affordable local recruit keeps the last slot; an unaffordable recruit does not reserve space");
        var landed = TacticalProposalProjection.Apply(board, new(AiAction.Move, 0, 1, 0, 1, 1, "batch",
            Destination: 1, Sequence: new([Land(1), Land(2)])), new(board, CancellationToken.None));
        Check(landed != null && TacticalLandingBatches.Allows(landed, [Land(3)]),
            "a fresh batch may land remaining troops in the same turn after checking actual occupancy");
        var fragileDefinition = new ArmyDef { hp = 80, movement = 3 };
        armydef_internal.SetDefaultCombatProfile(fragileDefinition.combat.attack);
        armydef_internal.SetDefaultCombatProfile(fragileDefinition.combat.counter);
        fragileDefinition.combat.counter.range.minRange = fragileDefinition.combat.counter.range.maxRange = 2000;
        var fragile = troop with { Key = 9, Definition = fragileDefinition, Hp = 80, MaxHp = 80 };
        var seaGroup = board.Areas[0] with { Units = [troop, fragile] };
        Check(!TacticalLandingBatches.CanLeaveSea(board, seaGroup, troop.Key)
            && TacticalLandingBatches.CanLeaveSea(board, seaGroup, fragile.Key)
            && TacticalLandingBatches.CanLeaveSea(board, seaGroup with { Units = [troop, fragile, troop with { Key = 8 }] }, troop.Key),
            "partial landing preserves the last offshore screen for an individually fragile non-counter unit");
        var heal = new TacticalCard(975201, 1, 0, 20, AiSpend.Enhancement, 10, 0, 0, 0, -1, 80,
            NO_CONSTRUCTION, NO_INSTALLATION, HealingProfile: new(100, true, true));
        var wounded = troop with { Key = 20, Hp = 40 };
        var healingBoard = board with
        {
            Cards = [heal],
            Areas = board.Areas.Select(a => a with
            {
                Sea = false,
                Units = a.Id == 1 ? [wounded] : a.Id == 2 ? [wounded with { Key = 21 }, troop with { Key = 22 }] : []
            }).ToArray()
        };
        var pressure = new double[3];
        var gathered = TacticalHealingGatherPlanner.Plan(healingBoard, pressure, new(),
            new(healingBoard, pressure, CancellationToken.None), CancellationToken.None).Single();
        Check(gathered.Sequence.Commands.Count == 2 && gathered.Sequence.Commands[0].UnitKey == 21
            && gathered.Sequence.Commands[1].Card == heal,
            "a whole-stack healing capability gathers the severely wounded neighbor and leaves healthy troops in place");
        var healed = TacticalProposalProjection.Apply(healingBoard, gathered, new(healingBoard, CancellationToken.None));
        Check(healed != null && healed.Areas[1].Units.Length == 2 && healed.Areas[1].Units.All(u => u.Hp == 200)
            && healed.Money == 990 && healingBoard.Areas[2].Units[0].Hp == 40,
            "projection heals newly gathered troops once, charges once and leaves the source snapshot untouched");
        var guarded = healingBoard with
        {
            Areas = healingBoard.Areas.Select(a => a.Id == 2 ? a with
            { StrategicValue = healingBoard.Policy.GarrisonValueThreshold, Units = [wounded with { Key = 21 }] } : a).ToArray()
        };
        Check(!TacticalHealingGatherPlanner.Plan(guarded, pressure, new(), new(guarded, pressure, CancellationToken.None),
            CancellationToken.None).Any(), "healing cannot strip a high-value location's only guard");
        var navyDef = new ArmyDef { id = 975202, hp = 400, movement = 3, minAttack = 40, maxAttack = 40, isNavy = true };
        armydef_internal.SetDefaultCombatProfile(navyDef.combat.attack);
        armydef_internal.SetDefaultCombatProfile(navyDef.combat.counter);
        var enemyShip = troop with { Key = 90, Definition = navyDef, Hp = 400, MaxHp = 400 };
        var exposed = board with
        {
            PostAttackPlanning = true,
            Areas = board.Areas.Select(a => a with
            {
                Sea = true,
                Owner = a.Id == 2 ? 1 : 0,
                Alliance = a.Id == 2 ? 2 : 1,
                Units = a.Id == 0 ? [troop] : a.Id == 2 ? [enemyShip] : []
            }).ToArray()
        };
        var passage = new TacticalVoyagePreferences(exposed, CancellationToken.None);
        Check(!passage.CanMove(troop, 0, 1) && !passage.Allows([new(AiAction.Move, 0, 1, troop.Key, 1)]),
            "unescorted transport cannot approach a coast exposed to an actual next-turn naval attack");
        var quietSea = exposed with { Areas = exposed.Areas.Select(a => a.Id == 2 ? a with { Units = [] } : a).ToArray() };
        Check(new TacticalVoyagePreferences(quietSea, CancellationToken.None).CanMove(troop, 0, 1),
            "quiet sea stops remain available without requiring a naval escort");
        var escort = enemyShip with { Key = 91 };
        var escorted = exposed with { Areas = exposed.Areas.Select(a => a.Id == 0 ? a with { Units = [escort, troop] } : a).ToArray() };
        Check(new TacticalVoyagePreferences(escorted, CancellationToken.None).Allows(
            [new(AiAction.Move, 0, 1, escort.Key, 1), new(AiAction.Move, 0, 1, troop.Key, 1)]),
            "a naval escort arriving earlier in the same batch can cover the transport's sea stop");
        var departed = exposed with { Areas = exposed.Areas.Select(a => a.Id == 1 ? a with { Units = [escort] } : a).ToArray() };
        Check(!new TacticalVoyagePreferences(departed, CancellationToken.None).Allows(
            [new(AiAction.Move, 1, 0, escort.Key, 0), new(AiAction.Move, 0, 1, troop.Key, 1)]),
            "a ship which already left the destination cannot provide phantom cover");
        var rangedDef = new ArmyDef { id = 975203, hp = 200, movement = 3, minAttack = 4, maxAttack = 4 };
        armydef_internal.SetDefaultCombatProfile(rangedDef.combat.attack);
        armydef_internal.SetDefaultCombatProfile(rangedDef.combat.counter);
        rangedDef.combat.attack.range.shape = COMBAT_RANGE_CIRCLE;
        rangedDef.combat.attack.range.maxRange = 3000;
        var ranged = troop with { Definition = rangedDef };
        var landSupport = exposed with
        {
            Areas = exposed.Areas.Select(a => a with
            {
                Sea = a.Id == 1,
                Units = a.Id == 0 ? [ranged] : a.Id == 2 ? [troop with { Key = 92 }] : []
            }).ToArray(),
            CampaignState = new() { Operations = [new(AiOperationKind.Landing, 0, 2, 0, 0, 1, 200)] }
        };
        Check(new TacticalVoyagePreferences(landSupport, CancellationToken.None).SupportsFromLand(ranged, 0)
            && !new TacticalVoyagePreferences(landSupport, CancellationToken.None).CanMove(ranged, 0, 1, true),
            "effective shore-based fire support stays ashore even when a sea escort is available");
        var tooFar = landSupport with { Areas = landSupport.Areas.Select(a => a.Id == 2 ? a with { X = 1000 } : a).ToArray() };
        Check(!new TacticalVoyagePreferences(tooFar, CancellationToken.None).SupportsFromLand(ranged, 0),
            "a support unit which cannot actually reach the landing front may still plan an overseas deployment");
        var funded = quietSea with
        {
            Money = 150,
            Industry = 70,
            MaritimeFunding = new(80, 30, true),
            LandingCosts = [new(2, 1, 2, 30, 20)],
            Areas = quietSea.Areas.Select(a => a with
            {
                Sea = a.Id == 1,
                Units = a.Id == 0 ? [troop, troop with { Key = 2 }] : []
            }).ToArray(),
            CampaignState = new() { Operations = [new(AiOperationKind.Landing, 0, 2, 0, 0, 1, 0)] }
        };
        var funding = funded.MaritimeFunding;
        Check(funding.CanPrepare(funded, 30, 10, 2) && !funding.CanPrepare(funded with { Money = 139 }, 30, 10, 2)
            && !funding.CanPrepare(funded with { Industry = 59 }, 30, 10, 2),
            "transport preparation must fund land commitments and the landing seed in both currencies");
        var ticket = recruit with { Area = 0, UnitKey = troop.Key, Recruit = null, Buff = (int)CARRIER, Money = 30, Industry = 10 };
        Check(!new TacticalVoyagePreferences(funded, CancellationToken.None).Allows(
            [new(AiAction.Card, 0, 0, 1, Card: ticket), new(AiAction.Move, 0, 1, 1, 1, Embarkation: true),
                new(AiAction.Card, 0, 0, 2, Card: ticket with { UnitKey = 2 }), new(AiAction.Move, 0, 1, 2, 1, Embarkation: true)]),
            "several individually affordable transport purchases cannot reuse the same reserved land and seed funds");
        Check(!funding.DeferLanding(funded, 2) && funding.DeferLanding(funded with { Money = 109 }, 2),
            "landing intent is suspended when land commitments leave insufficient local development funding");
        var equalQuotes = funded with { Money = 120, LandingCosts = [new(2, 1, 2, 30, 20), new(2, 3, 4, 50, 10)] };
        Check(funding.CanPrepare(equalQuotes, 0, 0, 2)
            && !funding.CanPrepare(equalQuotes with { LandingCosts = equalQuotes.LandingCosts.Reverse().ToArray() }, 0, 0, 2),
            "cached equal-cost landing quotes preserve original ordering and invalidate when the quote array changes");
        var fallback = funded with { Money = 120, LandingCosts = [], Cards = [recruit] };
        Check(funding.CanPrepare(fallback, 0, 0, 2)
            && !funding.CanPrepare(fallback with { Cards = [recruit with { Money = 90 }] }, 0, 0, 2)
            && funding.CanPrepare(equalQuotes with { Money = 80 }, 0, 0, 2, preserveSeed: false),
            "draft quote indexes refresh with new cards while live balances and the seed switch remain uncached");
        var localQuotes = funded with
        {
            Cards = [recruit with { Area = 0, Money = 20 }],
            CoverRecruits = [recruit with { Area = 1, Money = 10 }],
            LocalProductionSites = new()
            {
                [1] = new([new(1, 1, recruit with { Money = 3 },
                new([new(1, definition.id, 5, 0, 1, troop)]))])
            }
        };
        var quoteIndex = new TacticalLandFundingQuotes(localQuotes, TacticalUnitStrength.EvaluatePower);
        Check(quoteIndex.Find([0]) is { Money: 20 } && quoteIndex.Find([0, 1]) is { Money: 8 }
            && quoteIndex.Find([2]) == null,
            "land funding indexes native drafts, cover recruits and complete build-plus-recruit prices within the requested scope");
        var tieQuotes = localQuotes with
        {
            Cards = [recruit with { Area = 0, Money = 10, Industry = 5 },
            recruit with { Area = 1, Money = 20, Industry = 0 }],
            CoverRecruits = [],
            LocalProductionSites = null
        };
        Check(new TacticalLandFundingQuotes(tieQuotes, TacticalUnitStrength.EvaluatePower).Find([1, 0]) is { Money: 10, Industry: 5 },
            "equal reinforcement efficiencies retain nationwide quote order regardless of local scope enumeration order");
        return checks;
    }
}
