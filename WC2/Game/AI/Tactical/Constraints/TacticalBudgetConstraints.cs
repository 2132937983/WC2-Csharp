namespace WC2.AI;

/// <summary>AI spending commitments: real affordability plus policy reserves,
/// landing seed funds and strike limits. This query never spends resources.</summary>
internal static class TacticalBudgetConstraints
{
    internal static bool Allows(TacticalCard card, TacticalSnapshot snapshot, AiBudgetState ledger, bool emergency)
    {
        if (TacticalPreferences.SpendShare(card.Category, snapshot.Policy) <= 0)
            return false;
        // During common planning these are applications, not granted reserves.
        // Real affordability and card limits still apply. One arbiter decides
        // which plans may spend or retain funds after all applications exist.
        if (snapshot.CompetingBudgets)
        {
            // Unified planning has already collected all immediate spend and
            // explicit Save requests into one national competition. A second
            // per-card reserve floor silently filtered valid plans before the
            // allocator could compare them, producing idle fronts with cash.
            return card.Money <= snapshot.Money
                && card.Industry <= snapshot.Industry
                && (card.Category != AiSpend.Strike || ledger.Strikes.GetValueOrDefault(card.Area) < snapshot.Policy.AirStrikesPerTarget);
        }
        if (!emergency && TacticalRecoveryReserve.Resolve(snapshot)?.Allows(card,snapshot) == false) return false;
        double reserve = emergency ? snapshot.Policy.EmergencyReserveFraction : snapshot.Policy.ReserveFraction;
        var seed = snapshot.Campaign?.Seed;
        if (snapshot.Campaign?.IsSeedPurchase(card) == true)
            reserve = 0;
        // National/allied income does not pay this country's bills. Preserve
        // actual seed money against more transports and optional rear purchases;
        // immediate defence emergencies may still spend it.
        bool homelandEmergency = emergency && card.Area >= 0 && card.Area < snapshot.Areas.Length
            && snapshot.Areas[card.Area].Owner == snapshot.Country && card.Buff != (int)CARRIER;
        bool preparation = snapshot.Campaign?.Demand?.Wants(card) == true;
        bool protectSeed = seed != null && !snapshot.Campaign.IsSeedPurchase(card) && !homelandEmergency && !preparation;
        var funding = snapshot.MaritimeFunding;
        bool maritime = card.Recruit?.Definition.IsNavy() == true || card.Buff == (int)CARRIER || card.Deployment != null;
        if (maritime && funding is { LandUrgent: true }
            && (snapshot.Money - card.Money < funding.Money || snapshot.Industry - card.Industry < funding.Industry))
            return false;
        if (card.Buff == (int)CARRIER && snapshot.AdaptivePlanning
            && !(funding ?? new(0, 0, false)).CanPrepare(snapshot, card.Money, card.Industry,
                snapshot.Campaign?.LandingGoal ?? -1))
            return false;
        if (snapshot.Campaign?.Landing?.Activity == AiPlanActivity.Suspended)
            protectSeed = false;
        return card.Money <= snapshot.Money - Math.Max(ledger.OpeningMoney * reserve, protectSeed ? seed.Money : 0)
            && card.Industry <= snapshot.Industry - Math.Max(ledger.OpeningIndustry * reserve, protectSeed ? seed.Industry : 0)
            && (card.Category != AiSpend.Strike || ledger.Strikes.GetValueOrDefault(card.Area) < snapshot.Policy.AirStrikesPerTarget);
    }
}
