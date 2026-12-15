namespace WC2.AI;

internal static partial class TacticalPreferences
{
    internal static double SpendShare(AiSpend category, AiPolicy policy) => category switch
    {
        AiSpend.Reinforcement => policy.ReinforcementShare,
        AiSpend.Construction => policy.ConstructionShare,
        AiSpend.Enhancement => policy.EnhancementShare,
        AiSpend.Fortification => policy.FortificationShare,
        _ => policy.StrikeShare
    };

    internal static double BudgetPressure(TacticalCard card, AiPolicy policy, int openingMoney,
        int openingIndustry, double moneySpent, double industrySpent)
    {
        double share = SpendShare(card.Category, policy);
        return 1 + moneySpent / Math.Max(1, openingMoney * share)
            + industrySpent / Math.Max(1, openingIndustry * share);
    }

    internal static double EconomicIncome(ScarceResource scarcity, double tax, double industry, bool preferred) =>
        preferred ? scarcity switch
        {
            ScarceResource.Money => tax,
            ScarceResource.Industry => industry * 2,
            _ => tax + industry * 2
        } : tax + industry * 2;

    internal static double RearConstructionValue(double income, double localHp, double cost, double pressure) =>
        30 + Math.Min(120, income * 8) - localHp * .02 - cost * pressure;

    internal static double FrontlineEconomicBonus(ScarceResource scarcity, double tax, double industry) => scarcity switch
    {
        ScarceResource.Money => Math.Min(8, tax * 2),
        ScarceResource.Industry => Math.Min(8, industry * 4),
        _ => 0
    };

    internal static ScarceResource ResourceScarcity(int moneyIncome, int industryIncome, TacticalResourceDemand demand)
    {
        double money = demand.Money > 0 ? moneyIncome / demand.Money : double.PositiveInfinity;
        double industry = demand.Industry > 0 ? industryIncome / demand.Industry : double.PositiveInfinity;
        return money < industry * .85 ? ScarceResource.Money
            : industry < money * .85 ? ScarceResource.Industry : ScarceResource.Balanced;
    }

    internal static double ConstructionBudgetFactor(bool overseas) => overseas ? .5 : 1;

    internal static double EconomicBatchValue(double score, bool overseas) => score * (overseas ? .35 : 1);

}
