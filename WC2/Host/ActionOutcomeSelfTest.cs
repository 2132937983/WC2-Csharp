using WC2.AI;

namespace WC2;

internal static class ActionOutcomeSelfTest
{
    private sealed class UnspecifiedEffect : CardEffectDef { }

    internal static int Run()
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Action outcomes: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        foreach (var effect in new CardEffectDef[] { new DraftArmyEffectDef(), new AirborneDeployEffectDef(),
            new AreaStructureEffectDef(), new ArmyHealthEffectDef(), new ArmyLevelEffectDef(), new ResearchEffectDef(),
            new UnitBuffEffectDef { buff = UnitBuffKind.ASSAULT } })
            Check(!ActionOutcomeRules.RequiresObservation(effect.Randomness),
                effect.GetType().Name + " has no random gameplay result requiring a tactical review");
        var commander = new UnitBuffEffectDef { buff = UnitBuffKind.COMMANDER };
        Check(commander.Randomness == ActionRandomness.Presentation && !ActionOutcomeRules.RequiresObservation(commander.Randomness),
            "commander return dialogue randomness does not reopen a deterministic deployment plan");
        var combined = new CardDef { effects = { commander, new StrategicStrikeEffectDef() } };
        Check(ActionOutcomeRules.RequiresObservation(ActionOutcomeRules.Card(combined)),
            "a mixed card retains the random gameplay capability of any component effect");
        Check(ActionOutcomeRules.RequiresObservation(new UnspecifiedEffect().Randomness),
            "new unspecified effect kinds conservatively request a result review");
        var fixedAttack = new ArmyDef { minAttack = 1, maxAttack = 1 };
        Check(ActionOutcomeRules.RequiresObservation(ActionOutcomeRules.Attack(fixedAttack)),
            "fixed printed attack still permits random construction and breakthrough outcomes");
        foreach (var sample in new[] { (51, 5), (50, 4), (26, 4), (25, 3), (16, 3), (15, 2), (6, 2), (5, 1) })
            Check(CombatDiceRules.Count(sample.Item1, 100) == sample.Item2,
                "shared dice boundary at HP=" + sample.Item1);
        Check(!CombatDiceRules.CouldLoseDice(100, 100, 49) && CombatDiceRules.CouldLoseDice(100, 100, 50),
            "damage upper bound must actually reach the inclusive lower-dice tier");
        Check(CombatDiceRules.AfterDamage(1, 100, 1) == 0 && CombatDiceRules.Count(3, 7) == 4,
            "shared dice logic preserves death and fractional maximum-HP boundaries");
        var harmless = new CombatAttackImpact(10, false, false);
        Check(!harmless.CouldMatterForReorder(hasCounter: true, finishing: false)
            && harmless.CouldMatterForReorder(hasCounter: false, finishing: false),
            "non-free forward suppression needs a reachable dice boundary while free fire is not excluded");
        Check(!harmless.CouldMatterForReorder(hasCounter: false, finishing: true),
            "a finishing candidate must be able to kill even when it receives no counter");
        Check(CombatDamageRules.ResolveRoll(18, 5, 3, 1.5f, true, 100) == 1
            && CombatDamageRules.ResolveRoll(18, 5, 3, 1.5f, false, 100) == 4,
            "shared damage arithmetic halves radar damage as an integer before applying the rate");
        SetRandSeed(923);
        int expected = GetRand();
        SetRandSeed(923);
        ActionOutcomeRules.Card(combined);
        ActionOutcomeRules.Attack(fixedAttack);
        CombatDiceRules.CouldLoseDice(100, 100, 50);
        Check(GetRand() == expected, "randomness and impact capability queries consume no random values");
        return checks;
    }
}
