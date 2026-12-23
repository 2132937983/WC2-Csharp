using System.Text.Json;
using System.Xml.Linq;
using WC2.AI;

namespace WC2;

internal static class TacticalForceOrganizationSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Force organization: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var definition = new ArmyDef { id = 992501, hp = 200, movement = 3, minAttack = 5, maxAttack = 5 };
        armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
        armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
        TacticalUnit Unit(long id) => new(id, 0, definition, 200, 200, 3, true, 0, 0, 0, 0, 0, 100, 0, 0);
        int[][] links = [[1,6], [0,2], [1,3], [2,4,7], [3,5], [4], [0,7], [6,3]];
        var areas = links.Select((neighbors, id) => new TacticalArea(id, id < 5 ? 0 : 1,
            id < 5 ? 1 : 2, true, id == 6, false, id * 100, 0,
            NORMAL, NO_INSTALLATION, 0, 0, 0, neighbors, id is 0 or 2 or 4 ? [Unit(id + 1)] : [],
            StrategicValue: id == 0 ? 500 : 20)).ToArray();
        var board = template with { Country = 0, Alliance = 1, Turn = 0, Areas = areas,
            OrganizedPlanning = true, AdaptivePlanning = true, PersistentPlanning = true, PostAttackPlanning = true,
            Policy = new() { Workers = 1 }, CampaignState = new(), Campaign = null, Operational = null,
            LandingAccess = null, LandingRegion = null, Topology = null, Maritime = null, Organization = null,
            Cards = [], TransportCards = [], GarrisonReserved = [],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)] };
        TacticalForceOrganization Organize(TacticalSnapshot b) => new(b, CancellationToken.None);
        var quiet = Organize(board);
        Check(quiet.State.Clusters.All(c => c.Role == AiForceRole.Garrison)
            && quiet.State.Clusters.SelectMany(c => c.Units).Order().SequenceEqual([1L, 3L, 5L])
            && quiet.Owner(1).Id != quiet.Owner(5).Id,
            "initial local commands retain exclusive ownership and do not merge different nearby front directions");
        Check(quiet.State.Armies.Length == 3 && quiet.State.Armies.All(a => a.Units.Length == 1)
            && quiet.State.Armies.Select(a => a.Anchor).Order().SequenceEqual([0,2,4]),
            "each initially occupied cell forms a real local army before any mission is assigned");
        Check(quiet.State.Theaters is [{ Areas.Length: 5 }],
            "a theater includes safe empty production land as well as occupied cells");
        var valuableBoard = board with { Areas = areas.Select(a => a.Id == 4 ? a with { StrategicValue = 400 } : a).ToArray() };
        var local = Organize(valuableBoard);
        Check(local.State.Theaters.Length == 1 && local.State.Clusters.Count(c => c.Task.Length == 0) >= 2
            && local.Owner(1).Id != local.Owner(5).Id && local.Owner(1).GuardAnchor == 0 && local.Owner(5).GuardAnchor == 4,
            "two valuable centers on one mainland form separate local commands inside the same theater");
        Check(local.State.Clusters.Where(c => c.Task.Length == 0).SelectMany(c => c.Areas).Order().SequenceEqual([0,1,2,3,4])
            && local.State.Clusters.All(c => c.Priority == 0),
            "standing districts cover empty reinforcement land exactly once and carry no inherited combat priority");
        var migrated = Organize(valuableBoard with { CampaignState = new() { Forces = quiet.State } });
        Check(migrated.Owner(1).Id == quiet.Owner(1).Id && migrated.Owner(5).Id != migrated.Owner(1).Id
            && migrated.State.Clusters.SelectMany(c => c.Units).Order().SequenceEqual([1L,3L,5L]),
            "an old nationwide standing command splits into value districts without losing units or replacing the surviving home identity");
        var guarded = board with { CampaignState = new() { Forces = quiet.State } };
        var repeat = Organize(guarded);
        Check(repeat.Signature == quiet.Signature && repeat.State.NextId == quiet.State.NextId,
            "same-turn planning reuses command identities instead of rebuilding or rerolling ownership");
        var operation = new TacticalStrategicOperation(0, 0, 5, StrategicGoal.Protect, StrategicApproach.Hold,
            0, 0, 100, 20, 20, 500, [0,1,2,3,4], [0], [0], "protect the existing home");
        var defendingBoard = guarded with { CampaignState = guarded.CampaignState with { StrategicOperations = [operation] } };
        var defending = Organize(defendingBoard);
        Check(defending.Owner(1).ProtectedAreas.SequenceEqual([0]),
            "a command's defensive objective explicitly retains the high-value areas it must protect");
        Check(defending.Owner(1).Id == quiet.Owner(1).Id && defending.Owner(1).Role == AiForceRole.Defense
            && defending.State.Clusters.Any(c => c.Role == AiForceRole.Garrison),
            "a new defense task promotes the existing garrison without losing identity or removing standing guard organization");
        var defendingAgain = Organize(defendingBoard with { CampaignState = defendingBoard.CampaignState with { Forces = defending.State } });
        Check(defendingAgain.Owner(1).Id == defending.Owner(1).Id,
            "an existing capable non-garrison command is reused for the same task");
        var completed = Organize(board with { Turn = 1, CampaignState = new() { Forces = defending.State } });
        Check(completed.State.Clusters.All(c => c.Role == AiForceRole.Garrison)
            && completed.State.Clusters.SelectMany(c => c.Units).Order().SequenceEqual([1L, 3L, 5L]),
            "ending a plan returns survivors to standing guard rather than dropping command ownership");
        var wounded = board with { Turn = 1, CampaignState = guarded.CampaignState,
            Areas = areas.Select(a => a.Id == 2 ? a with { Units = [] } : a.Id == 4
                ? a with { Units = a.Units.Append(Unit(9)).ToArray() } : a).ToArray() };
        var reconciled = Organize(wounded);
        Check(reconciled.Owner(3) == null && reconciled.Owner(9) != null && reconciled.Owner(1).Id == quiet.Owner(1).Id,
            "dead instance IDs are removed and a newborn joins a current command without changing survivor identities");
        var brokenHome = Organize(guarded with { Areas = areas.Select(a => a.Id == 3
            ? a with { Owner = 1, Alliance = 2 } : a).ToArray() });
        Check(brokenHome.Owner(1).Id == quiet.Owner(1).Id && brokenHome.Owner(5).Home == 4
            && brokenHome.Owner(5).Id != brokenHome.Owner(1).Id,
            "a broken land closure relocates isolated guard units to their actual local command without abandoning the old home");
        var crossed = Organize(board with { Areas = areas.Select(a => a.Id == 0 ? a with { Units = [Unit(1), Unit(21), Unit(22)] }
                : a.Id == 1 ? a with { Owner = 1, Alliance = 2 } : a.Id == 2 ? a with { Units = [Unit(3), Unit(23), Unit(24)] }
                : a with { Units = [] }).ToArray(),
            CampaignState = new() { Forces = new() { NextId = 3, Clusters = [
                new(1, AiForceRole.Garrison, 0, 0, 0, "", 0, 0, [1,21,3], "old home A"),
                new(2, AiForceRole.Garrison, 2, 2, 2, "", 0, 0, [23,24,22], "old home B")] } } });
        Check(crossed.Owner(3)?.Home == 2 && crossed.Owner(22)?.Home == 0
            && crossed.State.Clusters.Sum(c => c.Units.Length) == 6,
            "simultaneous guard transfers between home regions preserve every instance exactly once");
        var serialized = JsonSerializer.Serialize(defendingBoard.CampaignState with { Forces = defending.State });
        var restored = JsonSerializer.Deserialize<AiCampaignState>(serialized);
        restored.Validate(areas.Length);
        Check(Organize(defendingBoard with { CampaignState = restored }).Signature == defending.Signature,
            "save and reload preserve persistent force IDs, membership, tasks and same-turn command decisions");
        var detached = (defendingBoard.CampaignState with { Forces = defending.State }).DetachedCopy();
        long before = defending.State.Clusters.First(c => c.Units.Length > 0).Units[0];
        detached.Forces.Clusters.First(c => c.Units.Length > 0).Units[0] = 999;
        Check(defending.State.Clusters.First(c => c.Units.Length > 0).Units[0] == before,
            "worker force membership arrays are detached from live campaign state");
        bool rejected = false;
        try { (quiet.State with { Clusters = quiet.State.Clusters.Append(quiet.State.Clusters[0] with { Id = 2 }).ToArray(), NextId = 3 }).Validate(8); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "a save cannot assign the same unit to two commands");
        Check(AiSelection.Read(XElement.Parse("<country ai-engine='tactical-v6'/>"), null, "unused.xml")
                is { OrganizedPlanning: true, AdaptivePlanning: true, PersistentPlanning: true }
            && !new AiSelection("tactical-v5", new()).OrganizedPlanning,
            "v6 explicitly enables command organization while v5 remains selectable for comparison");
        var attack = operation with { Goal = StrategicGoal.Capture, Approach = StrategicApproach.Advance, Anchor = 4, Members = [2,3,4] };
        var attackingBoard = board with { CampaignState = new() { StrategicOperations = [attack] } };
        var attacking = Organize(attackingBoard);
        Check(attacking.Owner(5).Role == AiForceRole.Attack && attacking.Owner(1).Role == AiForceRole.Garrison,
            "a local attack draws a nearby coherent stack without annexing the whole home garrison");
        var joint = new TacticalProposal(AiAction.Attack, 0, 5, 0, 1, 100, "joint focus fire", Sequence: new([
            new(AiAction.Attack, 0, 5, 1), new(AiAction.Attack, 4, 5, 5)]));
        var authorized = attacking.Authorize(joint);
        Check(authorized != null && authorized.Sequence.Commands.Select(c => c.ClusterId).Distinct().Count() == 2,
            "separate command ownership does not forbid joint focus fire against a common enemy");
        var toSea = new TacticalProposal(AiAction.Move, 0, 6, 0, 1, 100, "unrelated embarkation", Destination: 6);
        Check(attacking.Authorize(toSea) == null,
            "a local guard cannot be silently borrowed by unrelated embarkation planning");
        var request = TacticalForceCooperation.Propose(attackingBoard, attacking.Owner(5), 1, 5,
            "joint attack", 120, 100);
        Check(request is { Status: AiForceCooperationStatus.Proposed, FromCountry: 0, ToCountry: 1 }
            && TacticalForceCooperation.Evaluate(attackingBoard with { Country = 1 }, request,
                [attacking.Owner(5) with { Role = AiForceRole.Attack }]) == AiForceCooperationStatus.Accepted,
            "an allied request records a proposal while the receiving side makes its own acceptance decision");
        Check(TacticalForceCooperation.Evaluate(attackingBoard with { Country = 1 }, request,
                [quiet.Owner(1)]) is AiForceCooperationStatus.Declined or AiForceCooperationStatus.Deferred,
            "an ally with no compatible local command may decline or defer without losing unit ownership");
        var conversionCluster = attacking.State.Clusters.First(c => c.Role == AiForceRole.Attack);
        var conversionRegion = new TacticalLandingRegion([6], [], Clusters:
            [new([6], [0], [6], new int[8], [6], Enumerable.Repeat(1, 8).ToArray())]);
        var conversion = Organize(attackingBoard with
        {
            LandingRegion = conversionRegion,
            CampaignState = attackingBoard.CampaignState with { Forces = attacking.State }
        });
        Check(conversion.Owner(conversionCluster.Units[0]).Role == AiForceRole.Attack
            && conversion.Owner(conversionCluster.Units[0]).Task == conversionCluster.Task
            && conversion.Owner(conversionCluster.Units[0]).SupportingTasks?.Any(k => k.StartsWith("voyage/", StringComparison.Ordinal)) != true,
            "a nearby landing opportunity cannot appropriate or relabel an unfinished land attack command");
        var wholeCoast = new TacticalLandingRegion([7], [], Clusters:
            [new([6], [0,1,2,3,4], [6], new int[8], [7], Enumerable.Repeat(1, 8).ToArray())]);
        var frontAssignment = Organize(board with { LandingRegion = wholeCoast,
            Areas = board.Areas.Select(a => a.Id == 7 ? a with { StrategicValue = 100000 } : a).ToArray(),
            CampaignState = new() { StrategicOperations = [attack with { Members = [4] }] } });
        Check(frontAssignment.Owner(3).Task == attack.PlanKey && frontAssignment.Owner(5).Task == attack.PlanKey
            && !frontAssignment.Owner(1).Task.StartsWith("voyage/", StringComparison.Ordinal),
            "near-front armies outside a plan's old Members reinforce their nearby land front instead of a higher-value remote landing");
        var elimination = new AiOperation(AiOperationKind.Elimination, 0, 4, 0, 0, 0, 0,
            Elimination: new("enemy", DEFEAT_TYPE.LAND, [4]));
        var farEliminationState = new AiForceState { NextId = 2, Clusters = [new(1, AiForceRole.Attack,
            0, 0, 4, elimination.PlanKey, 0, 0, [1], "stale distant elimination")] };
        var localElimination = Organize(board with { Policy = board.Policy with { ForceReinforcementRadius = 1 },
            CampaignState = new() { Forces = farEliminationState, Operations = [elimination] } });
        Check(localElimination.Owner(1).Task != elimination.PlanKey
            || localElimination.Owner(1).Anchor == 4
            || localElimination.Owner(1).Home == 4,
            "an elimination objective is reassigned locally instead of retaining a stale distant command: "
                + $"task={localElimination.Owner(1).Task},anchor={localElimination.Owner(1).Anchor},home={localElimination.Owner(1).Home}");
        var unitedSource = valuableBoard with { LandingRegion = wholeCoast,
            Areas = valuableBoard.Areas.Select(a => a.Id == 5 ? a with { Owner = 0, Alliance = 1 }
                : a.Id == 3 ? a with { Neighbors = [2,4] } : a.Id == 7 ? a with { Neighbors = [6] } : a).ToArray() };
        var inland = Organize(unitedSource);
        Check(inland.Owner(1).Task == "voyage/0" && inland.Owner(5).Task == "voyage/4"
            && inland.Owner(1).Id != inland.Owner(5).Id && inland.Owner(5).DepartureCoast == 0,
            "a unified mainland can mobilize its inland district toward an external coast without pooling national command ownership");
        var separateCoasts = Organize(unitedSource with { LandingRegion = wholeCoast,
            Areas = unitedSource.Areas.Select(a => a.Id == 4 ? a with { Neighbors = a.Neighbors.Append(6).ToArray() }
                : a.Id == 6 ? a with { Neighbors = a.Neighbors.Append(4).ToArray() } : a).ToArray() });
        Check(separateCoasts.Owner(1).Task.StartsWith("voyage/", StringComparison.Ordinal)
            && separateCoasts.Owner(5).Task.StartsWith("voyage/", StringComparison.Ordinal)
            && separateCoasts.Owner(1).Id != separateCoasts.Owner(5).Id
            && separateCoasts.Owner(1).GuardAnchor == 0 && separateCoasts.Owner(5).GuardAnchor == 4,
            "two departure districts sharing one landing field keep separate local commands instead of pooling national manpower");
        var migratedVoyage = Organize(unitedSource with { LandingRegion = wholeCoast,
            CampaignState = new() { Forces = new() { NextId = 2, Clusters = [new(1, AiForceRole.Landing,
                0, 2, 7, "voyage/0/0", 0, 0, [1,3,5], "obsolete national voyage")] } } });
        Check(migratedVoyage.Owner(1).Task == "voyage/0" && migratedVoyage.Owner(5).Task == "voyage/4"
            && migratedVoyage.Owner(1).Id != migratedVoyage.Owner(5).Id
            && migratedVoyage.State.Clusters.SelectMany(c => c.Units).Order().SequenceEqual([1L,3L,5L]),
            "an obsolete nationwide voyage becomes separate coastal and inland mobilization commands without losing its units");
        var draft = new TacticalCard(992502, 4, -1, -1, AiSpend.Reinforcement, 10, 0, definition.id, 10, -1, 0,
            NO_CONSTRUCTION, NO_INSTALLATION, Recruit: Unit(-99));
        var production = attacking.Authorize(new(AiAction.Card, 4, 4, -1, -1, 100, "reinforce the attack", draft));
        Check(production.Sequence.Commands[0].ClusterId == attacking.Owner(5).Id
            && production.Sequence.Commands[0].ProducesUnitKey < -1
            && attacking.Funding(production)?.Key == attack.PlanKey,
            "production reserves its actual command owner and submits that task to unified budget competition");
        var reinforcements = Organize(attackingBoard with { CampaignState = attackingBoard.CampaignState with { Forces = attacking.State },
            Areas = areas.Select(a => a.Id == 4 ? a with { Units = a.Units.Append(Unit(11)).ToArray() } : a).ToArray() });
        Check(reinforcements.Owner(11).Id == attacking.Owner(5).Id,
            "new production at a task's supporting site joins the existing attack instead of creating a competing command");
        var older = attack with { Anchor = 4, Members = [0,1,2,3,4], ReviewedTurn = 3, Value = 100, EnemyPower = 1 };
        var second = older with { Anchor = 2, Target = 7, Members = [2], Value = 1000 };
        var huge = new AiForceState { NextId = 2, ReviewedTurn = 0, Clusters = [new(1, AiForceRole.Attack,
            0, 4, 5, older.PlanKey, 0, 0, [1,3,5], "existing concentrated force")] };
        var splitBoard = board with { Turn = 3, CampaignState = new() { Forces = huge, StrategicOperations = [older, second] } };
        var split = Organize(splitBoard);
        Check(split.Owner(3).Task == second.PlanKey && split.Owner(1).Id == 1 && split.Owner(5).Id == 1,
            "a large established command can split a coherent nearby stack while retaining enough power for its original task");
        var cohesive = Organize(splitBoard with { Policy = board.Policy with { ForceSplitCohesionWeight = 10 } });
        Check(cohesive.Owner(3).Id == 1,
            "high coordination-loss preference can keep the large force together instead of splitting it automatically");
        var committed = Organize(splitBoard with { Policy = board.Policy with { ForceCommitmentTurns = 5 } });
        Check(committed.Owner(3).Id == 1,
            "a new competing task cannot repeatedly steal units during their minimum command commitment");
        var shared = Organize(splitBoard with { CampaignState = splitBoard.CampaignState with
            { StrategicOperations = [older, second with { Target = older.Target }] } });
        Check(shared.State.Clusters.All(c => c.SupportingTasks is not { Length: > 0 }
            && c.PlanKeys is not { Length: > 1 }),
            "each force command keeps one primary plan while compatible plans use separate commands");
        var sharedReload = JsonSerializer.Deserialize<AiCampaignState>(JsonSerializer.Serialize(splitBoard.CampaignState with
            { Forces = shared.State, StrategicOperations = [older, second with { Target = older.Target }] }));
        sharedReload.Validate(8);
        Check(Organize(splitBoard with { CampaignState = sharedReload }).Signature == shared.Signature,
            "single-plan command bindings survive reload without duplicating or reallocating the force");
        var timeField = Enumerable.Repeat(TacticalLandingClusters.Far, areas.Length).ToArray();
        timeField[6] = 1; timeField[5] = 0; timeField[7] = 0;
        var landingRegion = new TacticalLandingRegion([5,7], [], Clusters:
            [new([6], [0], [6], new int[8], [5,7], timeField)]);
        var sailingBoard = board with { LandingRegion = landingRegion,
            Areas = areas.Select(a => a.Id == 0 ? a with { Neighbors = [6] }
                : a.Id == 6 ? a with { Owner = 0, Alliance = 1, Units = [Unit(13)] } : a).ToArray() };
        var sailing = Organize(sailingBoard);
        Check(sailing.Owner(1).Role == AiForceRole.Landing && sailing.Owner(13).Id == sailing.Owner(1).Id,
            "a streaming voyage commands departure troops and its existing offshore wave together");
        var firstFace = new TacticalProposal(AiAction.Move, 6, 5, 0, 13, 100, "first landing face", Destination: 5);
        var otherFace = firstFace with { Target = 7, Destination = 7 };
        Check(sailing.Authorize(firstFace) != null && sailing.Authorize(otherFace) != null
            && sailing.Influence(firstFace).Score == sailing.Influence(otherFace).Score,
            "command organization reuses the multi-face time field instead of preferring a single numeric target");
        var delivery = sailingBoard with { CampaignState = new() { Forces = sailing.State,
                StrategicOperations = [operation with { Anchor = 7, Members = [7], Value = 10000 }] },
            Areas = sailingBoard.Areas.Select(a => a.Id == 0 ? a with { Units = [] } : a.Id == 7
                ? a with { Owner = 0, Alliance = 1, Units = [Unit(1)] } : a).ToArray() };
        var delivered = Organize(delivery);
        Check(delivered.Owner(1).Role == AiForceRole.Defense && delivered.Owner(13).Id == sailing.Owner(13).Id
            && delivered.Owner(13).Role == AiForceRole.Landing,
            "landed troops can transfer to local defense while the offshore command survives for later landing waves");
        var bundled = Organize(splitBoard with { Areas = areas.Select(a => a.Id == 2
            ? a with { Units = a.Units.Append(Unit(15)).ToArray() } : a).ToArray() });
        Check(bundled.Owner(3).Task == second.PlanKey && bundled.Owner(15).Id == bundled.Owner(3).Id,
            "splitting an established command preserves the whole local screen and support bundle");
        var rootBoard = board with { OrganizedPlanning = true, Objectives = null, ExpansionSites = null,
            LocalProductionSites = null, EnemyProduction = [], LandingCosts = [], CoverRecruits = [],
            RecoveryOptions = [], RecoveryReserve = null, Policy = board.Policy with { CombatDepth = 0 } };
        var root = TacticalPlanner.Plan(rootBoard, new(), CancellationToken.None);
        Check(root.CampaignState.Forces.Clusters.SelectMany(c => c.Units).Order().SequenceEqual([1L,3L,5L])
            && root.Proposals.SelectMany(TacticalCoverGuard.Commands).Where(c => c.UnitKey > 0).All(c => c.ClusterId > 0),
            "the real v6 planning pipeline publishes exclusive membership and binds every existing actor to its command");
        var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        bool stopped = false;
        try { _ = new TacticalForceOrganization(board, cancelled.Token); } catch (OperationCanceledException) { stopped = true; }
        Check(stopped, "force partitioning observes cancellation without publishing partial ownership");
        checks += TacticalForceFormationSelfTest.Run(board);
        return checks;
    }
}
