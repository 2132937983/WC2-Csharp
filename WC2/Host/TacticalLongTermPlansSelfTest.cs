using System.Text.Json;
using System.Text.Json.Nodes;
using WC2.AI;

namespace WC2;

/// <summary>Exercise migration and lifecycle contracts, not tactical score
/// formulas. Both live ownership events and worker planning must produce the
/// same plan transition from the same facts.</summary>
internal static class TacticalLongTermPlansSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Unified long-term plans: " + message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        var voyage = new AiOperation(AiOperationKind.Landing, 0, 2, 1, 2, 3, 100,
            AssaultCommitted: true, VoyageStartedTurn: 1, InitialContactTurns: 3, ExpectedContactTurn: 4,
            RouteAreas: [1], RouteBlocker: 1, RequiresBreakthrough: true);
        var attack = new TacticalStrategicOperation(0, 0, 2, StrategicGoal.Capture, StrategicApproach.Advance,
            1, 2, 200, 100, 20, 150, [0], [0], [0], "existing offensive intent", LastProgressTurn: 2,
            TargetProgressValue: 200, RegionalProgressValue: 300, ProgressAreas: [0, 2], NeedsSiegeReinforcement: true);
        var state = new AiCampaignState { Operations = [voyage], StrategicOperations = [attack], LandingLossTurn = -1 };
        state.Validate(4);
        Check(state.Plans.Length == 2 && state.Plans.Contains(voyage) && state.Plans.Contains(attack)
            && state.Operations.Length == 1 && state.StrategicOperations.Length == 1,
            "objective and regional typed views resolve to one authoritative registry");
        var changed = state with { Operations = [voyage with { Target = 3 }] };
        Check(changed.Plans.Single(p => p is AiOperation).Target == 3 && changed.StrategicOperations.Single() == attack
            && state.Operations.Single().Target == 2,
            "updating one domain preserves the other domain and the previous immutable state");
        var fromRegistry = state with { Plans = [attack] };
        Check(fromRegistry.Operations.Length == 0 && fromRegistry.StrategicOperations.Single() == attack,
            "replacing the common registry rebuilds both cached domain views without stale plans");
        string json = JsonSerializer.Serialize(state);
        using (var document = JsonDocument.Parse(json))
            Check(document.RootElement.GetProperty("Format").GetInt32() == 2
                && document.RootElement.GetProperty("Plans").GetArrayLength() == 2
                && !document.RootElement.TryGetProperty("Operations", out _)
                && !document.RootElement.TryGetProperty("StrategicOperations", out _),
                "new saves contain one tagged plan collection rather than duplicated representations");
        var restored = JsonSerializer.Deserialize<AiCampaignState>(json);
        restored.Validate(4);
        Check(JsonSerializer.Serialize(restored) == json && restored.Operations.Single().RouteAreas.SequenceEqual([1])
            && restored.StrategicOperations.Single().ProgressAreas.SequenceEqual([0, 2])
            && restored.StrategicOperations.Single().NeedsSiegeReinforcement,
            "common serialization retains concrete type, voyage deadline, siege progress and plan order");
        var oldJson = JsonSerializer.Serialize(new { Operations = new[] { voyage }, StrategicOperations = new[] { attack }, LandingLossTurn = 1 });
        var migrated = JsonSerializer.Deserialize<AiCampaignState>(oldJson);
        migrated.Validate(4);
        Check(migrated.Plans.Length == 2 && migrated.LandingLossTurn == 1
            && JsonSerializer.Serialize(migrated.Operations) == JsonSerializer.Serialize(state.Operations)
            && JsonSerializer.Serialize(migrated.StrategicOperations) == JsonSerializer.Serialize(state.StrategicOperations),
            "nonempty old v4/v5 arrays migrate losslessly into the common registry");
        Check(JsonSerializer.Deserialize<AiCampaignState>("{}").Plans.Length == 0,
            "old saves without either domain remain valid empty long-term state");
        foreach (var invalid in new[]
        {
            json.Replace("\"Format\":2", "\"Format\":99"),
            json.Replace("\"objective\"", "\"unregistered\""),
            json.Insert(1, "\"Operations\":[],"),
            "{\"Format\":2}",
            "{\"Operations\":null}",
            "{\"Plans\":[],\"Format\":\"wrong-type\"}",
            "{\"LandingLossTurn\":false}"
        })
        {
            bool rejected = false;
            try { JsonSerializer.Deserialize<AiCampaignState>(invalid); }
            catch (JsonException) { rejected = true; }
            Check(rejected, "unsupported, mixed or malformed registry formats are rejected rather than silently erasing plans");
        }
        var copied = state.DetachedCopy();
        copied.Operations[0].RouteAreas[0] = 3;
        copied.StrategicOperations[0].Members[0] = 3;
        copied.StrategicOperations[0].ProgressAreas[0] = 3;
        Check(state.Operations[0].RouteAreas[0] == 1 && state.StrategicOperations[0].Members[0] == 0
            && state.StrategicOperations[0].ProgressAreas[0] == 0,
            "worker capture deep-copies both plan families and every mutable route or progress array");

        int[][] links = [[1], [0, 2], [1, 3], [2]];
        var board = template with
        {
            Country = 0,
            Alliance = 1,
            Turn = 3,
            AdaptivePlanning = true,
            PersistentPlanning = true,
            PostAttackPlanning = true,
            Campaign = null,
            Operational = null,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND),
                new(2, "ally", 1, DEFEAT_TYPE.LAND)],
            Areas = links.Select((neighbors, id) => new TacticalArea(id, id == 0 ? 0 : 1, id == 0 ? 1 : 2,
                true, id == 1, false, id * 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, neighbors, [])).ToArray()
        };
        var ongoing = AiLongTermLifecycle.ReviewOwnership(state, new TacticalPlanWorld(board));
        Check(ReferenceEquals(ongoing.State, state) && !ongoing.CancelActions,
            "an unchanged world retains plan identity without rewriting state or emitting events each poll");
        var allyBoard = board with { Areas = board.Areas.Select(a => a.Id == 2 ? a with { Owner = 2, Alliance = 1 } : a).ToArray() };
        var secured = AiLongTermLifecycle.ReviewOwnership(state, new TacticalPlanWorld(allyBoard));
        Check(secured.CancelActions && secured.State.Plans.Length == 0 && secured.State.LandingLossTurn == -1
            && secured.State.Transitions.Count(t => t.Outcome == AiPlanOutcome.Completed) == 2,
            "ally acquisition completes both domains once and cancels their stale tactical orders without a wipeout cooldown");
        var ownBoard = board with { Areas = board.Areas.Select(a => a.Id == 2 ? a with { Owner = 0, Alliance = 1 } : a).ToArray() };
        var landed = AiLongTermLifecycle.ReviewOwnership(state, new TacticalPlanWorld(ownBoard));
        Check(!landed.CancelActions && landed.State.Plans.Single() is AiOperation
        {
            Kind: AiOperationKind.BridgeheadExpansion,
            Origin: 2, RouteAreas: null, RequiresBreakthrough: false
        }
            && landed.State.Transitions.Any(t => t.Outcome == AiPlanOutcome.Transitioned
                && t.PlanKey == "landing" && t.Kind == AiLongTermKind.BridgeheadExpansion && t.Stage == AiPlanStage.ExpandingBase)
            && landed.State.Transitions.Any(t => t.Outcome == AiPlanOutcome.Completed),
            "real capture transitions landing into independent development while retiring regional assault and preserving paired purchases");
        var again = AiLongTermLifecycle.ReviewOwnership(landed.State, new TacticalPlanWorld(ownBoard));
        var suspendedArrival = AiLongTermLifecycle.Reached(voyage with
        {
            SecondFront = true,
            Activity = AiPlanActivity.Suspended,
            SuspendedSinceTurn = 1,
            SuspendedTurns = 2,
            SuspensionReason = "await navy"
        }, new TacticalPlanWorld(ownBoard));
        Check(suspendedArrival is { Activity: AiPlanActivity.Active, SecondFront: false, SuspendedSinceTurn: -1, SuspendedTurns: 0 }
            && suspendedArrival.SuspensionReason == "",
            "a fresh expansion task does not inherit suspended voyage timers or second-front embarkation restrictions");
        Check(ReferenceEquals(again.State, landed.State) && !again.CancelActions,
            "repeated ownership polls cannot restart the bridgehead or duplicate its transition history");
        var lost = AiLongTermLifecycle.ReviewOwnership(landed.State, new TacticalPlanWorld(board));
        Check(lost.CancelActions && lost.State.Plans.Length == 0 && lost.State.Transitions.Last().Outcome == AiPlanOutcome.Failed,
            "losing an established base is an explicit plan failure");
        var holding = attack with { Target = 0, Approach = StrategicApproach.Hold };
        Check(AiLongTermLifecycle.ReviewOwnership(holding, new TacticalPlanWorld(board)).Outcome == AiPlanOutcome.Continue,
            "holding one's own anchor is distinct from completing an offensive objective");
        var basePlan = (AiOperation)landed.State.Plans.Single();
        var withBase = state with { Operations = [voyage, basePlan with { RingSecuredTurn = 2 }] };
        var preserved = AiLongTermLifecycle.ReviewOwnership(withBase, new TacticalPlanWorld(ownBoard));
        Check(preserved.State.Operations.Single().RingSecuredTurn == 2,
            "a duplicate landing arrival retains the pre-existing base's holding progress");
        var defence = attack with { Goal = StrategicGoal.Protect, Target = 0, Approach = StrategicApproach.Hold };
        var published = AiLongTermLifecycle.Publish(state, [defence], regional: true, 3);
        Check(published.Operations.Single() == voyage && published.StrategicOperations.Single() == defence
            && defence.PlanKey == attack.PlanKey && published.Transitions.Last().Outcome == AiPlanOutcome.Transitioned,
            "capture-to-defense changes retain regional identity and leave the independent voyage untouched");
        var redirect = AiLongTermLifecycle.Publish(state, [attack with { Target = 3 }], regional: true, 3);
        Check(redirect.Transitions.Last().Outcome == AiPlanOutcome.Redirected,
            "changing a target records redirection rather than unexplained disappearance");
        var progress = AiLongTermLifecycle.RetainObjective(voyage, 3, 2, 100, 4, 10000, true);
        var stalled = AiLongTermLifecycle.RetainObjective(voyage, 6, 3, 100, 4, 10000, true);
        var cutOff = AiLongTermLifecycle.RetainObjective(voyage, 3, 3, 100, 4, 10000, false);
        Check(progress.Outcome == AiPlanOutcome.Progress && progress.After.LastProgressTurn == 3
            && stalled.After == null && stalled.Outcome == AiPlanOutcome.Cancelled
            && cutOff.After == null && cutOff.Reason.Contains("route"),
            "retention exposes progress, no-route and stalled endings through the same lifecycle result contract");
        var history = state;
        for (int turn = 3; turn < 103; turn++)
            history = AiLongTermLifecycle.Record(history, voyage, AiPlanOutcome.Redirected, turn, "test retarget");
        var historyAgain = AiLongTermLifecycle.Record(history, voyage, AiPlanOutcome.Redirected, 102, "test retarget");
        historyAgain.Validate(4);
        Check(history.Transitions.Length == 64 && history.Transitions[0].Turn == 39
            && historyAgain.Transitions.SequenceEqual(history.Transitions)
            && JsonSerializer.Deserialize<AiCampaignState>(JsonSerializer.Serialize(history)).Transitions.SequenceEqual(history.Transitions),
            "bounded deduplicated lifecycle history survives serialization without growing indefinitely");
        Check(!state.Plans.Any(p => p.PlanKind is AiLongTermKind.CoastalDefense or AiLongTermKind.BridgeheadExpansion)
            && new AiCampaignState { Plans = [basePlan] }.Plans.Single().PlanKind == AiLongTermKind.BridgeheadExpansion,
            "all domain-specific intents expose the same queryable kind and common target and progress fields");
        LiveParityChecks(board, state, Check);
        TacticalCampaignSelfTest.SaveChecks(state, Check, "tactical-v5");
        LegacySaveChecks(state, Check);
        OrchestrationChecks(board, state, Check);
        return checks;
    }

    private static void OrchestrationChecks(TacticalSnapshot template, AiCampaignState state, Action<bool, string> check)
    {
        var legacyLand = new AiOperation(AiOperationKind.Land, 0, 2, 1, 2, 1, 100);
        var board = template with
        {
            CampaignState = state with { Operations = [legacyLand] },
            Policy = new() { Workers = 1, CombatDepth = 0 },
            MoneyIncome = 0,
            IndustryIncome = 0
        };
        var prepared = TacticalLongTermPlanning.Prepare(board, CancellationToken.None);
        var assessed = TacticalLongTermPlanning.AssessRegions(prepared, new double[board.Areas.Length], CancellationToken.None);
        check(ReferenceEquals(assessed.CampaignState, assessed.Campaign.State)
            && ReferenceEquals(assessed.CampaignState, assessed.Operational.State),
            "all long-term domain services and the planner publish the same final registry before workers start");
        check(!assessed.CampaignState.Operations.Any(o => o.Kind == AiOperationKind.Land)
            && assessed.CampaignState.Transitions.Any(t => t.Reason.Contains("superseded")),
            "v5 migrates obsolete standalone land goals into regional planning instead of retaining competing land objectives");
        var previous = assessed.CampaignState;
        string originalSignature = assessed.Campaign.Signature;
        assessed.Campaign.AttachRegistry(previous with { Operations = previous.Operations
            .Append(new AiOperation(AiOperationKind.Land, 0, 3, 1, 2, 1, 100)).ToArray() });
        check(assessed.Campaign.Signature != originalSignature,
            "replacing the shared registry refreshes cached operation signature fields");
        assessed.Campaign.AttachRegistry(previous);
        check(assessed.Campaign.Signature == originalSignature,
            "restoring registry state restores the identical sector comparison signature");
        var cold = TacticalPlanner.Plan(board, new(), CancellationToken.None);
        var warm = TacticalPlanner.Plan(board, new(), CancellationToken.None, cold.Cache);
        check(cold.Proposals.SequenceEqual(warm.Proposals)
            && JsonSerializer.Serialize(cold.CampaignState) == JsonSerializer.Serialize(warm.CampaignState)
            && ReferenceEquals(assessed.CampaignState, previous),
            "cached and uncached tactical planning publish identical intent without mutating an earlier registry");
    }

    private static void LegacySaveChecks(AiCampaignState state, Action<bool, string> check)
    {
        var manager = g_GameManager;
        int count = g_Scene.areaCount;
        var saved = manager.allCountry.Select(c => (Country: c, c.Ai, c.ScenarioAi, c.AiBudget, c.AiCampaign, c.IsSpectator)).ToArray();
        string path = Path.GetFullPath("tmp/unified-plans-save.bin");
        try
        {
            g_Scene.areaCount = Math.Max(count, 4);
            var actor = manager.allCountry[0];
            actor.Ai = new("tactical-v5", new());
            actor.AiCampaign = state;
            byte[] payload;
            using (var file = new ecFile()) { file.Open(path, "wb"); AiPersistence.Write(file, manager); }
            using (var file = new ecFile()) { file.Open(path, "rb"); payload = AiPersistence.Read(file); }
            var old = JsonNode.Parse(payload);
            old["Countries"][0]["Campaign"] = JsonSerializer.SerializeToNode(new
            { state.Operations, state.StrategicOperations, state.LandingLossTurn });
            actor.AiCampaign = new();
            AiPersistence.Restore(System.Text.Encoding.UTF8.GetBytes(old.ToJsonString()), manager);
            check(JsonSerializer.Serialize(actor.AiCampaign.Plans) == JsonSerializer.Serialize(state.Plans),
                "an actual pre-unification save extension restores both nonempty plan families through migration");
            var restored = actor.AiCampaign;
            var malformed = JsonNode.Parse(payload);
            malformed["Countries"][0]["Campaign"]["Format"] = "bad";
            AiPersistence.Restore(System.Text.Encoding.UTF8.GetBytes(malformed.ToJsonString()), manager);
            check(ReferenceEquals(actor.AiCampaign, restored) && actor.Ai.Engine == "tactical-v5",
                "an invalid common registry is rejected atomically without replacing the running AI state");
        }
        finally
        {
            g_Scene.areaCount = count;
            foreach (var s in saved)
            {
                s.Country.Ai = s.Ai; s.Country.ScenarioAi = s.ScenarioAi; s.Country.AiBudget = s.AiBudget;
                s.Country.AiCampaign = s.AiCampaign; s.Country.IsSpectator = s.IsSpectator;
            }
        }
    }

    private static void LiveParityChecks(TacticalSnapshot board, AiCampaignState state, Action<bool, string> check)
    {
        var manager = g_GameManager;
        var scene = g_Scene;
        var countries = manager.allCountry.ToArray();
        var areas = scene.areaList.ToArray();
        var links = scene.adjoin;
        int count = scene.areaCount;
        try
        {
            manager.allCountry.Clear();
            manager.allCountry.AddRange(board.Countries.Select(c => new CCountry
            {
                id = c.Name,
                alliance = c.Alliance,
                Ai = new("tactical-v5", new())
            }));
            scene.areaList.Clear();
            scene.areaCount = board.Areas.Length;
            scene.adjoin = new int[scene.areaCount * 17];
            foreach (var area in board.Areas)
            {
                scene.areaList.Add(new CArea
                {
                    id = area.Id,
                    country = manager.allCountry[area.Owner],
                    info = new AreaInfo { enable = area.Enabled, sea = area.Sea }
                });
                scene.adjoin[area.Id * 17] = area.Neighbors.Length;
                for (int i = 0; i < area.Neighbors.Length; i++) scene.adjoin[area.Id * 17 + 1 + i] = area.Neighbors[i];
            }
            foreach (int owner in new[] { 1, 2, 0 })
            {
                scene.GetArea(2).country = manager.allCountry[owner];
                var projected = board with
                {
                    Areas = board.Areas.Select(a => a.Id == 2 ? a with
                    { Owner = owner, Alliance = manager.allCountry[owner].alliance } : a).ToArray()
                };
                var worker = AiLongTermLifecycle.ReviewOwnership(state, new TacticalPlanWorld(projected));
                var live = AiLongTermLifecycle.ReviewOwnership(state, new LivePlanWorld(manager, scene, manager.allCountry[0], board.Turn));
                check(worker.CancelActions == live.CancelActions && JsonSerializer.Serialize(worker.State) == JsonSerializer.Serialize(live.State),
                    $"target owner={owner}: live and detached lifecycle use identical transitions and command-cancellation decisions");
            }
        }
        finally
        {
            manager.allCountry.Clear(); manager.allCountry.AddRange(countries);
            scene.areaList.Clear(); scene.areaList.AddRange(areas);
            scene.adjoin = links; scene.areaCount = count;
        }
    }
}
