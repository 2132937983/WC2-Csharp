namespace WC2.AI;

internal static partial class TacticalPreferences
{
    /// <summary>Rank snapshot opportunities before bounded retention. This
    /// ranking is a preference too: it must not masquerade as card legality.</summary>
    internal static double CaptureSitePriority(TacticalArea area, AiSpend category,
        int front, double guardThreat, AiPolicy policy) =>
        front * 100 + Math.Max(area.City, area.Industry) * 30
            + (category == AiSpend.Reinforcement && guardThreat > 0 ? 500 : 0)
            + (category == AiSpend.Reinforcement && area.Units.Length == 0
                && area.StrategicValue >= policy.GarrisonValueThreshold ? 200 : 0)
            + (area.Type == CAPITAL ? 50 : 0) + area.Units.Sum(u => u.Value) * .02;

    internal static double CardOpportunityPriority(TacticalArea area, AiSpend category,
        int hostileNeighbors, double guardThreat, TacticalCard card, AiPolicy policy) =>
        hostileNeighbors * 100 + (area.Units.Length > 0 ? 20 : 0)
            + (category == AiSpend.Reinforcement && guardThreat > 0 ? 500 : 0)
            + (category == AiSpend.Reinforcement && area.Units.Length == 0
                && area.StrategicValue >= policy.GarrisonValueThreshold ? 200 : 0)
            + (area.Type == CAPITAL ? 50 : 0) + Math.Max(area.City, area.Industry) - card.Money * .001;

    internal static double AirborneSitePriority(TacticalArea area, bool foreign, bool landContact,
        bool coast, double incoming, TacticalUnit payload, AiPolicy policy) =>
        Math.Min(100, area.StrategicValue * .4) + (foreign && !landContact ? 120 : 0)
            + (coast && !landContact ? 100 : 0) - incoming / Math.Max(1, payload.Hp) * 100
            - (incoming >= payload.Hp * policy.AirborneLossTolerance ? 10000 : 0);
}
