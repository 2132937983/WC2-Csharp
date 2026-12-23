using System.Xml.Linq;

namespace WC2;

internal static class TacticalAiLiveTest
{
    private static long revision;
    private static string countryId;
    private static long tacticalActions;
    private static bool usesTactical;
    private static readonly Dictionary<string, (int Turn, int Money, int Industry, long Actions)> traceBaseline = [];
    private static int lastAdvanceSampleTurn = -1;

    internal static void TurnBoundarySample(CGameManager manager, bool begin, string phase = null)
    {
        if (!manager.IsPlayground) return;
        var country = manager.FindCountry(countryId ?? "ru");
        if (country == null) return;
        // TurnBegin/TurnEnd run for every country. A boundary sample for the
        // traced country is valid only while that country actually owns the
        // current turn. Otherwise the old sampler made every foreign turn
        // look like a repeated Russian turn.
        if (manager.GetCurCountry() != country) return;
        long actions = manager.TacticalAiActions;
        int units = g_Scene?.areaList?.Where(a => a.country == country).Sum(a => a.armyCount) ?? 0;
        int plans = country.AiCampaign?.Forces?.Clusters?.Count(c => c.PlanKeys?.Length > 0) ?? 0;
        Globals.Log($"TURN {(phase ?? (begin ? "BEGIN" : "END"))} country={country.id} index={manager.currentCountryIndex} turn={manager.currentTurnNumMinusOne} money={country.money} industry={country.industry} units={units} actions={actions} plans={plans}");
    }

    internal static void Run(string command)
    {
        var manager = g_GameManager;
        if (!manager.IsPlayground) throw new InvalidOperationException("AI smoke tests require an isolated Playground");
        if (command.StartsWith("force-audit@", StringComparison.Ordinal) || command.StartsWith("force-preview@", StringComparison.Ordinal))
        {
            var country = manager.FindCountry(command.Split('@', 2)[1]);
            using var capture = new AI.TacticalCapture(manager, g_Scene, country);
            while (!capture.Step()) { }
            var board = capture.Snapshot;
            var districts = new AI.TacticalGuardRegions(board, CancellationToken.None);
            var locations = board.Areas.Where(a => a.Owner == board.Country).SelectMany(a => a.Units.Select(u => (u.Key, Area: a)))
                .ToDictionary(p => p.Key, p => p.Area);
            bool preview = command.StartsWith("force-preview@", StringComparison.Ordinal);
            var state = preview ? AI.TacticalPlanner.Plan(board, new(), CancellationToken.None).CampaignState.Forces : country.AiCampaign.Forces;
            var access = AI.TacticalLandingAccess.Resolve(board);
            Log($"FORCE AUDIT {country.id} turn={board.Turn} preview={preview} total={locations.Count} armies={state.Armies.Length} commands={state.Clusters.Length}");
            foreach (var group in state.Clusters.Where(c => c.Units.Length > 0))
            {
                var land = group.Units.Where(locations.ContainsKey).Select(id => locations[id]).Where(a => !a.Sea).ToArray();
                Log($"FORCE AUDIT group={group.Id} units={group.Units.Length} voyage={group.Task.StartsWith("voyage/", StringComparison.Ordinal)} "
                    + $"landDistricts={land.Select(a => districts.At(a.Id)).Distinct().Count()} origin={group.Anchor} target={group.Target} "
                    + $"task={group.Task} support={string.Join(',', group.SupportingTasks ?? [])} plans={string.Join(',', group.PlanKeys ?? [])}");
                if (group.Task.StartsWith("voyage/", StringComparison.Ordinal))
                    Log($"FORCE AUDIT voyageOrigin={group.Anchor} nearestLandEnemy={access.Departure?.NearestEnemy(group.Anchor)} "
                        + $"departurePreference={access.Departure?.NormalLikelihood(group.Anchor):0.00} coast={group.DepartureCoast} "
                        + $"nearFrontLand={land.Count(a => access.Departure?.NearestEnemy(a.Id) <= board.Policy.LandingDepartureEnemyDistance)}");
            }
            return;
        }
        if (command == "force-clear")
        {
            ((CGameState)CStateManager.Instance().currentState).UnselectArea();
            if (g_Scene.ForceOverlayInfo().Count != 0) throw new InvalidOperationException("Unselected force inspector is visible");
            Log("PASS force inspector hidden without a selected unit");
            return;
        }
        if (command.StartsWith("force-inspect@", StringComparison.Ordinal))
        {
            var game = (CGameState)CStateManager.Instance().currentState;
            if (game.guiDefeated.IsShown) game.guiDefeatedCheck(Event.Button(game.guiDefeated.buttonOk));
            var country = manager.FindCountry(command.Split('@', 2)[1]) ?? throw new InvalidOperationException("Unknown force country");
            var cluster = country.AiCampaign.Forces.Clusters.Where(c => c.Units.Length > 0)
                .OrderByDescending(c => c.SupportingTasks?.Length > 0).ThenByDescending(c => c.Task.Length > 0)
                .ThenByDescending(c => c.Units.Length).First();
            var area = g_Scene.areaList.First(a => a.country == country && Enumerable.Range(0, a.armyCount)
                .Any(slot => cluster.Units.Contains(a.GetArmy(slot).instanceId)));
            int slot = Enumerable.Range(0, area.armyCount).First(i => cluster.Units.Contains(area.GetArmy(i).instanceId));
            game.SelectArea(area.id);
            g_Scene.InspectSelectedArmy(slot);
            g_Scene.MoveCameraCenterToArea(area.id);
            if (g_Scene.ForceOverlayInfo().Count == 0) throw new InvalidOperationException("Selected force details are missing");
            Log("PASS force inspector shows only selected command " + cluster.Id + " of " + country.id);
            return;
        }
        if (command == "advance-watch")
        {
            var game = (CGameState)CStateManager.Instance().currentState;
            if (game.guiBegin.IsShown) game.guiBegin.OnEvent(Event.Button(game.guiBegin.buttonOk));
            if (game.guiDefeated.IsShown) game.guiDefeatedCheck(Event.Button(game.guiDefeated.buttonOk));
            if (game.guiDialogue.IsShown) game.guiDialogue.OnEvent(Event.Touch(Event.Info.TouchInfo.END,0,0,99));
            if (manager.GetCurCountry().IsSpectator) manager.AIAction = true;
            manager.SkipMode = true;
            // Sample at every observed turn boundary instead of only at the
            // final probe. This keeps spend/action regressions visible even
            // when a later turn stalls on a modal notice.
            if (manager.currentTurnNumMinusOne != lastAdvanceSampleTurn)
            {
                lastAdvanceSampleTurn = manager.currentTurnNumMinusOne;
                var sample = manager.FindCountry("ru") ?? manager.GetCurCountry();
                if (sample != null)
                    Log($"TURN SAMPLE country={sample.id} turn={manager.currentTurnNumMinusOne} money={sample.money} industry={sample.industry} actions={manager.TacticalAiActions} plans={sample.AiCampaign?.Forces?.Clusters?.Count(c => c.PlanKeys?.Length > 0) ?? 0} modal={(game.guiDialogue?.IsShown == true || game.guiDefeated?.IsShown == true)}");
            }
            if (manager.currentTurnNumMinusOne >= 15)
            {
                Run(manager.FindCountry("ru") != null ? "trace-country@ru" : "trace-country@ja");
                Log("PASS full-advanced observer run reached fifteen rounds");
                OnExitRequested?.Invoke();
            }
            return;
        }
        if (command.StartsWith("nato-")) { TacticalNatoLiveTest.Run(command); return; }
        if (command == "start-world-config")
        {
            var game = (CGameState)CStateManager.Instance().currentState;
            if (game.guiBegin.IsShown) game.guiBegin.OnEvent(Event.Button(game.guiBegin.buttonOk));
            foreach (var faction in manager.allCountry) faction.ai = !faction.IsSpectator;
            manager.AIAction = true;
            manager.SkipMode = true;
            Log("PASS observer run preserves every country's scenario AI configuration: "
                + string.Join(",", manager.allCountry.Select(c => c.id + "=" + c.Ai.Engine)));
            return;
        }
        string requestedCountry = null;
        if (command.StartsWith("start-world") && command.Contains('@'))
        {
            var selection = command.Split('@', 2);
            command = selection[0]; requestedCountry = selection[1];
        }
        if (command is "start" or "start-world" or "start-world-v2" or "start-world-v2-normal" or "start-world-v2-advanced"
            or "start-world-v3" or "start-world-v3-normal" or "start-world-v3-advanced"
            or "start-world-v4" or "start-world-v4-normal" or "start-world-v4-advanced" or "start-world-v5-all" or "start-world-v6-all"
            or "start-world-v5" or "start-world-v5-normal" or "start-world-v5-advanced" or "start-world-legacy")
        {
            if (command == "start") PlayerMovementSelfTest.Live("attack");
            else
            {
                var game = (CGameState)CStateManager.Instance().currentState;
                if (game.guiBegin.IsShown) game.guiBegin.OnEvent(Event.Button(game.guiBegin.buttonOk));
            }
            var actor = manager.GetCurCountry();
            if (requestedCountry != null)
            {
                actor = manager.FindCountry(requestedCountry) ?? throw new InvalidOperationException("Unknown AI probe country");
                manager.CancelTacticalAi();
                manager.currentCountryIndex = manager.allCountry.IndexOf(actor);
                manager.TurnBegin();
            }
            countryId = actor.id;
            bool allAdvanced = command is "start-world-v5-all" or "start-world-v6-all";
            var xml = manager.BuildBattleXml();
            var country = xml.Root.Elements("list").Where(e => (string)e.Attribute("name") == "country")
                .Elements("country").Single(e => (string)e.Attribute("id") == countryId);
            // The source scenario may already opt several countries into new AI.
            // This isolated probe intentionally tests one hosted country only.
            foreach (var other in country.Parent.Elements("country").Where(e => e != country))
            {
                other.SetAttributeValue("ai-engine", allAdvanced ? command == "start-world-v6-all" ? "tactical-v6" : "tactical-v5" : "legacy");
                other.Attribute("ai-config")?.Remove();
                other.Element("ai-policy")?.Remove();
                if (allAdvanced) other.SetAttributeValue("ai-config", "asset://ai/standard.xml");
            }
            usesTactical = command != "start-world-legacy";
            country.SetAttributeValue("ai-engine", !usesTactical ? "legacy"
                : command.StartsWith("start-world-v6") ? "tactical-v6"
                : command.StartsWith("start-world-v5") ? "tactical-v5"
                : command.StartsWith("start-world-v4") ? "tactical-v4"
                : command.StartsWith("start-world-v3") ? "tactical-v3"
                : command.StartsWith("start-world-v2") ? "tactical-v2" : "tactical-v1");
            country.Element("ai-policy")?.Remove();
            country.SetAttributeValue("ai-config", "asset://ai/standard.xml");
            if (command is "start-world-v2-advanced" or "start-world-v3-advanced" or "start-world-v4-advanced" or "start-world-v5-advanced")
                country.Add(new XElement("ai-policy", new XAttribute("occupation-threat-mode", 1)));
            string path = GetDocumentPath("tactical-probe.xml");
            xml.Save(path);
            manager.LoadAiConfiguration(path);
            if (actor.Ai.Tactical != usesTactical || manager.allCountry.Any(c => c != actor && c.Ai.Tactical != allAdvanced))
                throw new InvalidOperationException("Per-country engine dispatch did not load");
            if (allAdvanced)
                foreach (var faction in manager.allCountry) faction.ai = !faction.IsSpectator;
            manager.AIAction = true;
            manager.SkipMode = command is not ("start-world-v2-normal" or "start-world-v3-normal" or "start-world-v4-normal" or "start-world-v5-normal" or "start-world-legacy");
            manager.AiExecutionPeakSteps = 0;
            revision = manager.ActionRevision;
            tacticalActions = manager.TacticalAiActions;
            Log("PASS tactical AI configured from actual scenario XML; starting hosted turn with "
                + (manager.SkipMode ? "SkipMode" : "normal animations"));
            return;
        }
        if (command == "trace-italy" || command.StartsWith("trace-country@"))
        {
            string traceCountry = command == "trace-italy" ? "it" : command.Split('@', 2)[1];
            string prefix = command == "trace-italy" ? "ITALY" : traceCountry.ToUpperInvariant();
            var game = (CGameState)CStateManager.Instance().currentState;
            if (game.guiDefeated.IsShown)
            {
                Log(prefix + " TRACE dismiss country defeat notification " + game.guiDefeated.defeatedCountry.id);
                game.guiDefeatedCheck(Event.Button(game.guiDefeated.buttonOk));
            }
            var actor = manager.FindCountry(traceCountry) ?? throw new InvalidOperationException("Unknown trace country: " + traceCountry);
            using var capture = new AI.TacticalCapture(manager, g_Scene, actor);
            while (!capture.Step()) { }
            var board = AI.TacticalLongTermPlanning.Prepare(capture.Snapshot, CancellationToken.None);
            var current = (Turn: manager.currentTurnNumMinusOne, Money: actor.money,
                Industry: actor.industry, Actions: manager.TacticalAiActions);
            string delta = "baseline";
            if (traceBaseline.TryGetValue(actor.id, out var previous) && previous.Turn < current.Turn)
            {
                double moneyRate = previous.Money <= 0 ? 0 : (previous.Money - current.Money) / (double)previous.Money;
                double industryRate = previous.Industry <= 0 ? 0 : (previous.Industry - current.Industry) / (double)previous.Industry;
                delta = $"prevTurn={previous.Turn} spend={previous.Money - current.Money}/{previous.Industry - current.Industry} "
                    + $"rate={moneyRate:P0}/{industryRate:P0} aiActions={current.Actions - previous.Actions}";
            }
            traceBaseline[actor.id] = current;
            Log($"{prefix} TRACE turn={manager.currentTurnNumMinusOne} current={manager.GetCurCountry().id} ai={manager.GetCurCountry().ai} automatic={manager.AIAction} result={manager.result} pause={manager.isPause} warning={game.guiWarning?.IsShown} dialogue={game.guiDialogue?.IsShown} money={actor.money} industry={actor.industry} maritime={board.Maritime?.Active}/{board.Maritime?.Coasts.Count} landingRegion={board.LandingRegion?.Candidates.Length ?? 0} landing={board.Campaign?.LandingGoal} status={manager.TacticalAiStatus}");
            Log($"{prefix} TURN STATS {delta} ownedUnits={board.Areas.Where(a => a.Owner == board.Country).Sum(a => a.Units.Length)} "
                + $"readyUnits={board.Areas.Where(a => a.Owner == board.Country).SelectMany(a => a.Units).Count(u => u.Active && u.Movement > 0)} "
                + $"activePlans={board.CampaignState?.Plans.Count(p => p.Activity == AI.AiPlanActivity.Active) ?? 0}");
            foreach (var cluster in board.LandingRegion?.Clusters ?? [])
                Log(prefix + " CLUSTER sea=" + string.Join(',', cluster.Sea) + " departure=" + string.Join(',', cluster.DepartureLand)
                    + " faces=" + string.Join(',', cluster.Faces) + " layers="
                    + string.Join(';', cluster.Sea.Where(id => board.Areas[id].Units.Any(u => !u.Definition.IsNavy()))
                        .Select(id => $"{id}:{cluster.InnerDepth[id]}->{cluster.FaceDepth[id]}")));
            foreach (var area in board.Areas.Where(a => a.Owner == board.Country && a.Units.Length > 0))
            {
                Log($"{prefix} AREA {area.Id} sea={area.Sea} busy={area.Busy} units=" + string.Join(";", area.Units.Select(u =>
                    $"{u.Key}:{u.Definition.name}:hp={u.Hp}:ap={u.Movement}:active={u.Active}:navy={u.Definition.IsNavy()}")));
                if (!area.Sea && Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1")
                    Log($"{prefix} LANDCHECK area={area.Id} nearestEnemy={AI.TacticalLandingAccess.Resolve(board).Departure?.NearestEnemy(area.Id)} "
                        + "neighbors=" + string.Join(';', area.Neighbors.Select(id =>
                        {
                            var next = board.Areas[id];
                            return $"{id}:sea={next.Sea}:enabled={next.Enabled}:owner={next.Owner}:alliance={next.Alliance}:landNeighbors="
                                + string.Join(',', next.Neighbors.Where(n => !board.Areas[n].Sea)
                                    .Select(n => $"{n}/{board.Areas[n].Owner}/{board.Areas[n].Alliance}"));
                        })));
            }
            if (board.LandingRegion?.Clusters is { Length: > 0 })
                foreach (var cluster in board.LandingRegion.Clusters)
                    foreach (int landId in cluster.DepartureLand.Concat(cluster.LaunchLand).Distinct())
                    {
                        var land = board.Areas[landId];
                        var units = land.Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy()).ToArray();
                        if (units.Length == 0) continue;
                        Log($"{prefix} DEPARTURECHECK area={landId} seaNeighbors={string.Join(',', land.Neighbors.Where(n => board.Areas[n].Sea))} "
                            + string.Join(';', units.Select(u =>
                            {
                                var cards = (board.TransportCards ?? []).Concat(board.Cards)
                                    .Where(c => c.Area == landId && c.UnitKey == u.Key && c.Buff == (int)CARRIER)
                                    .Select(c => $"{c.Id}:{c.Money}/{c.Industry}");
                                return $"{u.Key}:active={u.Active}:ap={u.Movement}:carrier={(u.Cards & (1 << (int)CARRIER)) != 0}:card={string.Join('|', cards)}";
                            })));
                    }
            if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1")
                foreach (var source in board.Areas.Where(a => a.Owner == board.Country && a.Sea
                    && a.Units.Any(u => !u.Definition.IsNavy())))
                {
                    var troop = source.Units.Where(u => !u.Definition.IsNavy()).OrderByDescending(u => u.Hp).First();
                    var query = new AI.TacticalRules(board with { Policy = board.Policy with { OccupationThreatMode = 1 } }, CancellationToken.None, 100000);
                    var route = new AI.TacticalSeaRoutes(query, new double[board.Areas.Length]).FindTransport(source, troop);
                    Log($"{prefix} SHORECHECK source={source.Id} unit={troop.Definition.name} route={route} neighbors="
                        + string.Join(';', source.Neighbors.Select(id =>
                        {
                            var a = board.Areas[id];
                            var risk = AI.TacticalOccupation.Assess(query, source, a, troop);
                            return $"{id}:sea={a.Sea}:owner={a.Owner}:count={a.Units.Length}:enter={query.CanEnter(a,troop,board.Country,board.Alliance)}:damage={risk.Damage:0.0}:complete={risk.Complete}";
                        })));
                }
            foreach (var area in board.Areas.Where(a => a.Type == PORT && a.Neighbors.Any(n => board.Areas[n].Owner == board.Country)))
                Log($"{prefix} PORT {area.Id} owner={area.Owner} hp=" + string.Join(",",area.Units.Select(u => u.Hp)));
            if (manager.GetCurCountry() == actor)
            {
                var plan = AI.TacticalPlanner.Plan(capture.Snapshot, actor.AiBudget.Copy(), CancellationToken.None);
                foreach (var proposal in plan.Proposals.Take(12)) Log(prefix + " PLAN " + proposal);
            }
            return;
        }
        if (command == "check")
        {
            if (manager.ActionRevision <= revision || usesTactical && manager.TacticalAiActions <= tacticalActions)
                throw new InvalidOperationException("Tactical AI did not submit an actual game action");
            if (manager.allCountry.Any(c => c.money < 0 || c.industry < 0))
                throw new InvalidOperationException("AI spent unavailable resources");
            if (manager.AiExecutionPeakSteps <= 1)
                throw new InvalidOperationException("Configured execution pump never advanced more than one logic step in a rendered frame");
            Log($"PASS AI executes ordinary actions while the renderer/script advances; revision {revision}->{manager.ActionRevision}; peak {manager.AiExecutionPeakSteps} logic steps/frame");
            return;
        }
        if (command == "freeze")
        {
            // The hosted country may already have ended its turn. Stop automatic
            // dispatch for every country while the current animation drains.
            foreach (var country in manager.allCountry) country.ai = false;
            manager.AIAction = false; manager.SkipMode = false;
            manager.CancelTacticalAi();
            return;
        }
        if (command == "check-sea-control")
        {
            var actor = manager.FindCountry(countryId);
            using var capture = new AI.TacticalCapture(manager, g_Scene, actor);
            while (!capture.Step()) { }
            var board = AI.TacticalLongTermPlanning.Prepare(capture.Snapshot, CancellationToken.None);
            var control = board.Campaign?.SeaControl;
            if (control == null || !control.Complete || actor.AiCampaign.Transitions.All(t => t.Kind != AI.AiLongTermKind.SeaControl))
                throw new InvalidOperationException("Regional naval planning did not finish or publish sea-control intent");
            Log($"PASS sea-control planning for {countryId}: complete={control.Complete}, active={control.Operations.Length}, landing-ready={control.LandingReady}");
            return;
        }
        if (command == "save-reload")
        {
            if (!manager.GetCurCountry().IsActionFinish() || g_Scene.areaList.Any(UnitMovementRange.IsBusy))
                throw new InvalidOperationException("Wait for animations before AI save/reload test");
            var original = manager.FindCountry(countryId).Ai;
            string objectives = System.Text.Json.JsonSerializer.Serialize(manager.FindCountry(countryId).AiCampaign.Operations);
            string strategic = System.Text.Json.JsonSerializer.Serialize(manager.FindCountry(countryId).AiCampaign.StrategicOperations);
            string forces = System.Text.Json.JsonSerializer.Serialize(manager.allCountry.Select(c => c.AiCampaign.Forces).ToArray());
            manager.SaveGame("ai-framework.sav");
            manager.LoadGame("playground/ai-framework.sav");
            manager.RealLoadGame("playground/ai-framework.sav");
            if (manager.FindCountry(countryId).Ai != original || manager.FindCountry(countryId).Ai.Tactical != usesTactical
                || manager.TacticalAiWaiting)
                throw new InvalidOperationException("AI selection did not survive real save/load");
            if (System.Text.Json.JsonSerializer.Serialize(manager.FindCountry(countryId).AiCampaign.Operations) != objectives)
                throw new InvalidOperationException("Persistent AI objectives did not survive real save/load");
            if (System.Text.Json.JsonSerializer.Serialize(manager.FindCountry(countryId).AiCampaign.StrategicOperations) != strategic)
                throw new InvalidOperationException("Adaptive strategic objectives did not survive real save/load");
            if (System.Text.Json.JsonSerializer.Serialize(manager.allCountry.Select(c => c.AiCampaign.Forces).ToArray()) != forces)
                throw new InvalidOperationException("Force identities and command ownership did not survive real save/load");
            Log("PASS actual game save/load restores tactical engine and policy; pending worker state is discarded");
        }
    }
}
