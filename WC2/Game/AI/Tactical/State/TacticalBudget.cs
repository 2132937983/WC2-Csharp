namespace WC2.AI;

/// <summary>One country's turn budget. Shares are soft spending targets; affordability
/// and the national reserve are hard constraints. No money is created or spent here.</summary>
public sealed class AiBudgetState
{
    public int Turn { get; set; } = -1;
    public int OpeningMoney { get; set; }
    public int OpeningIndustry { get; set; }
    public double[] MoneySpent { get; set; } = new double[5];
    public double[] IndustrySpent { get; set; } = new double[5];
    public Dictionary<int, int> Strikes { get; set; } = new();

    internal void Begin(int turn, CCountry country)
    {
        if (Turn == turn) return;
        Turn = turn; OpeningMoney = country.money; OpeningIndustry = country.industry;
        MoneySpent = new double[5]; IndustrySpent = new double[5]; Strikes.Clear();
    }

    internal AiBudgetState Copy() => new()
    {
        Turn = Turn, OpeningMoney = OpeningMoney, OpeningIndustry = OpeningIndustry,
        MoneySpent = MoneySpent.ToArray(), IndustrySpent = IndustrySpent.ToArray(), Strikes = new(Strikes)
    };

    internal bool Allows(TacticalCard card, TacticalSnapshot snapshot, bool emergency) =>
        TacticalBudgetConstraints.Allows(card, snapshot, this, emergency);

    internal double Pressure(TacticalCard card, AiPolicy policy) =>
        TacticalPreferences.BudgetPressure(card, policy, OpeningMoney, OpeningIndustry,
            MoneySpent[(int)card.Category], IndustrySpent[(int)card.Category]);
}
