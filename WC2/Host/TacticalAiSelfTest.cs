using System.Diagnostics;
using System.Xml.Linq;
using WC2.AI;

namespace WC2;

internal static class TacticalAiSelfTest
{
    internal static void Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Tactical AI: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var world = Fixture();
        checks += AiExecutionSelfTest.Run();
        checks += AllAiModeSelfTest.Run();
        Check(AiSelection.Read(new XElement("country"), new XElement("battle"), "unused.xml").Engine == "legacy",
            "missing configuration keeps legacy AI");
        var xml = XElement.Parse("<battle ai-engine='tactical-v1'><country ai-engine='legacy'/></battle>");
        Check(AiSelection.Read(xml.Element("country"), xml, "unused.xml").Engine == "legacy"
            && AiSelection.Read(new XElement("country"), xml, "unused.xml").Tactical,
            "country override and battle-wide defaults are independent of human/computer flag");
        var inline = XElement.Parse("<country ai-engine='tactical-v1'><ai-policy workers='1' reserve-fraction='0.4'/></country>");
        Check(AiSelection.Read(inline, null, "unused.xml").Policy.ReserveFraction == .4,
            "inline effective policy is editable XML");
        var acquisitionPolicy = AiSelection.Read(XElement.Parse("<country ai-engine='tactical-v2'><ai-policy recruit-assault-weight='1.5' recruit-defence-weight='2' airborne-land-search-offset='3' airborne-loss-tolerance='0.6'/></country>"), null, "unused.xml").Policy;
        Check(acquisitionPolicy.RecruitAssaultWeight == 1.5 && acquisitionPolicy.RecruitDefenceWeight == 2
            && acquisitionPolicy.AirborneLandSearchOffset == 3 && acquisitionPolicy.AirborneLossTolerance == .6,
            "recruitment task weights and airborne constraints are configurable through XML");
        var harvestPolicy = AiSelection.Read(XElement.Parse("<country ai-engine='tactical-v3'><ai-policy recruit-harvest-enemies-per-unit='6' recruit-harvest-enemy-increment='2'/></country>"), null, "unused.xml").Policy;
        Check(harvestPolicy.RecruitHarvestEnemiesPerUnit == 6 && harvestPolicy.RecruitHarvestEnemyIncrement == 2,
            "harvest enemy grouping and progression are editable XML policy fields");
        foreach (string invalidHarvest in new[] { "recruit-harvest-enemies-per-unit='0'", "recruit-harvest-enemy-increment='-1'" })
        {
            bool rejected = false;
            try { AiSelection.Read(XElement.Parse($"<country ai-engine='tactical-v3'><ai-policy {invalidHarvest}/></country>"), null, "unused.xml"); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "invalid harvest ratios are rejected before planning: " + invalidHarvest);
        }
        var comparison = XElement.Parse("<country ai-engine='tactical-v1'><ai-policy combat-depth='3'/></country>");
        Check(AiSelection.Read(comparison, null, "unused.xml").Policy.CombatDepth == 0,
            "v1 keeps basic scoring even if a shared template includes combat depth");
        comparison.SetAttributeValue("ai-engine", "tactical-v2");
        Check(AiSelection.Read(comparison, null, "unused.xml").Policy.CombatDepth == 3,
            "v2 enables fine combat planning through the same XML interface");
        bool invalid = false;
        try { AiSelection.Read(new XElement("country", new XAttribute("ai-engine", "typo")), null, "unused.xml"); }
        catch (InvalidDataException) { invalid = true; }
        Check(invalid, "unknown engine is diagnosed rather than silently changing AI");

        using var capture = new TacticalCapture(g_GameManager, g_Scene, world.Owner);
        int slices = 0;
        while (!capture.Step()) { if (++slices > 100) throw new Exception("Capture did not finish"); }
        var snapshot = capture.Snapshot;
        var originalEngine = world.Owner.Ai;
        world.Owner.Ai = originalEngine with { Engine = "tactical-v3" };
        using (var v3Capture = new TacticalCapture(g_GameManager, g_Scene, world.Owner))
        {
            while (!v3Capture.Step()) { }
            Check(v3Capture.Snapshot.PostAttackPlanning && !snapshot.PostAttackPlanning,
                "live v3 selection opts into post-shot planning while v2 snapshots keep their original evaluator");
        }
        world.Owner.Ai = originalEngine;
        Check(slices >= g_Scene.areaCount, "capture obeys the per-frame item limit");
        world.Actor.hp = 1;
        world.Actor.basicAbilities.combat.attack.range.maxRange = 60000;
        Check(snapshot.Areas[0].Units[0].Hp == 100
            && snapshot.Areas[0].Units[0].Definition.combat.attack.range.maxRange == 1000,
            "worker snapshot remains detached after live units and definitions change");
        world.Actor.hp = 100;
        world.Actor.basicAbilities.combat.attack.range.maxRange = 1000;
        var conditionalHeal = new CardDef { id = (CARD_ID)976002, price = 1, round = 3, tech = 0 };
        conditionalHeal.effects.Add(new ArmyHealthEffectDef { type = "buff-army", target = BuffArmyTarget.ALL,
            packedAmount = 0x8064 });
        int healingMoney = world.Owner.money;
        world.Owner.money = 100;
        Check(capture.CanHealAfterDamage(conditionalHeal, g_Scene.GetArea(0), 0) && world.Actor.hp == 100,
            "a currently ready supply capability can be retained for damage later in a plan without wounding a live unit");
        world.Owner.SetCardRound((int)conditionalHeal.id, 1);
        Check(!capture.CanHealAfterDamage(conditionalHeal, g_Scene.GetArea(0), 0),
            "native supply cooldown prevents a conditional combat-heal capability from being captured");
        world.Owner.SetCardRound((int)conditionalHeal.id, 0);
        world.Owner.money = 0;
        Check(!capture.CanHealAfterDamage(conditionalHeal, g_Scene.GetArea(0), 0),
            "supply availability is queried again after a live treasury change rather than cached as a turn-wide boolean");
        world.Actor.hp = 20;
        world.Owner.SetCardRound((int)conditionalHeal.id,1);
        var woundedArea = snapshot.Areas[0] with { Units=[snapshot.Areas[0].Units[0] with { Hp=20 }] };
        Check(capture.PreviewRecovery(conditionalHeal,woundedArea,0) is { ReadyIn:1 },
            "native recovery preparation can quote a near-ready capability without pretending it is executable or affordable now");
        world.Owner.SetCardRound((int)conditionalHeal.id,2);
        Check(capture.PreviewRecovery(conditionalHeal,woundedArea,0)==null,
            "native recovery quotes respect the configured preparation horizon instead of using a hardcoded supply turn");
        world.Owner.SetCardRound((int)conditionalHeal.id,0);
        world.Actor.hp = 100;
        world.Owner.money = healingMoney;
        world.Owner.AiBudget.Begin(0, world.Owner);
        var budget = world.Owner.AiBudget.Copy();
        SetRandSeed(1024); int expectedCombat = GetRand(); SetRandSeed(1024);
        SetAIRandSeed(2048); int expectedAi = GetAIRand(); SetAIRandSeed(2048);
        var plan = Task.Run(() => TacticalPlanner.Plan(snapshot, budget, CancellationToken.None)).GetAwaiter().GetResult();
        Check(GetRand() == expectedCombat && GetAIRand() == expectedAi && world.Actor.hp == 100,
            "background planning consumes neither gameplay random stream nor live HP");
        var best = plan.Proposals[0];
        Check(best.Action == AiAction.Attack && best.Target == 1,
            "equivalent attacks prioritize the last enemy land area and national elimination");
        var parallel = TacticalPlanner.Plan(snapshot with { Policy = snapshot.Policy with { Workers = 1 } }, budget, CancellationToken.None);
        Check(plan.Proposals.SequenceEqual(parallel.Proposals), "one/two-worker results have deterministic ordering");
        var rules = new TacticalRules(snapshot, CancellationToken.None);
        var forecast = rules.Forecast(snapshot.Areas[0], snapshot.Areas[1], snapshot.Areas[0].Units[0], snapshot.Areas[1].Units[0]);
        var fight = new CFight(); fight.FirstAttack(0, 1);
        Check(forecast.Damage == Math.Min(10, fight.targetArmyReceiveDamage)
            && forecast.Counter == fight.startArmyReceiveDamage && forecast.KillChance == 1,
            "fixed-dice damage and counter forecasts match the production calculator");

        var allied = snapshot.Areas[4] with { Owner = 1, Alliance = snapshot.Alliance };
        Check(!rules.CanEnter(allied, snapshot.Areas[0].Units[0], snapshot.Country, snapshot.Alliance),
            "hosted players and computer countries both refuse allied land annexation");
        var core = snapshot with
        {
            Countries = snapshot.Countries.Select(c => c.Id == 1 ? c with { Defeat = DEFEAT_TYPE.CORE } : c).ToArray(),
            Areas = snapshot.Areas.Select(a => a.Id == 1 ? a with { Type = CAPITAL } : a).ToArray()
        };
        Check(new TacticalRules(core, CancellationToken.None).WouldEliminate(core.Areas[1], true),
            "core defeat recognizes the last non-normal land area");

        var opportunities = Enum.GetValues<AiSpend>().Select((category, i) => new TacticalCard(100 + i,
            category == AiSpend.Strike ? 1 : 0, 0, category == AiSpend.Enhancement ? 0 : -1,
            category, 0, 0, -1, 1000, -1, 0, INDUSTRY, FORT,
            EconomicGain: category == AiSpend.Construction ? 4 : 0)).ToArray();
        var cardsOnly = snapshot with
        {
            Cards = opportunities.Select(c => c.Category == AiSpend.Enhancement ? c with
                { Improvement = new([snapshot.Areas[0].Units[0] with { AttackBonus = 10, Hp = 200, MaxHp = 200 }]) } : c).ToArray(),
            Areas = snapshot.Areas.Select(a => a with { Units = a.Units.Select(u => u with { Active = false }).ToArray() }).ToArray()
        };
        var cardPlan = TacticalPlanner.Plan(cardsOnly, budget, CancellationToken.None);
        var peaceful = cardsOnly with { Areas = cardsOnly.Areas.Select(a => a.Owner == cardsOnly.Country
            ? a : a with { Units = [] }).ToArray() };
        Check(opportunities.Where(c => c.Category != AiSpend.Construction)
                .All(c => cardPlan.Proposals.Any(p => p.Card?.Category == c.Category))
            && TacticalPlanner.Plan(peaceful, budget, CancellationToken.None).Proposals.Any(p => p.Card?.Category == AiSpend.Construction),
            "one budget handles recruitment, construction, enhancement, fortification and strikes");
        var capped = budget.Copy(); capped.Strikes[1] = 2;
        Check(!TacticalPlanner.Plan(cardsOnly, capped, CancellationToken.None).Proposals.Any(p => p.Card?.Category == AiSpend.Strike),
            "per-target strike limit prevents unlimited air harassment");
        Check(!budget.Allows(opportunities[0] with { Money = 1 }, snapshot, false), "budget cannot invent money");
        Check(!budget.Allows(opportunities[0], snapshot with
            { Policy = snapshot.Policy with { ReinforcementShare = 0 } }, false),
            "zero category share disables spending even for a free card");
        var armyDefeat = snapshot with
        {
            Countries = snapshot.Countries.Select(c => c.Id == 1 ? c with { Defeat = DEFEAT_TYPE.ARMY } : c).ToArray()
        };
        Check(new TacticalRules(armyDefeat, CancellationToken.None).WouldEliminate(armyDefeat.Areas[1], true),
            "army defeat includes occupation of the enemy's last land area");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        bool stopped = false;
        try { TacticalPlanner.Plan(snapshot, budget, cancelled.Token); }
        catch (OperationCanceledException) { stopped = true; }
        Check(stopped, "background work observes cancellation");

        var controller = new TacticalAiController(g_GameManager, g_Scene);
        Check(controller.Poll(world.Owner).Pending, "unfinished capture is pending, not an exhausted turn");
        Check(controller.CanPump, "skip mode can resume an unfinished capture without waiting a rendered frame");
        g_GameManager.ActionRevision++;
        Check(controller.Poll(world.Owner).Pending, "changed game revision discards and restarts partial capture");
        controller.Reset();
        AiPoll poll = default;
        var deadline = Stopwatch.StartNew();
        do
        {
            poll = controller.Poll(world.Owner);
            if (deadline.ElapsedMilliseconds > 5000) throw new Exception("Controller did not finish");
            if (poll.Pending) Thread.Yield();
        } while (poll.Pending);
        Check(poll.Action?.actionType == ActionNode.ATTACK_NODE && poll.Action.targetAreaId == 1,
            "completed worker plan becomes one validated ordinary game command");
        controller.Reset();

        string folder = Path.GetFullPath("tmp/tactical-ai-selftest"); Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "extension.bin");
        world.Owner.AiBudget.Strikes[1] = 1;
        using (var file = new ecFile())
        {
            file.Open(path, "wb"); file.WriteInt32(42); AiPersistence.Write(file, g_GameManager);
        }
        world.Owner.Ai = AiSelection.Legacy;
        world.Owner.AiBudget = new();
        using (var file = new ecFile())
        {
            file.Open(path, "rb"); file.ReadInt32(); long before = file.GetCurPos();
            Check(PlayerMovementUndo.ReadPayload(file) == null && file.GetCurPos() == before,
                "absent undo record does not consume the following AI extension");
            AiPersistence.Restore(AiPersistence.Read(file), g_GameManager);
        }
        Check(world.Owner.Ai.Tactical && world.Owner.AiBudget.Strikes.GetValueOrDefault(1) == 1,
            "save extension restores engine, effective policy and turn budget");
        var exported = BattleXmlWriter.Country(world.Owner);
        Check(AiSelection.Read(exported, null, "unused.xml") == world.Owner.Ai,
            "scenario export embeds a portable effective AI policy");
        foreach (var c in g_GameManager.allCountry) c.Ai = c.ScenarioAi = AiSelection.Legacy;
        using (var file = new ecFile()) { file.Open(path, "wb"); file.WriteInt32(42); AiPersistence.Write(file, g_GameManager); }
        Check(new FileInfo(path).Length == 4, "legacy-only saves retain the old layout without AI metadata");
        checks += TacticalCombatSelfTest.Run(snapshot);
        checks += TacticalRecoveryReserveSelfTest.Run(snapshot);
        checks += TacticalRetreatFireSelfTest.Run(snapshot);
        checks += TacticalForwardSupportSelfTest.Run(snapshot);
        checks += TacticalEconomySelfTest.Run(snapshot);
        checks += TacticalStrikeSelfTest.Run(snapshot);
        checks += TacticalProcurementSelfTest.Run(snapshot);
        checks += TacticalProtectionSelfTest.Run(snapshot);
        checks += TacticalBreakoutCaptureSelfTest.Run(snapshot);
        checks += TacticalRearCommandSelfTest.Run();
        checks += TacticalAdvantageSelfTest.Run(snapshot);
        checks += TacticalSiegeReinforcementSelfTest.Run(snapshot);
        checks += TacticalTopologySelfTest.Run(snapshot);
        checks += TacticalSupportIndexSelfTest.Run(snapshot);
        checks += TacticalExpeditionSelfTest.Run(snapshot);
        checks += TacticalMaritimeCampaignSelfTest.Run(snapshot);
        checks += TacticalLandingAccessSelfTest.Run(snapshot);
        checks += TacticalLandDepartureSelfTest.Run(snapshot);
        checks += TacticalLandingClusterSelfTest.Run(snapshot);
        checks += TacticalLandingSupportSelfTest.Run(snapshot);
        checks += TacticalCampaignSelfTest.Run(snapshot);
        checks += TacticalMaritimePlansSelfTest.Run(snapshot);
        checks += TacticalOperationalSelfTest.Run(snapshot);
        checks += TacticalOperationalAssaultSelfTest.Run(snapshot);
        checks += TacticalLongTermPlansSelfTest.Run(snapshot);
        checks += TacticalForceOrganizationSelfTest.Run(snapshot);
        checks += TacticalSeaControlSelfTest.Run(snapshot);
        checks += TacticalConquestPlanSelfTest.Run(snapshot);
        checks += TacticalPlanBudgetSelfTest.Run(snapshot);
        checks += TacticalProductionPlanningSelfTest.Run(snapshot);
        checks += ActionOutcomeSelfTest.Run();
        TacticalPerformanceProbe.Run(snapshot);
        checks += TacticalConvoySelfTest.Run(snapshot);
        checks += TacticalAdvanceSelfTest.Run(snapshot);
        checks += TacticalCoalitionSelfTest.Run(snapshot);
        checks += TacticalThreatFilterSelfTest.Run(snapshot);
        checks += TacticalPostAttackSelfTest.Run(snapshot);
        checks += TacticalFormationSelfTest.Run(snapshot);
        checks += TacticalReachableThreatSelfTest.Run(snapshot);
        checks += TacticalReuseSelfTest.Run(snapshot, world.Owner, world.Actor);
        checks += TacticalExecutionSelfTest.Run(world.Owner);
        checks += TacticalExpeditionExecutionSelfTest.Run();
        checks += AiExecutionIntegritySelfTest.Run();
        checks += SpectatorSelfTest.Run(folder);
        Console.WriteLine($"Tactical AI framework: {checks} checks passed.");
    }

    private static (CCountry Owner, CArmy Actor) Fixture()
    {
        var manager = g_GameManager;
        manager.ClearBattle(); manager.currentCountryIndex = 0; manager.currentTurnNumMinusOne = 0;
        manager.gameMode = CGameManager.CONQUEST; manager.AIAction = true; manager.ActionRevision = 0;
        CObjectDef.Instance().resolvedCardTabVariants[0] = Enumerable.Range(0, 5).Select(_ => new List<CARD_ID>()).ToArray();
        var owner = new CCountry { id = "a", alliance = 1, Ai = new("tactical-v2", new() { CaptureItemsPerFrame = 1 }) };
        var b = new CCountry { id = "b", alliance = 2 };
        var c = new CCountry { id = "c", alliance = 3 };
        manager.allCountry.AddRange([owner, b, c]);
        g_Scene.areaList.Clear(); g_Scene.areaCount = 5;
        int[][] edges = [[1, 2, 4], [0], [0, 3], [2], [0]];
        g_Scene.adjoin = new int[85];
        for (int i = 0; i < edges.Length; i++)
        {
            var country = i is 0 or 4 ? owner : i == 1 ? b : c;
            country.areaIdList.Add(i);
            g_Scene.areaList.Add(new CArea { id = i, country = country,
                info = new AreaInfo { enable = true, areaType = NORMAL, armyPos = [i * 100, 0] } });
            g_Scene.adjoin[i * 17] = edges[i].Length;
            for (int j = 0; j < edges[i].Length; j++) g_Scene.adjoin[i * 17 + j + 1] = edges[i][j];
        }
        CArmy Unit(int id, CCountry country, int damage)
        {
            var definition = new ArmyDef { id = id, name = "test-" + id, hp = 100, movement = 3, minAttack = damage, maxAttack = damage };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            var unit = new CArmy(); unit.Init(definition, country); unit.active = true;
            return unit;
        }
        var actor = Unit(9000, owner, 4); g_Scene.GetArea(0).AddArmy(actor, false);
        foreach (int id in new[] { 1, 2 })
        {
            var unit = Unit(9000 + id, g_Scene.GetArea(id).country, 1); unit.hp = 10;
            g_Scene.GetArea(id).AddArmy(unit, false);
        }
        return (owner, actor);
    }
}
