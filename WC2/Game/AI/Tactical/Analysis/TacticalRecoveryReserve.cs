namespace WC2.AI;

/// <summary>Recomputed recovery commitment, not a persisted order to wait.
/// Any priced HP-restoration capability can contribute, regardless of card ID.</summary>
internal sealed class TacticalRecoveryReserve
{
    private readonly TacticalSnapshot observed;
    internal TacticalRecoveryOption Option { get; }
    internal int Money { get; }
    internal int Industry { get; }
    internal int Horizon { get; }
    internal double Benefit { get; }
    internal string Signature => Option == null ? "none" : $"{Option.Card.Id}/{Option.Card.Area}/{Option.ReadyIn}/{Horizon}/{Money}/{Industry}/{Benefit:R}";

    private TacticalRecoveryReserve(TacticalSnapshot board, TacticalRecoveryOption option, int horizon, double benefit)
    {
        observed = board; Option = option; Horizon = horizon; Benefit = benefit;
        if (option == null) return;
        Money = Math.Max(0, option.Card.Money - horizon * Math.Max(0, board.MoneyIncome));
        Industry = Math.Max(0, option.Card.Industry - horizon * Math.Max(0, board.IndustryIncome));
    }

    internal static double RestoredValue(TacticalUnit unit, TacticalHealingProfile profile, int passiveRecovery = 0)
    {
        var before = unit with { Hp = Math.Min(unit.MaxHp, unit.Hp + Math.Max(0, passiveRecovery)) };
        var after = profile.Apply(before);
        if (after.Hp <= before.Hp) return 0;
        var oldStrength = TacticalUnitStrength.Evaluate(before);
        var newStrength = TacticalUnitStrength.Evaluate(after);
        return (after.Hp - before.Hp) * unit.Value / Math.Max(1, unit.MaxHp)
            + Math.Max(0,newStrength.Output - oldStrength.Output) * 2
            + Math.Max(0,newStrength.Durability - oldStrength.Durability) * .1;
    }

    internal static TacticalRecoveryReserve Resolve(TacticalSnapshot board, CancellationToken token = default)
    {
        if (!board.AdaptivePlanning || board.Policy.RecoveryPreparationWeight <= 0 || board.RecoveryOptions?.Length is not > 0) return null;
        if (board.RecoveryReserve is { } saved && saved.Matches(board)) return saved;
        var rules = new TacticalRules(board, token, board.Policy.HealingGatherPlanningNodes);
        TacticalRecoveryReserve best = null;
        foreach (var option in board.RecoveryOptions)
        {
            if (!rules.TryWork()) break;
            var card = option.Card;
            if (option.ReadyIn < 0 || option.ReadyIn > board.Policy.RecoveryPreparationRounds
                || card.HealingProfile is not { Amount: > 0 } profile) continue;
            var area = rules.ReadArea(card.Area);
            if (!area.Enabled || area.Busy || area.Owner != board.Country) continue;
            int horizon = option.ReadyIn;
            if (horizon == 0 && (board.Money < card.Money || board.Industry < card.Industry)) horizon = 1;
            double benefit = area.Units.Where(u => u.Hp > 0 && (profile.All || u.Key == card.UnitKey))
                .Sum(u => RestoredValue(u,profile,horizon * (area.Recovery + u.Recovery)));
            double price = card.Money + card.Industry * 2d;
            if (benefit < Math.Max(1,price) * board.Policy.RecoveryPreparationValueRatio) continue;
            bool useful = rules.Distances(area.Id,2,coastalRings:true).Any(p => rules.Hostile(rules.ReadArea(p.Id))
                && rules.ReadArea(p.Id).Units.Length > 0);
            if (!useful || rules.Exhausted) continue;
            // Do not immobilize the treasury for an unreachable recovery date.
            if (board.Money + (long)board.MoneyIncome * horizon < card.Money
                || board.Industry + (long)board.IndustryIncome * horizon < card.Industry) continue;
            var candidate = new TacticalRecoveryReserve(board,option,horizon,benefit);
            if (best == null || benefit / (1 + horizon) > best.Benefit / (1 + best.Horizon)) best = candidate;
        }
        return best ?? new TacticalRecoveryReserve(board,null,0,0);
    }

    private bool Matches(TacticalSnapshot board) => observed.Turn == board.Turn && observed.Country == board.Country
        && observed.Policy == board.Policy && observed.Money == board.Money && observed.Industry == board.Industry
        && observed.MoneyIncome == board.MoneyIncome && observed.IndustryIncome == board.IndustryIncome
        && ReferenceEquals(observed.Areas,board.Areas) && ReferenceEquals(observed.RecoveryOptions,board.RecoveryOptions);

    internal bool IsRecovery(TacticalCard card) => Option != null && card.Id == Option.Card.Id && card.Area == Option.Card.Area;

    internal bool Allows(TacticalCard card, TacticalSnapshot board) => Option == null || IsRecovery(card)
        || board.Money - (long)card.Money + card.TaxGain * Horizon >= Money
            && board.Industry - (long)card.Industry + card.IndustryGain * Horizon >= Industry;

    internal TacticalProposal Influence(TacticalSnapshot board, TacticalProposal proposal)
    {
        if (board.CompetingBudgets) return proposal;
        if (Benefit <= 0) return proposal;
        var purchases = TacticalCoverGuard.Commands(proposal).Where(c => c.Card != null).Select(c => c.Card).ToArray();
        if (purchases.Length == 0 || purchases.Any(IsRecovery)) return proposal;
        double money = board.Money - purchases.Sum(c => c.Money - c.TaxGain * Horizon);
        double industry = board.Industry - purchases.Sum(c => c.Industry - c.IndustryGain * Horizon);
        double fraction = Math.Max(Money <= 0 ? 0 : Math.Clamp((Money - money) / Money,0,1),
            Industry <= 0 ? 0 : Math.Clamp((Industry - industry) / Industry,0,1));
        return proposal with { Score = proposal.Score - Benefit * fraction * board.Policy.RecoveryPreparationWeight };
    }

    internal double AtRiskValue(TacticalUnit unit)
    {
        if (Option == null) return 0;
        var profile = Option.Card.HealingProfile;
        if (!observed.Areas[Option.Card.Area].Units.Any(u => u.Key == unit.Key)
            || !profile.All && Option.Card.UnitKey != unit.Key) return 0;
        return RestoredValue(unit,profile,Horizon * (observed.Areas[Option.Card.Area].Recovery + unit.Recovery)) / (1 + Horizon);
    }
}
