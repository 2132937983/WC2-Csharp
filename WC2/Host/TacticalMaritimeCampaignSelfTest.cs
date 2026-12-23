using WC2.AI;

namespace WC2;

internal static class TacticalMaritimeCampaignSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Maritime campaign: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int attack = 4, int hp = 100, int movement = 3, bool navy = false, bool harvest = false)
        {
            var def = new ArmyDef { id = 87000 + checked((int)key), name = "joint-" + key,
                hp = hp, movement = movement, minAttack = attack, maxAttack = attack, isNavy = navy };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            def.combat.attack.range.maxRange = 1000;
            def.combat.counter.range.minRange = 1000; def.combat.counter.range.maxRange = 0;
            def.combat.movementRestoreAfterKill = harvest ? 1 : 0;
            return new(key, 0, def, hp, hp, movement, true, 0, 0, 0, 0, 0, 100, 0, 0);
        }
        var troops = Enumerable.Range(1, 4).Select(i => Unit(i) with { Slot = i - 1 }).ToArray();
        int[][] links = [[1, 3, 5], [0, 2], [1], [0, 4], [3], [0]];
        var areas = links.Select((neighbors, id) => new TacticalArea(id, id is 0 or 5 ? 0 : id is 1 or 2 ? 1 : 2,
            id is 0 or 5 ? 1 : id is 1 or 2 ? 2 : 3, true, id is 1 or 3, false, id * 100, 0,
            id == 1 ? PORT : NORMAL, NO_INSTALLATION, 3, 0, 0, neighbors,
            id == 0 ? troops : id == 5 ? troops.Select(u => u with { Key = u.Key + 4 }).ToArray() : [],
            StrategicValue: id == 0 ? 100 : 0)).ToArray();
        var cards = troops.Select(u => new TacticalCard(87100, 0, u.Slot, u.Key, AiSpend.Enhancement,
            20, 0, -1, 0, (int)CARRIER, 0, NO_CONSTRUCTION, NO_INSTALLATION)).ToArray();
        var board = template with { Country = 0, Alliance = 1, Turn = 5, PostAttackPlanning = true,
            Money = 1000, Industry = 500, MoneyIncome = 200, IndustryIncome = 30, Areas = areas, Cards = [], TransportCards = cards,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND, 200, 30), new(1, "one", 2, DEFEAT_TYPE.LAND, 100, 20),
                new(2, "two", 3, DEFEAT_TYPE.LAND, 110, 20)], Policy = template.Policy with { Workers = 1, CombatDepth = 0 } };
        var campaign = TacticalMaritimeCampaign.Assess(board, CancellationToken.None);
        Check(campaign.Active && campaign.Targets.SequenceEqual([1, 2]),
            "overseas dispatch compares coalition income against eighty percent of all reachable hostile coalitions");
        var richOpponent = board with { Countries = [board.Countries[0], board.Countries[1],
            board.Countries[2] with { MoneyIncome = 1000 }] };
        Check(!TacticalMaritimeCampaign.Assess(richOpponent, CancellationToken.None).Active,
            "a reachable rich enemy vetoes forced dispatch even when another opponent is individually weaker");
        Check(TacticalMaritimeCampaign.Assess(richOpponent with { Areas = areas.Select(a => a.Id == 3
            ? a with { Enabled = false } : a).ToArray() }, CancellationToken.None).Targets.SequenceEqual([1]),
            "a rich enemy behind a disabled sole sea corridor is unreachable and excluded from combined income");
        Check(TacticalMaritimeCampaign.Assess(richOpponent with { Areas = areas.Select(a => a.Id is 0 or 3
            ? a with { Neighbors = a.Neighbors.Where(n => !(a.Id == 0 && n == 3 || a.Id == 3 && n == 0)).ToArray() }
            : a).ToArray() }, CancellationToken.None).Targets.SequenceEqual([1]),
            "a physically disconnected rich country cannot veto operations against reachable enemy land");
        Check(!TacticalMaritimeCampaign.Assess(richOpponent with { Areas = areas.Select(a => a.Id == 3
            ? a with { Units = [Unit(88)] } : a).ToArray() }, CancellationToken.None).Active,
            "an enemy fleet blocking a sea route does not hide that reachable country's income");
        Check(TacticalMaritimeCampaign.Assess(board with { Areas = areas.Append(areas[2] with
            { Id = 6, Neighbors = [2] }).Select(a => a.Id == 2 ? a with { Neighbors = [1, 6] } : a).ToArray() },
            CancellationToken.None).Targets.SequenceEqual([1, 2]),
            "a country with multiple reachable land areas contributes its income only once");
        Check(!TacticalMaritimeCampaign.Assess(board with { Areas = areas.Select(a => a.Id == 0
            ? a with { Neighbors = [1, 2, 3, 5] } : a).ToArray() }, CancellationToken.None).Active,
            "an actual land connection keeps the normal mixed-war policy instead of declaring every enemy overseas");
        Check(!TacticalMaritimeCampaign.Assess(board with { MoneyIncome = 1, IndustryIncome = 0 }, CancellationToken.None).Active,
            "an income-disadvantaged country does not activate full overseas commitment");
        Check(!TacticalMaritimeCampaign.Assess(board with { PostAttackPlanning = false }, CancellationToken.None).Active,
            "legacy and v2 never acquire the v3 maritime mobilization policy");
        var thresholdIncome = board with { Countries = [board.Countries[0],
            board.Countries[1] with { MoneyIncome = 160, IndustryIncome = 0 },
            board.Countries[2] with { MoneyIncome = 165, IndustryIncome = 0 }] };
        Check(!TacticalMaritimeCampaign.Assess(thresholdIncome, CancellationToken.None).Active,
            "coalition income exactly eighty percent of hostile coalition income does not satisfy the strict threshold");
        Check(TacticalMaritimeCampaign.Assess(thresholdIncome with { Countries = [thresholdIncome.Countries[0],
            thresholdIncome.Countries[1], thresholdIncome.Countries[2] with { MoneyIncome = 164 }] }, CancellationToken.None)
            .Targets.SequenceEqual([1, 2]),
            "coalition income just above eighty percent of hostile coalition income activates dispatch");
        var alliedIncome = board with { MoneyIncome = 100, IndustryIncome = 0,
            Countries = board.Countries.Append(new(3, "ally", board.Alliance, DEFEAT_TYPE.LAND, 150, 0)).ToArray(),
            Areas = areas.Select(a => a.Id == 5 ? a with { Owner = 3, Alliance = board.Alliance } : a).ToArray() };
        Check(TacticalMaritimeCampaign.Assess(alliedIncome, CancellationToken.None).Active,
            "a poorer country can commit when its own surviving coalition provides enough combined income");
        Check(!TacticalMaritimeCampaign.Assess(alliedIncome with { Areas = areas }, CancellationToken.None).Active,
            "a defeated ally with no enabled territory cannot supply phantom coalition income");
        Check(!TacticalMaritimeCampaign.Assess(alliedIncome with { Areas = alliedIncome.Areas.Select(a => a.Id == 5
            ? a with { Spectator = true } : a).ToArray() }, CancellationToken.None).Active,
            "an observer ally does not contribute to the military coalition income comparison");
        Check(!TacticalMaritimeCampaign.Assess(alliedIncome with {
            Countries = alliedIncome.Countries.Select(c => c.Id == 3 ? c with { Alliance = (int)NEUTRAL } : c).ToArray(),
            Areas = alliedIncome.Areas.Select(a => a.Id == 5 ? a with { Alliance = (int)NEUTRAL } : a).ToArray()
        }, CancellationToken.None).Active,
            "neutral income is never added to our military coalition");
        var repeatedAlly = alliedIncome with { Countries = alliedIncome.Countries.Select(c => c.Id == 3
            ? c with { MoneyIncome = 100 } : c).ToArray(), Areas = alliedIncome.Areas.Append(
                alliedIncome.Areas[5] with { Id = 6, Neighbors = [] }).ToArray() };
        Check(!TacticalMaritimeCampaign.Assess(repeatedAlly, CancellationToken.None).Active,
            "an ally with several territories contributes coalition income only once");
        var richEnemyAlly = richOpponent with {
            Countries = richOpponent.Countries.Select(c => c.Id == 2 ? c with { Alliance = 2 } : c).ToArray(),
            Areas = areas.Select(a => a.Id == 3 ? a with { Enabled = false, Alliance = 2 }
                : a.Id == 4 ? a with { Alliance = 2 } : a).ToArray()
        };
        Check(!TacticalMaritimeCampaign.Assess(richEnemyAlly, CancellationToken.None).Active,
            "a reachable enemy's surviving rich ally counts as part of its coalition even on a disconnected island");
        Check(TacticalMaritimeCampaign.Assess(board with { Policy = board.Policy with { MaritimeIncomeRatio = .5 } },
            CancellationToken.None).Active,
            "the coalition income multiplier remains configurable instead of hardcoding eighty percent");
        Check(!TacticalMaritimeCampaign.Assess(board with { Areas = areas.Select(a => a.Owner != 0
            ? a with { Sea = true } : a).ToArray() }, CancellationToken.None).Active,
            "enemy sea ownership alone never creates a land invasion objective");
        Check(TacticalMaritimeCampaign.Assess(board with { Areas = areas.Select(a => a.Id == 1
            ? a with { Units = [Unit(89)] } : a).ToArray() }, CancellationToken.None).Active,
            "an adjacent occupied hostile sea tile is not mistaken for a land-connected enemy objective");
        board = board with { Maritime = campaign };
        long[] guards = TacticalGarrison.RegionalReserves(board, CancellationToken.None);
        Check(guards.Length == 1 && TacticalGarrison.RegionalReserves(board with { Maritime = null }, CancellationToken.None).Length == 2,
            "an income-backed sea campaign releases quiet percentage reserves while preserving the mandatory city guard");
        board = board with { GarrisonReserved = guards };
        var budget = new AiBudgetState { Turn = 5, OpeningMoney = 1000, OpeningIndustry = 500 };
        var mobilize = TacticalMaritimeOffensive.Plan(new(board, CancellationToken.None), new double[6], budget);
        Check(mobilize?.Sequence.Commands.Count(c => c.Action == AiAction.Move) == 3
            && mobilize.Sequence.Commands.All(c => c.UnitKey != guards[0])
            && mobilize.Sequence.Commands.Where(c => c.Card != null).Sum(c => c.Card.Money) == 60,
            "all three available coastal units are submitted together with exact transport costs and the last guard retained");
        Check(TacticalMaritimeOffensive.Plan(new(board with { Money = 30, Industry = 0 }, CancellationToken.None),
            new double[6], budget)?.Sequence.Commands.Count(c => c.Action == AiAction.Move) == 1,
            "mass embarkation uses one projected treasury and cannot buy several transports with the same money");
        Check(mobilize.MaritimePriority,
            "eligible overseas mobilization carries explicit scheduling priority rather than only a score bonus");
        Check(TacticalMaritimeOffensive.Plan(new(board, CancellationToken.None),
            Enumerable.Repeat(10000d, areas.Length).ToArray(), budget)?.MaritimePriority == true,
            "forced overseas dispatch is not vetoed by the optional transport mission exposure cutoff");
        Check(TacticalMaritimeOffensive.Plan(new(board with { Money = 0, Industry = 0 }, CancellationToken.None),
            new double[6], budget) == null,
            "forced dispatch cannot create a free transport when the treasury cannot pay");
        Check(TacticalMaritimeOffensive.Plan(new(board with { Areas = areas.Select(a => a.Sea
            ? a with { Enabled = false } : a).ToArray() }, CancellationToken.None), new double[6], budget) == null,
            "forced dispatch never crosses a disabled sea corridor");
        var valuableTarget = board with { Areas = areas.Select(a => a.Id == 2
            ? a with { Units = [Unit(90, attack: 30, hp: 2000)] } : a).ToArray(),
            Cards = [new(87900, 2, 0, -1, AiSpend.Strike, 0, 0, -1, 0, -1, 0,
                NO_CONSTRUCTION, NO_INSTALLATION, Strike: new(3, 0, 0))] };
        var forcedPlan = TacticalPlanner.Plan(valuableTarget, budget, CancellationToken.None);
        Check(forcedPlan.Proposals.Any(p => p.Card?.Id == 87900 && p.Score > mobilize.Score)
            && forcedPlan.Proposals.First().MaritimePriority
            && forcedPlan.Proposals.First().Sequence.Commands.Any(c => c.Embarkation),
            "actual planner dispatches the coastal wave before a higher-scoring optional strike can consume its budget");
        var gradient = TacticalReinforcement.Build(board, new double[6], CancellationToken.None);
        Check(gradient[0] > gradient[5] && gradient[5] > 0,
            "rear reserves receive a land-only assembly gradient toward a coast connected to a selected overseas enemy");
        var established = board with { Areas = areas.Append(areas[2] with { Id = 6, Neighbors = [2], Units = [Unit(49)] })
            .Select(a => a.Id == 2 ? a with { Owner = 0, Alliance = 1, Neighbors = [1, 6] } : a).ToArray() };
        var sustained = TacticalMaritimeCampaign.Assess(established, CancellationToken.None);
        Check(!sustained.Active && sustained.Coasts.ContainsKey(0),
            "after the beachhead opens a land front, the quiet homeland still assembles convoys for follow-up support");
        var occupiedShore = board with { Areas = areas.Select(a => a.Id == 1 ? a with { Type = NORMAL }
            : a.Id is 2 or 4 ? a with { Units = [Unit(40 + a.Id)] } : a).ToArray() };
        Check(TacticalMaritimeOffensive.Plan(new(occupiedShore, CancellationToken.None), new double[6], budget) != null,
            "occupied enemy shores still permit a legal offshore staging wave instead of waiting for an undefended landing");
        var atShore = board with { Areas = areas.Select(a => a.Id == 0 ? a with { Units = [troops[0]] }
            : a.Id == 1 ? a with { Owner = 0, Alliance = 1, Units = troops.Skip(1).Select(u => u with
                { Cards = 1 << (int)CARRIER }).ToArray() } : a).ToArray() };
        Check(TacticalMaritimeOffensive.Plan(new(atShore, CancellationToken.None), new double[6], budget)
            ?.Sequence.Commands.Count(c => c.Action == AiAction.Move && c.Destination == 2) == 3,
            "a staged transport group takes an available immediate landing before searching for more distant sea objectives");
        var blockedShore = atShore with { Areas = atShore.Areas.Select(a => a.Id == 2
            ? a with { Units = [Unit(48)] } : a).ToArray() };
        Check(new TacticalSeaRoutes(new(blockedShore, CancellationToken.None), new double[6])
            .Find(blockedShore.Areas[1], blockedShore.Areas[1].Units[0]) == null,
            "an occupied enemy shore does not make staged transports falsely conclude the war is over and return home");

        var economy = board with { Maritime = null, Areas = Enumerable.Range(0, 3)
            .Select(id => areas[5] with { Id = id, Neighbors = [], Units = [] }).ToArray() };
        TacticalCard Build(int id, int area) => new(id, area, 0, -1, AiSpend.Construction,
            40, 10, -1, 0, -1, 0, CITY, NO_INSTALLATION, EconomicGain: 10, TaxGain: 10);
        var scores = new Dictionary<TacticalCard, double> { [Build(87200, 0)] = 90,
            [Build(87201, 1)] = 80, [Build(87202, 2)] = 70, [Build(87203, 0)] = 85 };
        var construction = TacticalEconomy.Batch(economy, budget, scores);
        Check(construction?.Sequence.Commands.Count == 3 && construction.Score == 90
            && construction.Sequence.Commands.Select(c => c.Target).Distinct().Count() == 3,
            "rear economic builds share one batch and one purchase per site without summing scores to outbid combat");
        var exhausted = budget.Copy(); exhausted.MoneySpent[(int)AiSpend.Construction] = 190;
        Check(TacticalEconomy.Batch(economy, exhausted, scores) == null,
            "repeated planning cannot exceed the turn's rear construction allotment");
        Check(TacticalEconomy.Batch(economy with { Maritime = campaign }, budget, scores)?.Sequence.Commands.Count == 2,
            "income-backed overseas operations reduce the rear construction share before spending on endless upgrades");

        var ship = Unit(50, 8, movement: 1, navy: true);
        ship.Definition.combat.attack.range.maxRange = 2000;
        ship.Definition.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        var finisher = Unit(51, 6, movement: 1, harvest: true);
        var defender = Unit(52, 1) with { Hp = 70, Value = 500 };
        var screen = Unit(53, 1, hp: 400);
        int[][] fireLinks = [[2], [3], [0, 3, 4], [1, 2], [2]];
        var fireAreas = fireLinks.Select((neighbors, id) => new TacticalArea(id, id == 2 ? 1 : 0,
            id == 2 ? 2 : 1, true, id is 1 or 3 or 4, false, id * 100, 0,
            NORMAL, NO_INSTALLATION, 3, 0, 0, neighbors,
            id == 0 ? [finisher] : id == 1 ? [ship] : id == 2 ? [defender] : id == 4 ? [screen] : [])).ToArray();
        var fight = board with { Maritime = null, Areas = fireAreas, TransportCards = [], GarrisonReserved = [],
            Policy = board.Policy with { CombatDepth = 3, CombatUnits = 12, CombatBranches = 8, ExtinctionBonus = 0 } };
        TacticalProposal Fire(TacticalSnapshot s) => TacticalCombatPlanner.Plan(s, [0], new double[s.Areas.Length], new(),
            65536, CancellationToken.None).FirstOrDefault();
        var joint = Fire(fight);
        Check(joint?.Sequence.Commands.Any(c => c.UnitKey == ship.Key && c.Action == AiAction.Attack) == true
            && joint.Sequence.Commands.Any(c => c.UnitKey == finisher.Key && c.Action == AiAction.Attack),
            "a ranged ship outside the original scheduling neighborhood joins the land harvester's same-target fire sequence");
        var amphibious = fight with { Areas = fireAreas.Select(a => a.Id == 0 ? a with { Sea = true,
            Units = [finisher with { Cards = 1 << (int)CARRIER }] } : a).ToArray() };
        var shorePlan = Fire(amphibious);
        Check(shorePlan?.Sequence.Commands.Any(c => c.UnitKey == ship.Key && c.Action == AiAction.Attack) == true
            && shorePlan.Sequence.Commands.Any(c => c.UnitKey == finisher.Key && c.Action == AiAction.Attack)
            && shorePlan.Sequence.Commands.Any(c => c.UnitKey == screen.Key && c.Action == AiAction.Move && c.Destination == 2),
            "naval preparation and transported ground fire clear an occupied shore before an actual high-HP landing command");
        var shortShip = TacticalDefinitions.Copy(ship.Definition); shortShip.combat.attack.range.maxRange = 1000;
        Check(Fire(amphibious with { Areas = amphibious.Areas.Select(a => a.Id == 1
            ? a with { Units = [ship with { Definition = shortShip }] } : a).ToArray() })?.Sequence.Commands
            .All(c => c.UnitKey != ship.Key || c.Action != AiAction.Attack) == true,
            "a ship cannot join fire merely by moving to sea when that move consumes all of its AP");
        var beachhead = amphibious with { Areas = amphibious.Areas.Concat([fireAreas[2] with { Id = 5, Neighbors = [2] }])
            .Select(a => a.Id == 2 ? a with { Owner = 0, Alliance = 1, Units = [screen], Neighbors = [0, 3, 4, 5] }
                : a.Id == 4 ? a with { Units = [] } : a.Id == 0 ? a with { Units = [finisher with { Movement = 3 }] } : a).ToArray() };
        Check(new TacticalSeaRoutes(new(beachhead, CancellationToken.None), new double[6])
            .FindBridgehead(beachhead.Areas[0], beachhead.Areas[0].Units[0])?.Landing == 2,
            "follow-up passengers can reinforce the friendly beachhead still facing hostile land instead of sailing away");
        return checks;
    }
}
