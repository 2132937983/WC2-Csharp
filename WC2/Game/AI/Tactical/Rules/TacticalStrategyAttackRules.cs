namespace WC2.AI;

internal readonly record struct TacticalStrategyAttackCapabilities(bool DealsDamage, bool CreatesFriendlyUnits,
    bool SupportsJointProjection);

internal sealed record TacticalStrategyAttackMethod(TacticalCard Operation, TacticalCard[] Preparation)
{
    internal int Money => Operation.Money + Preparation.Sum(c => c.Money);
    internal int Industry => Operation.Industry + Preparation.Sum(c => c.Industry);
}

/// <summary>Adapter between current card effects and generic attack-method
/// planning. Acquisition costs and retained friendly units are capabilities;
/// the planner does not identify a method by card ID or the name "airstrike".</summary>
internal static class TacticalStrategyAttackRules
{
    internal static TacticalStrategyAttackCapabilities Capabilities(TacticalCard card) => new(
        card?.Strike != null, card?.Recruit != null,
        card?.Strike != null && card.Strike.Payload != (int)COMBAT_AIRSTRIKE_PAYLOAD_NUCLEAR);

    internal static IEnumerable<TacticalStrategyAttackMethod> Methods(TacticalSnapshot board) =>
        board.Cards.Where(c => Capabilities(c).SupportsJointProjection).Select(c => new TacticalStrategyAttackMethod(c, []))
            .Concat((board.Expeditions?.Airports ?? []).Where(p => Capabilities(p.Operation).SupportsJointProjection)
                .Select(p => new TacticalStrategyAttackMethod(p.Operation, [p.Build])));

    internal static double Value(TacticalCard operation, TacticalArea target, TacticalRules rules) =>
        TacticalStrikePlanner.Score(operation, target, rules);

    internal static TacticalArea Project(TacticalCard operation, TacticalArea target) =>
        TacticalStrikeProjection.Apply(target, operation);
}
