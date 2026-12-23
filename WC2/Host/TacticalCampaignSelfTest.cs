using System.Text.Json.Nodes;
using System.Xml.Linq;
using WC2.AI;

namespace WC2;

internal static class TacticalCampaignSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Persistent campaign: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int hp = 100, bool navy = false)
        {
            var definition = new ArmyDef { id = 91000 + checked((int)key), hp = hp, movement = 3,
                minAttack = 6, maxAttack = 6, isNavy = navy };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definition.combat.attack.range.maxRange = 1000;
            return new(key, 0, definition, hp, hp, 3, true, navy ? 0 : 1 << (int)CARRIER,
                0, 0, 0, 0, 100, 0, 0);
        }
        var passenger = Unit(1);
        var ship = Unit(2, 400, navy: true);
        var defender = Unit(3);
        int[][] links = [[1], [0, 2, 5], [1, 3], [2, 4], [3], [1, 6], [5]];
        var areas = links.Select((neighbors, id) => new TacticalArea(id,
            id is 0 or 2 or 3 ? 0 : id is 4 or 6 ? 1 : -1,
            id is 0 or 2 or 3 ? 1 : id is 4 or 6 ? 2 : -1,
            true, id is not (0 or 4 or 6), false, id * 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0,
            neighbors, id == 0 ? [Unit(4)] : id == 2 ? [passenger] : id == 3 ? [ship] : id == 4 ? [defender] : [],
            StrategicValue: id == 6 ? 2000 : 0)).ToArray();
        var previous = new AiOperation(AiOperationKind.Landing, 0, 4, 0, 0, 4, 100);
        var board = template with { Country = 0, Alliance = 1, Turn = 1, Areas = areas,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND, 300), new(1, "enemy", 2, DEFEAT_TYPE.LAND, 100)],
            Money = 1000, Industry = 1000, MoneyIncome = 300, IndustryIncome = 0,
            Cards = [], TransportCards = [], PostAttackPlanning = true, PersistentPlanning = true,
            CampaignState = new() { Operations = [previous] }, LandingCosts = [new(4, 77, 88, 100, 20)],
            Policy = template.Policy with { Workers = 1, CombatDepth = 0, ReserveFraction = 0, EmergencyReserveFraction = 0 } };
        TacticalSnapshot Prepare(TacticalSnapshot snapshot)
        {
            snapshot = snapshot with { Maritime = TacticalMaritimeCampaign.Assess(snapshot, CancellationToken.None) };
            return snapshot with { Campaign = new(snapshot, CancellationToken.None) };
        }
        board = Prepare(board);
        Check(board.Campaign.LandingGoal == 4,
            "a committed landing retains its beach instead of switching to a more valuable island every turn");
        Check(board.Campaign.State.Operations.Single().LastProgressTurn == 1,
            "approaching the committed beach updates cross-turn progress");
        Check(board.Campaign.Landing.AssaultCommitted,
            "a deployed landing assault is recorded independently of escorts and fire support");
        var supportOnly = Unit(30);
        supportOnly.Definition.combat.attack.range.minRange = 1500;
        supportOnly.Definition.combat.attack.range.maxRange = 2000;
        var wiped = Prepare(board with { CampaignState = board.Campaign.State,
            Areas = board.Areas.Select(a => a.Id == 2 ? a with { Units = [supportOnly] } : a).ToArray() });
        Check(wiped.Campaign.Landing == null && wiped.Campaign.State.LandingLossTurn == board.Turn,
            "losing every deployed assault cancels the landing even with rear reserves and live support");
        var sameTurn = Prepare(wiped with { CampaignState = wiped.Campaign.State });
        Check(sameTurn.Campaign.Landing == null,
            "a cancelled landing is not silently recreated by the next plan in the same turn");
        Check(Prepare(wiped with { Turn = board.Turn + 1, CampaignState = wiped.Campaign.State }).Campaign.Landing != null,
            "a later turn may organize a new landing from surviving home assault reserves");
        var landedAssault = Prepare(board with { CampaignState = board.Campaign.State,
            Areas = board.Areas.Select(a => a.Id == 2 ? a with { Units = [] }
                : a.Id == 4 ? a with { Owner = 0, Alliance = 1, Units = [passenger] } : a).ToArray() });
        Check(landedAssault.Campaign.Footholds.Any(o => o.Target == 4) && landedAssault.Campaign.LandingGoal == 6
            && landedAssault.Campaign.State.LandingLossTurn == -1,
            "actual landing completes the old voyage creates independent foothold development and selects another enemy shore");
        var developedLater = Prepare(landedAssault with { Turn = 20, CampaignState = landedAssault.Campaign.State });
        Check(developedLater.Campaign.Footholds.Any(o => o.Target == 4),
            "an owned foothold development task outlives the unrelated naval voyage stall timer");
        Check(landedAssault.Campaign.Seed?.Area == 4
            && landedAssault.Campaign.Score(new(AiAction.Card, 4, 4, 0, -1, 1, "develop old foothold",
                new TacticalCard(88, 4, 0, -1, AiSpend.Reinforcement, 100, 20, -1, 0, -1, 0,
                    NO_CONSTRUCTION, NO_INSTALLATION))).OperationPriority == 3,
            "the old foothold keeps its real development funds and purchase priority while a new voyage is active");
        Check(!landedAssault.Campaign.Allows(new(AiAction.Move, 4, 3, 0, passenger.Key, 999, "strip foothold", Destination: 3)),
            "a new voyage cannot take the last defender from a low-value foothold");
        var relieved = Prepare(landedAssault with { CampaignState = landedAssault.Campaign.State,
            Areas = landedAssault.Areas.Select(a => a.Id == 3 ? a with { Units = [ship, Unit(40)] } : a).ToArray() });
        Check(relieved.Campaign.Allows(new(AiAction.Move, 3, 4, 1, 40, 999, "replace foothold guard", Destination: 4,
            Sequence: new([new(AiAction.Move, 3, 4, 40, 4), new(AiAction.Move, 4, 3, passenger.Key, 3, Embarkation: true)]))),
            "an actual replacement arriving first allows the old foothold defender to join a new voyage");
        Check(!relieved.Campaign.Allows(new(AiAction.Move, 3, 4, 1, 40, 999, "temporary relief is not a garrison", Destination: 4,
            Sequence: new([new(AiAction.Move, 3, 4, 40, 4), new(AiAction.Move, 4, 3, 40, 3, Embarkation: true),
                new(AiAction.Move, 4, 3, passenger.Key, 3, Embarkation: true)]))),
            "a replacement that leaves again cannot be counted as a permanent foothold guard later in the same batch");
        var lostFoothold = Prepare(landedAssault with { CampaignState = landedAssault.Campaign.State,
            Countries = board.Countries.Append(new TacticalCountry(2, "ally", board.Alliance, DEFEAT_TYPE.LAND)).ToArray(),
            Areas = landedAssault.Areas.Select(a => a.Id == 4 ? a with { Owner = 2, Alliance = board.Alliance } : a).ToArray() });
        Check(!lostFoothold.Campaign.Footholds.Any(o => o.Target == 4) && lostFoothold.Campaign.LandingGoal == 6,
            "losing the old foothold ends only its development task and leaves the independent voyage valid");
        var alliedBeach = Prepare(board with { CampaignState = board.Campaign.State,
            Countries = board.Countries.Append(new TacticalCountry(2, "ally", board.Alliance, DEFEAT_TYPE.LAND)).ToArray(),
            Areas = board.Areas.Select(a => a.Id == 2 ? a with { Units = [] }
                : a.Id == 4 ? a with { Owner = 2, Alliance = board.Alliance, Units = [] } : a).ToArray() });
        Check(alliedBeach.Campaign.LandingGoal == 6 && alliedBeach.Campaign.State.LandingLossTurn == -1,
            "an ally acquiring the old beach immediately retargets another hostile shore without a false assault-wipeout cooldown");
        var occupied = new TacticalSeaRoutes(new(board, CancellationToken.None), new double[7]);
        Check(occupied.FindLocked(board.Areas[2], passenger)?.First == 3,
            "the trailing transport joins the already forward naval cover toward the locked beach");
        var atShore = Prepare(board with { Areas = areas.Select(a => a.Id == 2 ? a with { Units = [] }
            : a.Id == 3 ? a with { Units = [ship, passenger with { Slot = 1 }] } : a).ToArray() });
        Check(new TacticalSeaRoutes(new(atShore, CancellationToken.None), new double[7])
            .FindLocked(atShore.Areas[3], passenger) == null,
            "transports at an occupied locked beach stay to clear it instead of sailing to another port");
        var empty = Prepare(atShore with { Areas = atShore.Areas.Select(a => a.Id == 4 ? a with { Units = [] } : a).ToArray() });
        Check(new TacticalSeaRoutes(new(empty, CancellationToken.None), new double[7])
            .FindLocked(empty.Areas[3], passenger)?.First == 4,
            "an empty locked beach is landed immediately on the next actual legal move");
        var earlyCoast = Prepare(board with { Areas = board.Areas.Select(a => a.Id == 2
            ? a with { Neighbors = [1, 3, 6] } : a.Id == 6 ? a with { Neighbors = [2], Units = [] } : a).ToArray() });
        var earlyLanding = TacticalPlanner.Plan(earlyCoast, new(), CancellationToken.None).Proposals.First();
        Check(earlyCoast.Campaign.LandingGoal == 4 && earlyLanding.Source == 2 && earlyLanding.Destination == 6
            && earlyLanding.FootholdTarget == 6 && earlyLanding.OperationPriority == 3,
            "actual root planning lands at an adjacent vacant coast en route without first reaching the locked beach's sea waypoint");
        var thirdParty = Prepare(earlyCoast with { Countries = earlyCoast.Countries.Append(new TacticalCountry(2, "another enemy", 3, DEFEAT_TYPE.LAND)).ToArray(),
            Areas = earlyCoast.Areas.Select(a => a.Id == 6 ? a with { Owner = 2, Alliance = 3 } : a).ToArray() });
        Check(TacticalAdjacentLanding.Plan(new(thirdParty, CancellationToken.None)).Any(p => p.Source == 2 && p.Destination == 6)
            && thirdParty.Campaign.LandingGoal == 4,
            "local en-route landing checks include a different hostile faction without globally replacing the voyage objective beforehand");
        Check(!TacticalAdjacentLanding.Plan(new(earlyCoast with { Areas = earlyCoast.Areas.Select(a => a.Id == 6
            ? a with { Spectator = true } : a).ToArray() }, CancellationToken.None)).Any(p => p.Destination == 6),
            "opportunistic landing still excludes observer shores");
        Check(!TacticalAdjacentLanding.Plan(new(earlyCoast with { Areas = earlyCoast.Areas.Select(a => a.Id == 6
            ? a with { Units = [defender] } : a).ToArray() }, CancellationToken.None)).Any(p => p.Destination == 6),
            "an occupied adjacent shore is not treated as an empty landing");
        var recall = new TacticalProposal(AiAction.Move, 3, 2, 0, ship.Key, 9999, "recall cover", Destination: 2);
        Check(!board.Campaign.Allows(recall),
            "a naval screen at the beach cannot be recalled offshore to meet a trailing transport");
        var retreatFire = recall with { Sequence = new([new(AiAction.Move, 3, 2, ship.Key, 2),
            new(AiAction.Attack, 2, 4, ship.Key)]) };
        Check(board.Campaign.Allows(retreatFire),
            "a real minimum-range reposition that fires on the landing objective remains possible");
        var landed = new TacticalProposal(AiAction.Move, 3, 4, 1, passenger.Key, 1, "land", Destination: 4);
        Check(atShore.Campaign.Allows(landed) && atShore.Campaign.Score(landed).OperationPriority == 3,
            "landing passengers can leave their cover at sea and outrank new embarkations");
        var fire = new TacticalProposal(AiAction.Attack, 3, 4, 0, ship.Key, 1, "clear beach");
        Check(board.Campaign.Score(fire).OperationPriority == 2,
            "naval shore preparation has explicit priority over launching another transport wave");
        Check(!board.Campaign.Allows(new(AiAction.Move, 2, 1, 0, passenger.Key, 9999, "sail home", Destination: 1)),
            "a committed sea passenger cannot increase its remaining distance to the beach");
        var embark = new TacticalProposal(AiAction.Move, 0, 1, 0, 4, 100, "reinforce existing convoy",
            Destination: 1, Sequence: new([new(AiAction.Move, 0, 1, 4, 1, Embarkation: true)]));
        Check(board.Campaign.Allows(embark),
            "an existing offshore passenger does not veto later coastal reinforcements");
        var reinforced = Prepare(board with { Areas = areas.Select(a => a.Id == 0
            ? a with { Units = [Unit(4), Unit(5), Unit(6), Unit(7)], StrategicValue = board.Policy.GarrisonValueThreshold }
            : a).ToArray(), GarrisonReserved = [7] });
        var mobilizationBudget = new AiBudgetState { OpeningMoney = 1000, OpeningIndustry = 1000 };
        var mobilization = TacticalMaritimeOffensive.Plan(new(reinforced, CancellationToken.None), new double[7], mobilizationBudget);
        Check(mobilization != null && reinforced.Campaign.Allows(mobilization)
            && mobilization.Sequence.Commands.Count(c => c.Embarkation && c.Source == 0) == 3
            && mobilization.Sequence.Commands.All(c => c.UnitKey != 7),
            "ongoing landing launches remaining coastal troops together while retaining the reserved guard");
        var fullEntry = Prepare(reinforced with { Areas = reinforced.Areas.Select(a => a.Id == 1
            ? a with { Owner = 0, Alliance = 1, Units = [Unit(20), Unit(21), Unit(22), Unit(23)] } : a).ToArray() });
        Check(TacticalMaritimeOffensive.Plan(new(fullEntry, CancellationToken.None), new double[7], mobilizationBudget)
            ?.Sequence.Commands.All(c => !c.Embarkation || c.Source != 0) != false,
            "continuing embarkation still respects a full sea entry instead of overfilling it");
        var bridgehead = Prepare(reinforced with { Areas = reinforced.Areas.Select(a => a.Id == 4
            ? a with { Owner = 0, Alliance = 1, Units = [], Neighbors = [3, 6] }
            : a.Id == 6 ? a with { Neighbors = [4, 5] } : a).ToArray() });
        var followup = TacticalMaritimeOffensive.Plan(new(bridgehead, CancellationToken.None), new double[7], mobilizationBudget);
        Check(!bridgehead.Maritime.Active && bridgehead.Maritime.Coasts.ContainsKey(0)
            && followup?.Sequence.Commands.Any(c => c.Embarkation && c.Source == 0) == true
            && bridgehead.Campaign.Allows(followup),
            "a captured beach touching the enemy keeps receiving safe homeland reinforcements");
        var screened = TacticalLandingScreenPlanner.Plan(new(board, CancellationToken.None), new double[7], new()).ToArray();
        Check(screened.Any(p => p.Sequence.Commands.Any(c => c.UnitKey == passenger.Key && c.Destination == 3))
            && screened.All(board.Campaign.Allows),
            "real screening candidates bring the rear passenger forward without moving the front ship away");
        var plan = TacticalPlanner.Plan(board, new(), CancellationToken.None);
        Check(plan.CampaignState.Operations.Any(o => o.Kind == AiOperationKind.Landing && o.Target == 4)
            && plan.Proposals.All(board.Campaign.Allows),
            "root v4 planner exports persistent state and filters counterproductive naval recalls");
        Check(plan.Proposals.Any(p => p.OperationPriority == 2 && (p.Target == 4
            || p.Sequence?.Commands.Any(c => c.Action == AiAction.Attack && c.Target == 4) == true)),
            "real naval shore fire participates in the v4 landing task");

        var budget = new AiBudgetState { OpeningMoney = 1000, OpeningIndustry = 1000 };
        var transport = new TacticalCard(90, 0, 0, 4, AiSpend.Enhancement, 20, 0, -1, 0, (int)CARRIER, 0,
            NO_CONSTRUCTION, NO_INSTALLATION);
        Check(board.Campaign.Demand.Need == TacticalLandingNeed.FireSupport,
            "a defended coast with assault transports but no fire support requests siege reinforcement");
        var supportDraft = transport with { Category = AiSpend.Reinforcement, Buff = -1, Recruit = supportOnly };
        Check(board.Campaign.Demand.Wants(supportDraft)
            && budget.Allows(supportDraft, board with { Money = 110 }, false),
            "the missing landing fire-support role may use funds otherwise reserved for developing the foothold");
        var needAssault = Prepare(board with { CampaignState = new(), Areas = board.Areas.Select(a => a.Id == 2
            ? a with { Units = [supportOnly] } : a).ToArray() });
        Check(needAssault.Campaign.Demand.Need == TacticalLandingNeed.Assault
            && needAssault.Campaign.Demand.Wants(supportDraft with { Recruit = passenger })
            && !needAssault.Campaign.Demand.Wants(supportDraft),
            "support alone requests new landing assault troops rather than more of the same support");
        var clearCoast = Prepare(board with { Areas = board.Areas.Select(a => a.Id == 4
            ? a with { Units = [] } : a).ToArray() });
        Check(clearCoast.Campaign.Demand.Need == TacticalLandingNeed.FootholdFunds
            && !clearCoast.Campaign.Demand.Wants(supportDraft),
            "an open coast with surviving assault troops preserves foothold funds instead of unnecessary siege purchases");
        var alternate = Prepare(board with { Areas = board.Areas.Select(a => a.Id == 3 ? a with { Neighbors = [2, 4, 6] }
            : a.Id == 6 ? a with { Units = [], Neighbors = [3, 5] } : a).ToArray(),
            LandingCosts = [new(4, 77, 88, 100, 20), new(6, 79, 89, 50, 10)] });
        Check(alternate.Campaign.Demand.Need == TacticalLandingNeed.FootholdFunds
            && alternate.Campaign.Seed.Area == 6,
            "a vacant nearby alternative shore switches the same operation from siege recruitment to affordable foothold development");
        Check(!budget.Allows(transport, board with { Money = 110 }, true)
            && budget.Allows(transport, board with { Money = 120 }, true),
            "even emergency transport purchases must leave real landing construction and recruitment seed money");
        var rearBuild = transport with { Id = 91, Category = AiSpend.Construction, Buff = -1 };
        Check(!budget.Allows(rearBuild, board with { Money = 110 }, false),
            "optional rear construction cannot consume the landing seed fund");
        var seedDraft = transport with { Id = 88, Area = 4, Category = AiSpend.Reinforcement, Buff = -1,
            Money = 100, Industry = 20 };
        Check(budget.Allows(seedDraft, board with { Money = 100, Industry = 20,
            Policy = board.Policy with { ReserveFraction = .25 } }, false),
            "the actual foothold purchase releases its reserved seed without granting extra resources");
        Check(budget.Allows(rearBuild, board with { Money = 110 }, true),
            "an immediate defence emergency may still protect the homeland using available money");
        Check(!budget.Allows(rearBuild with { Area = 4, Category = AiSpend.Strike }, board with { Money = 110 }, true),
            "an enemy strike target cannot masquerade as a homeland emergency to spend the landing seed fund");
        Check(!budget.Allows(seedDraft, board with { Money = 99, Industry = 20 }, false),
            "even the reserved foothold purchase must pay its full actual price");

        var landAreas = new[] { areas[0] with { Neighbors = [1, 2], Units = [passenger] },
            areas[4] with { Id = 1, Neighbors = [0], StrategicValue = 100 },
            areas[6] with { Id = 2, Neighbors = [0], StrategicValue = 500 } };
        var land = board with { Areas = landAreas, Maritime = null, Campaign = null, LandingCosts = [],
            CampaignState = new() { Operations = [new(AiOperationKind.Land, 0, 1, 0, 0, 1, 100)] } };
        var first = Prepare(land);
        Check(first.Campaign.State.Operations.Single().Target == 1,
            "land assault retains its objective despite a newly attractive neighboring target");
        Check(Prepare(land with { Turn = 5 }).Campaign.State.Operations.Single().Target == 2,
            "a land operation stalled for the configured number of turns is allowed to choose an alternative");
        var damage = Prepare(land with { Turn = 5, Areas = landAreas.Select(a => a.Id == 1
            ? a with { Units = [defender with { Hp = 50 }] } : a).ToArray() });
        Check(damage.Campaign.State.Operations.Single().Target == 1
            && damage.Campaign.State.Operations.Single().LastProgressTurn == 5,
            "wearing down a fortress is progress and prevents a false stalled-operation reset");
        Check(Prepare(land with { Areas = landAreas.Select(a => a.Id == 1 ? a with { Enabled = false } : a).ToArray() })
            .Campaign.State.Operations.Single().Target == 2,
            "a disabled land objective is immediately replaced");
        Check(Prepare(land with { Areas = landAreas.Select(a => a.Id == 1
            ? a with { Owner = 0, Alliance = 1, Units = [passenger] } : a).ToArray() })
            .Campaign.State.Operations.All(o => o.Target != 1),
            "a conquered land objective is completed rather than attacked again");
        var oldPlan = TacticalPlanner.Plan(land with { PersistentPlanning = false }, new(), CancellationToken.None);
        Check(oldPlan.CampaignState == null && oldPlan.Proposals.All(p => p.OperationPriority == 0),
            "v3 planning has no persistent-objective bias or v4 naval restrictions");
        Check(AiSelection.Read(XElement.Parse("<country ai-engine='tactical-v4'/>"), null, "unused.xml").PostAttackPlanning,
            "scenario XML independently selects v4 while inheriting existing v3 tactical capabilities");
        SaveChecks(first.Campaign.State, Check);
        SaveChecks(landedAssault.Campaign.State, Check);
        SaveChecks(wiped.Campaign.State, Check);
        return checks;
    }

    internal static void SaveChecks(AiCampaignState campaign, Action<bool, string> check, string engine = "tactical-v4")
    {
        var manager = g_GameManager;
        int savedAreaCount = g_Scene.areaCount;
        var saved = manager.allCountry.Select(c => (Country: c, c.Ai, c.ScenarioAi, c.AiCampaign, c.AiBudget)).ToArray();
        string path = Path.GetFullPath("tmp/v4-campaign-save.bin");
        try
        {
            // Detached campaign fixtures can have more slots than the minimal
            // live board used by this save-extension-only test.
            g_Scene.areaCount = Math.Max(savedAreaCount, campaign.Operations.SelectMany(o =>
                new[] { o.Origin, o.Target, o.ThreatArea, o.RouteBlocker }.Concat(o.ExpansionRing ?? []).Concat(o.RouteAreas ?? []))
                .DefaultIfEmpty(-1).Max() + 1);
            var country = manager.allCountry[0];
            country.Ai = new(engine, new()); country.AiCampaign = campaign;
            byte[] bytes;
            using (var file = new ecFile()) { file.Open(path, "wb"); AiPersistence.Write(file, manager); }
            using (var file = new ecFile()) { file.Open(path, "rb"); bytes = AiPersistence.Read(file); }
            country.Ai = AiSelection.Legacy; country.AiCampaign = new();
            AiPersistence.Restore(bytes, manager);
            check(country.Ai.Engine == engine && System.Text.Json.JsonSerializer.Serialize(country.AiCampaign.Operations)
                == System.Text.Json.JsonSerializer.Serialize(campaign.Operations)
                && country.AiCampaign.LandingLossTurn == campaign.LandingLossTurn,
                "campaign kind target origin timing ring and progress survive actual save extension write/read");
            var old = JsonNode.Parse(bytes);
            foreach (var entry in old["Countries"].AsArray()) entry.AsObject().Remove("Campaign");
            AiPersistence.Restore(System.Text.Encoding.UTF8.GetBytes(old.ToJsonString()), manager);
            check(country.AiCampaign.Operations.Length == 0,
                "an older AI save without campaign fields loads with empty v4 objective state");
        }
        finally
        {
            g_Scene.areaCount = savedAreaCount;
            foreach (var s in saved)
            { s.Country.Ai = s.Ai; s.Country.ScenarioAi = s.ScenarioAi; s.Country.AiCampaign = s.AiCampaign; s.Country.AiBudget = s.AiBudget; }
        }
    }
}
