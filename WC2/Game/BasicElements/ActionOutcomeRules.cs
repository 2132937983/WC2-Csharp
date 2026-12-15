namespace WC2;

/// <summary>Potential random results, not a request to draw random numbers.
/// Presentation randomness can consume RNG while leaving gameplay predictable.</summary>
[Flags]
public enum ActionRandomness
{
    None = 0,
    Gameplay = 1,
    Presentation = 2,
    Unknown = 4
}

public static class ActionOutcomeRules
{
    public static bool RequiresObservation(ActionRandomness randomness) =>
        (randomness & (ActionRandomness.Gameplay | ActionRandomness.Unknown)) != 0;

    public static ActionRandomness Attack(ArmyDef army) => army?.combat?.AttackRandomness ?? ActionRandomness.Unknown;

    public static ActionRandomness Card(CardDef card)
    {
        if (card == null) return ActionRandomness.Unknown;
        if (card.effects.Count > 0)
        {
            var result = ActionRandomness.None;
            foreach (var effect in card.effects) result |= effect.Randomness;
            return result;
        }
        // Compatibility adapter for old cards without effect definitions. New
        // effects declare the capability themselves; no army-ID catalogue.
        if (card.type == AIR_FORCE_TYPE_CARD) return ActionRandomness.Gameplay;
        if (card.commanderCooldown || card.id == COMMANDER_CARD) return ActionRandomness.Presentation;
        if (card.type is ARMY_TYPE_CARD or NAVY_TYPE_CARD or DEVELOPMENT_TYPE_CARD or STRATEGY_TYPE_CARD)
            return ActionRandomness.None;
        return ActionRandomness.Unknown;
    }
}
