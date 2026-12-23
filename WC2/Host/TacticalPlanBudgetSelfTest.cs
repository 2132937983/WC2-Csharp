using WC2.AI;

namespace WC2;

internal static class TacticalPlanBudgetSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Plan budgets: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var defence = new TacticalFundingRequest("defence", TacticalFundingUse.Spend, 70, 20, 200);
        var saving = new TacticalFundingRequest("recovery", TacticalFundingUse.Save, 80, 40, 20,
            Purpose: TacticalFundingPurpose.Recovery, Description: "one next-round recovery", SharedKey: "recovery-use/0/1/2");
        var grants = TacticalBudgetAllocation.Allocate([saving, defence], 100, 40);
        Check(grants[0].Request == defence && grants[0].Complete,
            "higher-value immediate defence competes with and precedes a lower-value saving request");
        Check(grants.All(g => g.Request != saving),
            "recovery is rejected in full when only a fraction of its complete reservation fits");
        Check(TacticalBudgetAllocation.Allocate([saving, defence], 70, 20).All(g => g.Request != saving),
            "an unimportant saving request can receive no allocation instead of locking the treasury");
        var importantSaving = saving with { Value = 400 };
        Check(TacticalBudgetAllocation.Allocate([defence, importantSaving], 100, 40)
            .Single().Request == importantSaving,
            "a sufficiently valuable future recovery can beat a current purchase without spending any money");
        var expensive = defence with { Money = 200, Value = 500 };
        Check(TacticalBudgetAllocation.Allocate([expensive, defence], 100, 40).Single().Request == defence,
            "an unaffordable atomic package does not hide a cheaper executable alternative for the same plan");
        Check(TacticalBudgetAllocation.Allocate([defence, defence with { Money = 10 }], 100, 40).Length == 1,
            "alternative next steps of one plan do not receive duplicate grants");
        Check(TacticalBudgetAllocation.Allocate([defence with { Use = TacticalFundingUse.Save,
            Money = 0, Industry = 0, Value = 1000 }, defence], 100, 40).Single().Request == defence,
            "future income covering an entire future package creates no zero-resource reservation that could block current spending");
        Check(TacticalBudgetAllocation.Allocate([saving, defence], 100, 40)
            .Select(g => (g.Request, g.Money, g.Industry, string.Join(',', g.Beneficiaries)))
            .SequenceEqual(TacticalBudgetAllocation.Allocate([defence, saving], 100, 40)
                .Select(g => (g.Request, g.Money, g.Industry, string.Join(',', g.Beneficiaries)))),
            "allocation is independent of planner submission order");
        Check(grants.Sum(g => g.Money) <= 100 && grants.Sum(g => g.Industry) <= 40,
            "spending and savings share one ledger and cannot each claim the same resources");
        var shared = TacticalBudgetAllocation.Allocate([saving with { Plan = "front-a" },
            saving with { Plan = "front-b" }, saving with { Plan = "front-c" }], 100, 50);
        Check(shared.Length == 1 && shared[0].Money == 80 && shared[0].Industry == 40
            && shared[0].Beneficiaries.SequenceEqual(["front-a", "front-b", "front-c"]),
            "several plans requesting one shared recovery reserve exactly once for all beneficiaries");
        Check(TacticalBudgetAllocation.Allocate([saving with { Plan = "front-a" },
            saving with { Plan = "front-b" }], 79, 40).Length == 0,
            "denying a shared recovery denies every requesting plan rather than leaving fractional duplicate reserves");
        var contingency = new TacticalFundingRequest("defence", TacticalFundingUse.Save, 60, 30, 50,
            Purpose: TacticalFundingPurpose.CombatContingency, Description: "two fallback attacks",
            SharedKey: "defence/contingency", RequiresGrant: "defence", Condition: "after observing first attack damage");
        var smallerContingency = contingency with { Money = 30, Industry = 15, Value = 25, Description = "one fallback attack" };
        var reduced = TacticalBudgetAllocation.Allocate([contingency, smallerContingency, defence], 100, 40);
        Check(reduced.Any(g => g.Request == defence) && reduced.Any(g => g.Request == smallerContingency)
            && reduced.All(g => g.Complete),
            "an emergency reserve may select a validated smaller fallback package without reducing the immediate plan");
        Check(TacticalBudgetAllocation.Allocate([contingency, smallerContingency], 100, 40).Length == 0,
            "a conditional fallback is never funded when its immediate parent plan was not approved");
        Check(TacticalBudgetAllocation.Allocate([contingency, defence], 100, 40).Single().Request == defence,
            "without a validated smaller fallback the allocator cuts the contingency, not the immediate action package");
        var neutralFacts = new TacticalBudgetPriority(.2, 0, 0, .2, 1);
        double Weight(TacticalBudgetPriority facts) => TacticalPlanBudgetPriority.Evaluate(template.Policy, facts).Multiplier;
        Check(Weight(neutralFacts with { Pressure = .8 }) > Weight(neutralFacts),
            "common plan funding priority responds to regional pressure independently of the plan kind");
        Check(Weight(neutralFacts with { Momentum = 1 }) > Weight(neutralFacts),
            "recent progress increases the funding value of a continuing useful plan");
        Check(Weight(neutralFacts with { Stagnation = 1 }) > Weight(neutralFacts)
            && Weight(neutralFacts with { Stagnation = 1, Feasibility = 0 }) == Weight(neutralFacts),
            "a feasible stalled front may request reinforcement but an infeasible stall cannot acquire an automatic sunk-cost bonus");
        Check(Weight(neutralFacts with { Difficulty = .9 }) < Weight(neutralFacts),
            "additional resistance or travel difficulty reduces priority through the same configurable rule for every plan");
        var independent = new AiPolicy { BudgetPressureWeight = 0, BudgetProgressWeight = 0,
            BudgetStallWeight = 0, BudgetDifficultyWeight = 0 };
        Check(TacticalPlanBudgetPriority.Evaluate(independent, new(1, 1, 1, 1, 1)).Multiplier == 1,
            "all common funding priority preferences can be disabled without creating a privileged defensive plan category");
        var build = new TacticalCard(991001, 0, 0, -1, AiSpend.Construction, 20, 5,
            -1, 0, -1, 0, CITY, NO_INSTALLATION);
        var board = template with { AdaptivePlanning = true, CompetingBudgets = true,
            Money = 100, Industry = 50, Policy = template.Policy with { ReserveFraction = 0, EmergencyReserveFraction = 0 },
            MaritimeFunding = new(100, 50, true), Operational = null, Campaign = null, RecoveryReserve = null,
            LandingRegion = null };
        var ship = new ArmyDef { id = 991002, hp = 100, movement = 3, isNavy = true };
        var unit = new TacticalUnit(991002, 0, ship, 100, 100, 3, true, 0, 0, 0, 0, 0, 100, 0, 0);
        var naval = build with { Id = 991002, Category = AiSpend.Reinforcement, Recruit = unit };
        Check(new AiBudgetState().Allows(naval, board, true)
            && !new AiBudgetState().Allows(naval, board with { CompetingBudgets = false }, true),
            "common planning collects an affordable naval application before competing land reserves are granted");
        Check(!new AiBudgetState().Allows(naval with { Money = 101 }, board, true),
            "application mode never bypasses real affordability");
        var low = new TacticalProposal(AiAction.Card, 0, 0, -1, -1, 10, "optional navy", naval, OperationPriority: 99);
        var high = new TacticalProposal(AiAction.Card, 0, 0, -1, -1, 100, "useful construction", build);
        var free = new TacticalProposal(AiAction.Hold, 0, 0, 0, 1, 1, "free work");
        var allocation = TacticalBudgetAllocation.Resolve(board, new(), [low, free, high], CancellationToken.None);
        Check(allocation.Proposals.First().Reason == high.Reason
            && allocation.Proposals.First().BudgetOwner == "economy/0",
            "a legacy purchase priority cannot override the common budget award order");
        Check(allocation.Proposals.Contains(free) && board.Money == 100 && board.Industry == 50,
            "budget arbitration leaves free work available and does not debit the actual treasury");
        var poor = TacticalBudgetAllocation.Resolve(board with { Money = 20, Industry = 5 }, new(), [low, high], CancellationToken.None);
        Check(poor.Proposals.Length == 1 && poor.Proposals[0].Reason == high.Reason,
            "only approved atomic packages reach execution when two plans compete for one affordable tranche");
        Check(allocation.Requests.All(r => r.Priority != null && r.Description != null)
            && allocation.Requests.Single(r => r.Proposal == low).Priority == allocation.Requests.Single(r => r.Proposal == high).Priority,
            "naval and construction requests in the same local situation receive the same common priority facts");
        var regional = new TacticalStrategicOperation(0, 0, 0, StrategicGoal.Protect, StrategicApproach.Hold,
            0, 0, 100, 150, 60, 100, [0], [0], [0], "same situation", LastProgressTurn: 0);
        var context = new TacticalPlanBudgetPriority(board, CancellationToken.None);
        var defending = context.Apply(new("defending", TacticalFundingUse.Spend, 20, 5, 100, high,
            Intent: regional, Area: 0));
        var attacking = context.Apply(new("attacking", TacticalFundingUse.Spend, 20, 5, 100, high,
            Intent: regional with { Goal = StrategicGoal.Capture, Approach = StrategicApproach.Advance }, Area: 0));
        Check(defending.Priority == attacking.Priority && defending.Value == attacking.Value,
            "defence and attack labels do not change budget priority when pressure progress and difficulty are identical");
        var laterContext = new TacticalPlanBudgetPriority(board with { Turn = 10 }, CancellationToken.None);
        var suspended = laterContext.Apply(defending with { Value = 100,
            Intent = regional with { Activity = AiPlanActivity.Suspended, SuspendedSinceTurn = 1 } });
        var running = laterContext.Apply(attacking with { Value = 100 });
        Check(suspended.Priority.Stagnation < running.Priority.Stagnation && suspended.Priority.Momentum == 0,
            "suspended turns cannot manufacture stall urgency or recent-progress funding bonuses");
        var dependent = contingency with { RequiresProposal = high };
        var wrongParent = defence with { Proposal = low };
        Check(TacticalBudgetAllocation.Allocate([dependent, wrongParent], 1000, 1000)
            .All(g => g.Request != dependent),
            "a conditional budget cannot attach to an unrelated winning action just because it shares the same regional plan key");
        return checks;
    }
}
