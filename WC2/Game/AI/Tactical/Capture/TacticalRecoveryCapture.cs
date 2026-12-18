namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    /// <summary>Native eligibility and cooldown quote, independent of today's
    /// treasury. A quote is never an executable card or a promise of future HP.</summary>
    internal TacticalRecoveryOption PreviewRecovery(CardDef card, TacticalArea area, int slot)
    {
        if (!country.IsCardUnlock(card) || card.effects.Count != 1
            || card.effects[0] is not ArmyHealthEffectDef { Amount: > 0 } health) return null;
        int ready = Math.Max(0,country.GetCardRound((int)card.id));
        if (ready > country.Ai.Policy.RecoveryPreparationRounds || !country.CheckCardTargetArmy(card,area.Id,slot)) return null;
        var profile = new TacticalHealingProfile(health.Amount,health.IsPercent,health.target == BuffArmyTarget.ALL);
        var option = new TacticalCard((int)card.id,area.Id,slot,area.Units[slot].Key,AiSpend.Enhancement,
            country.GetCardPrice(card),country.GetCardIndustry(card),-1,0,-1,health.Amount,NO_CONSTRUCTION,NO_INSTALLATION,
            HealingProfile: profile, Repeatable: card.round <= 0 && !card.commanderCooldown);
        return new(option,ready);
    }
}
