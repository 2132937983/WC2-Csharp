namespace WC2.AI;

internal enum TacticalFundingUse { Spend, Save }
internal enum TacticalFundingPurpose
{
    General, LandReinforcement, NavalReinforcement, Construction, Enhancement,
    StrategicAttack, Recovery, LandingDevelopment, ReinforcementPreparation, CombatContingency
}

/// <summary>A plan's next useful tranche, not an unconditional treasury lock.
/// Every quoted package is atomic. A reducible reserve submits separately
/// validated smaller packages; resources are never scaled into half a card.</summary>
internal sealed record TacticalFundingRequest(string Plan, TacticalFundingUse Use, int Money, int Industry,
    double Value, TacticalProposal Proposal = null, TacticalFundingPurpose Purpose = TacticalFundingPurpose.General,
    string Description = null, string SharedKey = null, string RequiresGrant = null, string Condition = null,
    AiLongTermPlan Intent = null, int Area = -1, TacticalLandingCandidate Landing = null,
    TacticalBudgetPriority Priority = null, TacticalProposal RequiresProposal = null,
    int DelayTurns = 0)
{
    internal string FundingKey => SharedKey ?? Plan;
}

internal sealed record TacticalFundingGrant(TacticalFundingRequest Request, int Money, int Industry,
    string[] Beneficiaries = null)
{
    internal bool Complete => Money == Request.Money && Industry == Request.Industry;
}

/// <summary>One competition for today's real national resources. Plans submit
/// alternatives; at most one quote per funding component wins each pass.
/// A new observed board recomputes applications, including unspent savings.</summary>
internal sealed class TacticalBudgetAllocation
{
    internal TacticalFundingRequest[] Requests { get; }
    internal TacticalFundingGrant[] Grants { get; }
    internal TacticalProposal[] Proposals { get; }

    private TacticalBudgetAllocation(TacticalFundingRequest[] requests, TacticalFundingGrant[] grants,
        TacticalProposal[] proposals)
    {
        Requests = requests; Grants = grants; Proposals = proposals;
    }

    internal static TacticalFundingGrant[] Allocate(IEnumerable<TacticalFundingRequest> requests, int money, int industry)
    {
        var result = new List<TacticalFundingGrant>();
        var awarded = new HashSet<string>(StringComparer.Ordinal);
        var approved = new Dictionary<string, TacticalFundingRequest>(StringComparer.Ordinal);
        var applications = requests.Where(r => r.Money >= 0 && r.Industry >= 0
            && !string.IsNullOrWhiteSpace(r.Plan) && double.IsFinite(r.Value) && r.Value > 0
            && (r.Use != TacticalFundingUse.Save || r.Money > 0 || r.Industry > 0))
            .OrderByDescending(r => r.Value).ThenBy(r => r.Plan, StringComparer.Ordinal)
            .ThenBy(r => r.Use).ThenBy(r => r.Money + (long)r.Industry * 2).ToArray();
        var pending = applications.ToList();
        while (pending.Count > 0)
        {
            int index = pending.FindIndex(r => r.RequiresGrant == null
                || approved.TryGetValue(r.RequiresGrant, out var parent)
                    && (r.RequiresProposal == null || parent.Proposal == r.RequiresProposal));
            if (index < 0) break;
            var request = pending[index]; pending.RemoveAt(index);
            if (awarded.Contains(request.FundingKey)) continue;
            int grantedMoney = request.Money, grantedIndustry = request.Industry;
            if (grantedMoney > money || grantedIndustry > industry) continue;
            money -= grantedMoney; industry -= grantedIndustry;
            awarded.Add(request.FundingKey);
            approved[request.FundingKey] = request;
            result.Add(new(request, grantedMoney, grantedIndustry,
                applications.Where(r => r.FundingKey == request.FundingKey).Select(r => r.Plan)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()));
        }
        return result.ToArray();
    }

    internal static TacticalBudgetAllocation Resolve(TacticalSnapshot board, AiBudgetState ledger,
        TacticalProposal[] proposals, CancellationToken token)
    {
        var requests = new List<TacticalFundingRequest>();
        var priority = new TacticalPlanBudgetPriority(board, token);
        foreach (var proposal in proposals)
        {
            token.ThrowIfCancellationRequested();
            var purchases = TacticalCoverGuard.Commands(proposal).Where(c => c.Card != null).Select(c => c.Card).ToArray();
            if (purchases.Length == 0) continue;
            long money = purchases.Sum(c => (long)c.Money), industry = purchases.Sum(c => (long)c.Industry);
            if (money > int.MaxValue || industry > int.MaxValue) continue;
            var operation = board.Operational?.ForArea(proposal.Source);
            bool landForce = purchases.Any(c => c.Recruit != null && c.Deployment == null && !c.Recruit.Definition.IsNavy());
            bool navy = purchases.Any(c => c.Recruit?.Definition.IsNavy() == true);
            int healingArea = purchases.FirstOrDefault(c => c.HealingProfile is { Amount: > 0 })?.Area ?? -1;
            if (healingArea >= 0)
                operation = board.Operational?.ForArea(healingArea) ?? operation;
            bool healing = healingArea >= 0;
            bool preparedRecovery = purchases.Any(c => board.RecoveryReserve?.IsRecovery(c) == true);
            bool recovery = healing || preparedRecovery;
            bool economy = purchases.All(c => c.Category == AiSpend.Construction);
            var bridgehead = board.Campaign?.Bridgeheads.FirstOrDefault(o => o.Target == proposal.Source
                || (o.ExpansionRing ?? []).Contains(proposal.Source));
            var sea = board.Campaign?.SeaControl?.Missions.FirstOrDefault(m => m.Operation.SeaControl.Region == proposal.NavalRegion);
            var cluster = board.LandingRegion?.ClusterAt(proposal.Source);
            bool landingWork = cluster != null && !economy && (landForce && operation?.Goal != StrategicGoal.Protect
                || purchases.Any(c => c.Buff == (int)CARRIER || c.Deployment != null)
                || TacticalCoverGuard.Commands(proposal).Any(c => c.Embarkation));
            var landingCandidate = landingWork ? board.LandingRegion.Candidates.Where(c => cluster.Faces.Contains(c.Target))
                .OrderBy(c => c.EstablishmentTime).ThenByDescending(c => c.Value).FirstOrDefault() : null;
            var elimination = (board.CampaignState?.Operations ?? []).FirstOrDefault(o => o.Elimination != null
                && TacticalCoverGuard.Commands(proposal).Any(c => c.Action == AiAction.Attack
                    && o.Elimination.CriticalAreas.Contains(c.Target)));
            string owner = preparedRecovery ? RecoveryKey(board)
                : navy ? sea?.Operation.PlanKey ?? $"naval-local/{proposal.Source}"
                : economy ? $"economy/{proposal.Source}"
                : elimination != null ? elimination.PlanKey
                : bridgehead != null ? bridgehead.PlanKey
                : landingWork ? $"landing-cluster/{cluster.Sea.FirstOrDefault(-1)}"
                : operation != null ? operation.PlanKey
                : $"local/{proposal.Source}";
            AiLongTermPlan intent = preparedRecovery || economy ? operation : navy ? sea?.Operation
                : elimination ?? bridgehead ?? (landingWork ? (AiLongTermPlan)board.Campaign?.Landing : operation);
            if (!recovery && !economy && board.Organization?.Funding(proposal) is { } assigned)
            {
                owner = assigned.Key;
                intent = assigned.Intent ?? intent;
            }
            // A shared long-term plan may have several local force clusters.
            // Their paid actions must compete independently, while alternate
            // proposals from the same cluster remain mutually exclusive.
            // Funding is plan-level for every mission. Clusters are execution
            // subdivisions and must not each consume an independent national
            // budget slot for the same plan.
            // The plan remains the budget owner, while distinct same-turn
            // transport cards must compete as separate executable packages.
            // Otherwise the allocator's one-grant-per-key rule lets the first
            // infantry card suppress every later heavy-unit embarkation.
            string clusterFundingKey = landingWork && purchases.Any(c => c.Buff == (int)CARRIER)
                ? $"{owner}/transport/{proposal.UnitKey}" : null;
            var purpose = recovery ? TacticalFundingPurpose.Recovery : navy ? TacticalFundingPurpose.NavalReinforcement
                : landForce ? TacticalFundingPurpose.LandReinforcement : economy ? TacticalFundingPurpose.Construction
                : purchases.Any(c => c.Category == AiSpend.Strike) ? TacticalFundingPurpose.StrategicAttack
                : purchases.Any(c => c.Category == AiSpend.Enhancement) ? TacticalFundingPurpose.Enhancement
                : TacticalFundingPurpose.General;
            string description = healing && operation != null
                ? $"{proposal.Reason}; combat-before-supply recovery for attack plan {operation.PlanKey}"
                : proposal.Reason;
            requests.Add(priority.Apply(new(owner, TacticalFundingUse.Spend, (int)money, (int)industry, proposal.Score, proposal,
                purpose, description, SharedKey: clusterFundingKey, Intent: intent, Area: proposal.Source, Landing: landingCandidate)));
        }
        requests.AddRange(Savings(board).Select(priority.Apply));
        requests = TacticalCombatBudgetRequests.Expand(requests);
        int availableMoney = Math.Max(0, board.Money - (int)(ledger.OpeningMoney * board.Policy.EmergencyReserveFraction));
        int availableIndustry = Math.Max(0, board.Industry - (int)(ledger.OpeningIndustry * board.Policy.EmergencyReserveFraction));
        var grants = Allocate(requests, availableMoney, availableIndustry);
        if (Environment.GetEnvironmentVariable("WC2_AI_BUDGET_TRACE") == "1")
        {
            foreach (var request in requests.Where(r => r.Proposal is { } p
                && board.Areas.Any(a => a.Units.Any(u => u.Key == p.UnitKey
                    && u.Definition.name.Contains("heavytank", StringComparison.OrdinalIgnoreCase)))))
            {
                bool granted = grants.Any(g => g.Request.FundingKey == request.FundingKey
                    && g.Request.Proposal == request.Proposal);
                Globals.Log($"BUDGET TRACE country={board.Country} unit={request.Proposal.UnitKey} plan={request.Plan} key={request.FundingKey} money={request.Money} industry={request.Industry} value={request.Value:0.0} granted={granted}");
            }
        }
        // A reserve is an executable budget decision, but it must not leave
        // an otherwise legal immediate operation with no plan. If the first
        // competition approved savings and rejected one or more spend keys,
        // re-run the competition with those reserves removed. This is a full
        // re-plan of the affected proposals, rather than scaling a card or
        // silently keeping a cluster idle.
        if (grants.Any(g => g.Request.Use == TacticalFundingUse.Save))
        {
            var grantedKeys = grants.Select(g => g.Request.FundingKey).ToHashSet(StringComparer.Ordinal);
            bool blockedSpend = requests.Any(r => r.Use == TacticalFundingUse.Spend
                && !grantedKeys.Contains(r.FundingKey));
            if (blockedSpend)
            {
                var withoutSavings = requests.Where(r => r.Use != TacticalFundingUse.Save).ToArray();
                var retry = Allocate(withoutSavings, availableMoney, availableIndustry);
                // Once a reserve has blocked an immediate operation, the
                // reserve branch is no longer the selected plan. Re-plan with
                // the reserve removed even when the resulting spend count is
                // equal. Its alternatives were scored against a different
                // treasury and must be re-evaluated as a whole.
                grants = retry;
            }
        }
        // Keep the exact proposal selected by the allocator. A positional queue
        // is incorrect when several unit-specific cards share a plan because
        // an approved heavy-unit card can otherwise be consumed by an earlier
        // infantry slot. Funding and execution must match by proposal object.
        var approved = grants
            .Where(g => g.Request.Use == TacticalFundingUse.Spend && g.Request.Proposal != null)
            .Select(g => (Proposal: g.Request.Proposal, BudgetOwner: g.Request.Plan))
            .ToArray();
        var contingency = grants
            .Where(g => g.Request.Purpose == TacticalFundingPurpose.CombatContingency
                && g.Request.Proposal != null)
            .Select(g => (Proposal: g.Request.Proposal, BudgetOwner: g.Request.Plan))
            .ToArray();
        var accepted = new List<TacticalProposal>();
        bool healingGranted = grants.Any(g => g.Request.Use == TacticalFundingUse.Spend
            && g.Request.Proposal != null
            && TacticalCoverGuard.Commands(g.Request.Proposal).Any(c => c.Card?.HealingProfile != null));
        foreach (var proposal in proposals)
            if (!TacticalCoverGuard.Commands(proposal).Any(c => c.Card != null))
            {
                // Rearward wounded movement is a fallback for a denied healing
                // package. Once a healing card is actually funded this turn,
                // do not also pull the same unit out of the front.
                if (healingGranted && proposal.Reason?.StartsWith("wounded recovery retreat", StringComparison.Ordinal) == true)
                    continue;
                accepted.Add(proposal);
            }
            else
            {
                var grant = approved.FirstOrDefault(g => ReferenceEquals(g.Proposal, proposal));
                if (grant.Proposal != null)
                    accepted.Add(grant.Proposal with { BudgetOwner = grant.BudgetOwner });
                else
                {
                    var contingencyGrant = contingency.FirstOrDefault(g => ReferenceEquals(g.Proposal, proposal));
                    if (contingencyGrant.Proposal != null)
                        accepted.Add(contingencyGrant.Proposal with { BudgetOwner = contingencyGrant.BudgetOwner });
                }
            }
        return new(requests.ToArray(), grants, accepted.ToArray());
    }

    private static string RecoveryKey(TacticalSnapshot board) => $"recovery/{board.Country}/{board.RecoveryReserve.Option.Card.Id}";

    // Future-oriented plans are allowed to accumulate over several turns.
    // Requesting the whole missing quote in one turn made a useful plan look
    // like a national spending freeze. A tranche follows this country's actual
    // income and never exceeds the remaining quote.
    private static int SaveTranche(int missing, int income)
    {
        if (missing <= 0) return 0;
        // Even a rich country should not freeze a whole plan's treasury in one
        // turn. The tranche is bounded by income and by a quarter of the
        // outstanding quote, so future plans get a chance to compete again.
        return Math.Min(missing, Math.Min(Math.Max(1, income), Math.Max(100, missing / 4)));
    }

    private static IEnumerable<TacticalFundingRequest> Savings(TacticalSnapshot board)
    {
        // Recovery clusters use passive healing and have zero budget demand.
        // A supply card is evaluated only as an immediate combat-before-supply
        // proposal. It must never create a cross-turn reserve here.
        foreach (var cluster in board.LandingRegion?.Clusters ?? [])
        {
            var candidate = board.LandingRegion.Candidates.Where(c => cluster.Faces.Contains(c.Target))
                .OrderBy(c => c.EstablishmentTime).ThenByDescending(c => c.Value).FirstOrDefault();
            if (candidate == null) continue;
            var quote = TacticalLandingFundingIndex.Seed(board, candidate.Target);
            int reserveMoney = Math.Max(0, quote.Money - board.Money);
            int reserveIndustry = Math.Max(0, quote.Industry - board.Industry);
            // The treasury itself is the cross-turn reserve. Once the seed is
            // already affordable, submit the actual build/recruit package and
            // stop creating a redundant save request.
            if (reserveMoney == 0 && reserveIndustry == 0) continue;
            reserveMoney = SaveTranche(reserveMoney, board.MoneyIncome);
            reserveIndustry = SaveTranche(reserveIndustry, board.IndustryIncome);
            if (reserveMoney == 0 && reserveIndustry == 0) continue;
            yield return new($"landing-cluster/{cluster.Sea.FirstOrDefault(-1)}", TacticalFundingUse.Save,
                reserveMoney, reserveIndustry,
                TacticalPreferences.ProtectedAreaValue(board.Areas[candidate.Target], board.Policy)
                    * board.Policy.OffensivePreference / (1 + candidate.EstablishmentTime),
                Purpose: TacticalFundingPurpose.LandingDevelopment,
                Description: $"one build/recruit seed at landing area {candidate.Target}", Condition: "after establishing the land entry",
                SharedKey: $"landing-seed/{cluster.Sea.FirstOrDefault(-1)}/{candidate.Target}", DelayTurns: candidate.EstablishmentTime,
                Intent: board.Campaign?.Landing, Area: candidate.Origin, Landing: candidate);
        }
        TacticalLandFundingQuotes quotes = null;
        foreach (var operation in board.Operational?.Operations ?? [])
        {
            // A stalled siege is an immediate assault order. Its reserve is
            // produced by TacticalSiegeAssaultPlanner in this turn, so do not
            // turn the same requirement into a cross-turn Save request.
            if (operation.NeedsSiegeReinforcement) continue;
            bool understrength = operation.Goal is StrategicGoal.Capture or StrategicGoal.ExpandAdvantage
                && operation.EnemyPower > Math.Max(1, operation.OwnPower) * board.Policy.ReinforceResistanceRatio;
            if (!understrength && operation.Approach is not (StrategicApproach.Reinforce or StrategicApproach.Concentrate)) continue;
            var quote = (quotes ??= new(board, TacticalUnitStrength.EvaluatePower)).Find(operation.Members);
            if (quote == null || quote.Value.Money <= board.Money && quote.Value.Industry <= board.Industry) continue;
            int money = SaveTranche(Math.Max(0, quote.Value.Money - Math.Max(0, board.MoneyIncome)), board.MoneyIncome);
            int industry = SaveTranche(Math.Max(0, quote.Value.Industry - Math.Max(0, board.IndustryIncome)), board.IndustryIncome);
            if (money == 0 && industry == 0) continue;
            yield return new(operation.PlanKey, TacticalFundingUse.Save, money, industry,
                Math.Max(0, operation.Value) / 2,
                Purpose: TacticalFundingPurpose.ReinforcementPreparation,
                Description: $"prepare a quoted reinforcement for region {operation.Region}; complete price {quote.Value.Money}/{quote.Value.Industry}",
                Condition: understrength ? "after next-round income; one bounded replacement tranche after command losses"
                    : "after next-round income", Intent: operation, Area: operation.Anchor, DelayTurns: 1);
        }
    }
}
