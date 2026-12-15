using System.Xml.Linq;

namespace WC2;

internal static class TacticalAiLiveTest
{
    private static long revision;
    private static string countryId;
    private static long tacticalActions;
    private static bool usesTactical;

    internal static void Run(string command)
    {
        var manager = g_GameManager;
        if (!manager.IsPlayground) throw new InvalidOperationException("AI smoke tests require an isolated Playground");
        if (command is "start" or "start-world" or "start-world-v2" or "start-world-v2-normal" or "start-world-v2-advanced"
            or "start-world-v3" or "start-world-v3-normal" or "start-world-v3-advanced"
            or "start-world-v4" or "start-world-v4-normal" or "start-world-v4-advanced"
            or "start-world-v5" or "start-world-v5-normal" or "start-world-v5-advanced" or "start-world-legacy")
        {
            if (command == "start") PlayerMovementSelfTest.Live("attack");
            else
            {
                var game = (CGameState)CStateManager.Instance().currentState;
                if (game.guiBegin.IsShown) game.guiBegin.OnEvent(Event.Button(game.guiBegin.buttonOk));
            }
            var actor = manager.GetCurCountry();
            countryId = actor.id;
            var xml = manager.BuildBattleXml();
            var country = xml.Root.Elements("list").Where(e => (string)e.Attribute("name") == "country")
                .Elements("country").Single(e => (string)e.Attribute("id") == countryId);
            // The source scenario may already opt several countries into new AI.
            // This isolated probe intentionally tests one hosted country only.
            foreach (var other in country.Parent.Elements("country").Where(e => e != country))
            {
                other.SetAttributeValue("ai-engine", "legacy");
                other.Attribute("ai-config")?.Remove();
                other.Element("ai-policy")?.Remove();
            }
            usesTactical = command != "start-world-legacy";
            country.SetAttributeValue("ai-engine", !usesTactical ? "legacy"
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
            if (actor.Ai.Tactical != usesTactical || manager.allCountry.Any(c => c != actor && c.Ai.Tactical))
                throw new InvalidOperationException("Per-country engine dispatch did not load");
            manager.AIAction = true;
            manager.SkipMode = command is not ("start-world-v2-normal" or "start-world-v3-normal" or "start-world-v4-normal" or "start-world-v5-normal" or "start-world-legacy");
            manager.AiExecutionPeakSteps = 0;
            revision = manager.ActionRevision;
            tacticalActions = manager.TacticalAiActions;
            Log("PASS tactical AI configured from actual scenario XML; starting hosted turn with "
                + (manager.SkipMode ? "SkipMode" : "normal animations"));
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
        if (command == "save-reload")
        {
            if (!manager.GetCurCountry().IsActionFinish() || g_Scene.areaList.Any(UnitMovementRange.IsBusy))
                throw new InvalidOperationException("Wait for animations before AI save/reload test");
            var original = manager.FindCountry(countryId).Ai;
            var objectives = manager.FindCountry(countryId).AiCampaign.Operations.ToArray();
            string strategic = System.Text.Json.JsonSerializer.Serialize(manager.FindCountry(countryId).AiCampaign.StrategicOperations);
            manager.SaveGame("ai-framework.sav");
            manager.LoadGame("playground/ai-framework.sav");
            manager.RealLoadGame("playground/ai-framework.sav");
            if (manager.FindCountry(countryId).Ai != original || manager.FindCountry(countryId).Ai.Tactical != usesTactical
                || manager.TacticalAiWaiting)
                throw new InvalidOperationException("AI selection did not survive real save/load");
            if (!manager.FindCountry(countryId).AiCampaign.Operations.SequenceEqual(objectives))
                throw new InvalidOperationException("Persistent AI objectives did not survive real save/load");
            if (System.Text.Json.JsonSerializer.Serialize(manager.FindCountry(countryId).AiCampaign.StrategicOperations) != strategic)
                throw new InvalidOperationException("Adaptive strategic objectives did not survive real save/load");
            Log("PASS actual game save/load restores tactical engine and policy; pending worker state is discarded");
        }
    }
}
