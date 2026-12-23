using System.Text.Json;
using WC2.AI;

namespace WC2;

internal static class TacticalMaritimePlansSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Maritime plans: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, bool navy = false)
        {
            var definition = new ArmyDef { id = 980000 + checked((int)key), hp = 200, movement = 3,
                minAttack = 5, maxAttack = 5, isNavy = navy };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            return new(key, 0, definition, 200, 200, 3, true, navy ? 0 : 1 << (int)CARRIER, 0, 0, 0, 0, 100, 0, 0);
        }
        var passenger = Unit(1);
        var enemy = Unit(2, true);
        // Direct sea lane 1-2-3; alternate lane 1-5-6-7-3.
        int[][] links = [[1], [0, 2, 5], [1, 3], [2, 4, 7], [3, 8], [1, 6], [5, 7], [6, 3], [4]];
        var areas = links.Select((neighbors, id) => new TacticalArea(id,
            id is 0 or 1 ? 0 : id is 4 or 8 ? 1 : -1,
            id is 0 or 1 ? 1 : id is 4 or 8 ? 2 : -1,
            true, id is not (0 or 4 or 8), false, id * 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0,
            neighbors, id == 1 ? [passenger] : [], StrategicValue: id == 0 ? 500 : 0)).ToArray();
        var board = template with { Country = 0, Alliance = 1, Turn = 2, Areas = areas,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND), new(2, "ally", 1, DEFEAT_TYPE.LAND)],
            AdaptivePlanning = true, PersistentPlanning = true, PostAttackPlanning = true, Topology = null,
            Campaign = null, CampaignState = new(), Maritime = null, Operational = null, Expeditions = null,
            Cards = [], TransportCards = [], LandingCosts = [], Money = 10000, Industry = 10000,
            Policy = new() { Workers = 1, ReserveFraction = 0, EmergencyReserveFraction = 0 } };
        var operation = new AiOperation(AiOperationKind.Landing, 0, 4, 0, 2, 3, 0, true);
        var voyage = TacticalLandingVoyage.Review(board, operation, CancellationToken.None);
        Check(voyage.RouteAreas.SequenceEqual([1, 2, 3]) && voyage.InitialContactTurns == 2
            && voyage.ExpectedContactTurn == 3, "landing contact ETA uses actual embarked assault and sea-only path");
        var blocked = board with { Areas = areas.Select(a => a.Id == 2 ? a with { Owner = 2, Alliance = 1, Units = [Unit(3, true)] } : a).ToArray() };
        var detour = TacticalLandingVoyage.Review(blocked, voyage, CancellationToken.None);
        Check(detour.RouteAreas.SequenceEqual([1, 5, 6, 7, 3]) && !detour.RequiresBreakthrough && detour.RouteBlocker == -1,
            "new allied obstruction cancels the original route and replans a legal detour without attacking allies");
        Check(detour.VoyageStartedTurn == voyage.VoyageStartedTurn && detour.ExpectedContactTurn == voyage.ExpectedContactTurn,
            "detouring preserves the original contact budget across planning revisions");
        var sealedOff = blocked with { Areas = blocked.Areas.Select(a => a.Id == 5
            ? a with { Owner = 2, Alliance = 1, Units = [Unit(4, true)] } : a).ToArray() };
        var cancelled = TacticalLandingVoyage.Review(sealedOff, voyage, CancellationToken.None);
        Check(cancelled.RouteAreas == null && !cancelled.RequiresBreakthrough && cancelled.RouteBlocker == -1,
            "all allied lanes blocked clears stale route and cannot create an allied breakthrough target");
        var ownFull = blocked with { Areas = blocked.Areas.Select(a => a.Id == 2
            ? a with { Owner = 0, Units = Enumerable.Range(10, AREA_RENDER_ARMY_LIMIT).Select(i => Unit(i, true)).ToArray() } : a).ToArray() };
        Check(!TacticalLandingVoyage.Review(ownFull, voyage, CancellationToken.None).RouteAreas.Contains(2),
            "full domestic troop stacks also force a fresh capacity-aware sea route");
        var hostile = blocked with { Areas = blocked.Areas.Select(a => a.Id == 2 ? a with { Owner = 1, Alliance = 2, Units = [enemy] } : a).ToArray(),
            Policy = board.Policy with { LandingRouteToleranceTurns = 1 } };
        var breakthrough = TacticalLandingVoyage.Review(hostile, voyage, CancellationToken.None);
        Check(breakthrough.RequiresBreakthrough && breakthrough.RouteBlocker == 2 && breakthrough.RouteAreas.SequenceEqual([1, 2, 3]),
            "enemy obstruction exceeding the contact tolerance requests a hostile breakthrough instead of endless detours");
        var forgiving = TacticalLandingVoyage.Review(hostile with { Policy = board.Policy }, voyage, CancellationToken.None);
        Check(!forgiving.RequiresBreakthrough && forgiving.RouteAreas.Contains(5),
            "an enemy detour within the configurable tolerance remains a detour");
        var atShore = board with { Areas = areas.Select(a => a.Id == 1 ? a with { Units = [] }
            : a.Id == 3 ? a with { Owner = 0, Alliance = 1, Units = [passenger] } : a).ToArray() };
        var contact = TacticalLandingVoyage.Review(atShore, operation, CancellationToken.None);
        Check(contact.InitialContactTurns == 0 && contact.PredictedContactTurn == board.Turn,
            "any adjacency to the landing shore counts as contact without reaching a designated staging sea");
        var restored = JsonSerializer.Deserialize<AiCampaignState>(JsonSerializer.Serialize(new AiCampaignState { Operations = [breakthrough] }));
        restored.Validate(areas.Length);
        Check(restored.Operations[0].RouteAreas.SequenceEqual(breakthrough.RouteAreas)
            && restored.Operations[0].ExpectedContactTurn == breakthrough.ExpectedContactTurn,
            "landing deadline and obstruction state survive campaign serialization");

        var coastalBoard = board with { Areas = areas.Select(a => a.Id == 3 ? a with { Owner = 1, Alliance = 2, Units = [enemy] }
            : a.Id == 1 ? a with { Units = [] }
            : a.Id == 6 ? a with { Owner = 0, Alliance = 1, Units = [Unit(5, true)] } : a).ToArray() };
        var coasts = TacticalCoastalDefense.Plan(coastalBoard, CancellationToken.None);
        Check(coasts.Any(o => o.Origin == 0 && o.ThreatArea == 3),
            "offshore enemy creates pre-contact defense of a valuable domestic coast");
        var arrived = coastalBoard with { Areas = coastalBoard.Areas.Select(a => a.Id == 3 ? a with { Units = [] }
            : a.Id == 1 ? a with { Owner = 1, Alliance = 2, Units = [enemy] } : a).ToArray() };
        Check(TacticalCoastalDefense.Plan(arrived, CancellationToken.None).Length == 0,
            "an enemy already adjoining our shore transfers to ordinary combat instead of pre-contact defense");
        coastalBoard = coastalBoard with { Campaign = new(coastalBoard, CancellationToken.None) };
        Check(TacticalCoastalDefensePlanner.Plan(coastalBoard, new(), CancellationToken.None).Any(p => p.Action == AiAction.Move),
            "coastal defense produces a legal navy interception move");
        var escorting = coastalBoard with { Areas = coastalBoard.Areas.Select(a => a.Id == 6 ? a with { Units = [Unit(5, true), passenger] } : a).ToArray() };
        Check(!TacticalCoastalDefensePlanner.Plan(escorting, new(), CancellationToken.None).Any(p => p.Action == AiAction.Move),
            "coastal defense cannot strip a passenger convoy of its screen");
        var navyCard = new TacticalCard(750, 6, 0, -1, AiSpend.Reinforcement, 1, 0, enemy.Definition.id, 100,
            -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: Unit(30, true));
        Check(TacticalCoastalDefensePlanner.Plan(coastalBoard with { Cards = [navyCard] }, new(), CancellationToken.None)
            .Any(p => p.Card?.Id == 750), "coastal defense can request a real available navy purchase");
        var enough = coastalBoard with { Cards = [navyCard], Areas = coastalBoard.Areas.Select(a => a.Id == 1
            ? a with { Owner = 0, Alliance = 1, Units = [Unit(31, true), Unit(32, true)] } : a).ToArray() };
        Check(!TacticalCoastalDefensePlanner.Plan(enough, new(), CancellationToken.None).Any(),
            "sufficient existing near-coast navy stops redundant defense recruitment and diversion");
        var preparedBreakthrough = hostile with { CampaignState = new() { Operations = [breakthrough] } };
        preparedBreakthrough = TacticalLongTermPlanning.Prepare(preparedBreakthrough, CancellationToken.None);
        Check(TacticalLandingBreakthroughPlanner.Plan(preparedBreakthrough, new(), CancellationToken.None)
            .Any(p => p.Action == AiAction.Attack && p.Target == 2)
            || preparedBreakthrough.LandingRegion.Clusters.Any(c => c.NextStep(1) == 5),
            "a hostile obstruction is either cleared by legal fire or bypassed by the selected timed cluster route");
        var alliedReplan = blocked with { CampaignState = preparedBreakthrough.Campaign.State };
        alliedReplan = TacticalLongTermPlanning.Prepare(alliedReplan, CancellationToken.None);
        Check(!TacticalLandingBreakthroughPlanner.Plan(alliedReplan, new(), CancellationToken.None).Any(),
            "an enemy blocker becoming allied cancels clearing attacks and replans the route");

        var landed = board with { Areas = areas.Select(a => a.Id == 4
            ? a with { Owner = 0, Alliance = 1, Units = [passenger] } : a).ToArray() };
        var bridgehead = TacticalBridgeheadLifecycle.FromLanding(operation, landed);
        Check(bridgehead.Kind == AiOperationKind.BridgeheadExpansion && bridgehead.ExpansionRing.SequenceEqual([8]),
            "a landing starts expansion of only its first eligible neighboring land ring");
        Check(TacticalBridgeheadLifecycle.FromLanding(operation, landed with { AdaptivePlanning = false }).Kind == AiOperationKind.Foothold,
            "v4 saves retain the existing foothold lifecycle");
        var secured = landed with { Areas = landed.Areas.Select(a => a.Id == 8 ? a with { Owner = 2, Alliance = 1 } : a).ToArray() };
        var holding = TacticalBridgeheadLifecycle.Review(bridgehead, secured);
        Check(holding.RingSecuredTurn == secured.Turn, "allied ownership secures the ring and starts a full-round hold");
        Check(TacticalBridgeheadLifecycle.Review(holding, secured) != null
            && TacticalBridgeheadLifecycle.Review(holding, secured with { Turn = secured.Turn + 1 }) == null,
            "bridgehead completes after holding one full round, never during the same turn");
        Check(TacticalBridgeheadLifecycle.Review(holding, landed).RingSecuredTurn == -1,
            "losing ring control interrupts and resets the holding interval");
        Check(!TacticalPlanConstraints.AllowsBridgeheadHold(secured, [holding],
            new(AiAction.Move, 4, 3, 0, passenger.Key, 1, "leave", Destination: 3)),
            "a secured bridgehead retains its existing last guard during the hold");
        var build = new TacticalCard(700, 4, 0, -1, AiSpend.Construction, 1, 0, -1, 0, -1, 0, CITY, NO_INSTALLATION);
        var choice = new TacticalRecruitCost(701, passenger.Definition.id, 1, 0, 100, Unit(20));
        landed = landed with { Expeditions = new(new(), [], new() { [4] = new([new(4, 4, build, new([choice]))]) }),
            CampaignState = new() { Operations = [bridgehead] } };
        landed = landed with { Campaign = new(landed, CancellationToken.None) };
        var expansion = TacticalBridgeheadPlanner.Plan(landed, new(), CancellationToken.None).ToArray();
        Check(expansion.Any(p => p.Sequence.Commands.Any(c => c.Card?.Id == 700)
            && p.Sequence.Commands.Any(c => c.Card?.Id == 701)
            && p.Sequence.Commands.Last().Destination == 8),
            "bridgehead plans a single native build-recruit-expand chain into the ring");
        var emptyAnchor = landed with { Areas = landed.Areas.Select(a => a.Id == 4 ? a with { Units = [] } : a).ToArray() };
        Check(TacticalBridgeheadPlanner.Plan(emptyAnchor, new(), CancellationToken.None)
            .Any(p => p.Sequence.Commands.Any(c => c.Card?.Id == 701)),
            "an owned empty bridgehead can recruit without inventing an existing passenger");
        Check(!TacticalBridgeheadPlanner.Plan(landed with { Money = 1 }, new(), CancellationToken.None)
            .Any(p => p.Sequence.Commands.Any(c => c.Card?.Id == 701)),
            "the complete building and recruitment chain must fit one real treasury");
        var blockedRing = landed with { Areas = landed.Areas.Select(a => a.Id == 8
            ? a with { Units = Enumerable.Range(40, 4).Select(i => Unit(i) with { Hp = 2000, MaxHp = 2000 }).ToArray() }
            : a).ToArray() };
        var holdingDrafts = TacticalBridgeheadPlanner.Plan(blockedRing, new(), CancellationToken.None).ToArray();
        Check(holdingDrafts.Any(p => p.Sequence.Commands.Any(c => c.Card?.Id == 701)
            && !p.Sequence.Commands.Any(c => c.Action is AiAction.Move or AiAction.Attack)),
            "a blocked expansion ring can recruit a holding force without inventing an immediately profitable attack");
        var funding = TacticalMaritimeFunding.Assess(blockedRing, CancellationToken.None);
        Check(funding.LandUrgent && funding.Money >= 2 && funding.Industry == 0,
            "bridgehead funding includes its actual build-recruit quote even on ordinary low-value land");
        var shipDraft = new TacticalCard(780, 1, 0, -1, AiSpend.Reinforcement,
            blockedRing.Money, 0, enemy.Definition.id, 100, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: enemy);
        Check(!new AiBudgetState().Allows(shipDraft, blockedRing with { MaritimeFunding = funding }, true),
            "even an emergency fleet purchase cannot spend the locally usable bridgehead reinforcement budget");
        TacticalCampaignSelfTest.SaveChecks(new() { Operations = [breakthrough, holding, coasts[0]] }, Check, "tactical-v5");
        return checks;
    }
}
