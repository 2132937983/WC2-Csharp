using System.Text.Json;

namespace WC2;

internal static partial class CombatPipelineSelfTest
{
    /// <summary>Run the same fixture and random streams through both actual engines.
    /// Compare precomputed damage separately from settlement, including the next RNG values.
    /// This is an audit: intentional differences are reported, not silently approved.</summary>
    public static void AuditParity()
    {
        string[] cases = { "ordinary", "actor-dies", "target-dies", "mutual-death",
            "no-occupation", "kill-reserve", "fort", "fort-lethal", "fort-building",
            "encircled-survivor", "building", "entrenchment", "sea-entry", "sea-clear", "upgrade",
            "human-capture", "human-defending", "human-normal" };
        var output = Console.Out;
        int total = 0, damageDifferences = 0, unexpectedDifferences = 0;
        try
        {
            foreach (string scenario in cases)
            {
                int differences = 0;
                string example = null;
                Console.SetOut(TextWriter.Null);
                for (int seed = 0; seed < 128; seed++)
                {
                    var old = Capture(scenario, seed, true);
                    var newer = Capture(scenario, seed, false);
                    if (old.Damage != newer.Damage) damageDifferences++;
                    if (old != newer)
                    {
                        differences++;
                        example ??= $"seed={seed}\n  old={old}\n  new={newer}";
                        // These two changes follow the agreed battle-end kill-refund
                        // policy. Nothing except the original actor's movement may differ.
                        bool expectedRefund = scenario is "no-occupation" or "sea-entry"
                            && newer.ActorMovement == old.ActorMovement + 1
                            && old with { ActorMovement = newer.ActorMovement } == newer;
                        if (!expectedRefund) unexpectedDifferences++;
                    }
                    total++;
                }
                Console.SetOut(output);
                Console.WriteLine($"AUDIT {scenario}: {differences}/128 settlement differences");
                if (example != null) Console.WriteLine(example);
            }
        }
        finally { Console.SetOut(output); }
        Console.WriteLine($"Combat parity: {total} paired battles, {damageDifferences} initial damage differences, "
            + $"{unexpectedDifferences} unapproved settlement differences.");
        if (damageDifferences != 0 || unexpectedDifferences != 0)
            throw new InvalidOperationException("Combat engines diverged outside the agreed kill-refund policy.");
    }

    private sealed record ParitySnapshot(string Damage, string State, int ActorMovement,
        int NextCombatRandom, int NextAiRandom);

    private static ParitySnapshot Capture(string scenario, int seed, bool legacy)
    {
        var f = MakeFixture();
        g_GameManager.AIAction = true;
        g_GameManager.randomRewardMedal = 0;
        f.Actor.basicAbilities.minAttack = f.Defender.basicAbilities.minAttack = 1;
        f.Actor.basicAbilities.maxAttack = f.Defender.basicAbilities.maxAttack = 6;
        switch (scenario)
        {
            case "actor-dies": f.Actor.hp = 1; break;
            case "target-dies": f.Defender.hp = 1; break;
            case "mutual-death": f.Actor.hp = f.Defender.hp = 1; break;
            case "no-occupation":
                f.Defender.hp = 1;
                f.Actor.basicAbilities.combat.traits = ARMY_COMBAT_TRAIT_CANNOT_OCCUPY;
                f.Actor.basicAbilities.combat.movementRestoreAfterKill = 1;
                break;
            case "kill-reserve":
                f.Defender.hp = 1;
                f.Actor.basicAbilities.combat.movementRestoreAfterKill = 1;
                f.Target.AddArmy(NewUnit(f.Defender.basicAbilities, f.Defender.country), true);
                break;
            case "fort":
                f.Actor.basicAbilities.combat.traits = ARMY_COMBAT_TRAIT_RECV_FORT_SECOND_COUNTER;
                f.Target.installationType = FORT;
                break;
            case "fort-lethal":
                f.Actor.hp = 8;
                f.Actor.basicAbilities.minAttack = f.Actor.basicAbilities.maxAttack = 2;
                f.Defender.basicAbilities.minAttack = f.Defender.basicAbilities.maxAttack = 1;
                f.Actor.basicAbilities.combat.traits = ARMY_COMBAT_TRAIT_RECV_FORT_SECOND_COUNTER;
                f.Target.installationType = FORT;
                f.Source.info.constructionType = CITY;
                f.Source.info.constructionLevel = 3;
                break;
            case "fort-building":
                f.Actor.basicAbilities.combat.traits = ARMY_COMBAT_TRAIT_RECV_FORT_SECOND_COUNTER;
                f.Actor.basicAbilities.combat.constructionLevelDegrade = 1;
                f.Actor.basicAbilities.combat.constructionLevelDegradeChance = 100;
                f.Target.installationType = FORT;
                f.Target.info.constructionType = CITY;
                f.Target.info.constructionLevel = 3;
                break;
            case "encircled-survivor":
                f.Actor.hp = 1;
                f.Target.Encirclement();
                break;
            case "upgrade": f.Actor.exp = f.Defender.exp = 89; break;
            case "human-capture":
                g_GameManager.gameMode = CGameManager.CONQUEST;
                f.Actor.country.ai = false;
                f.Actor.basicAbilities.minAttack = f.Actor.basicAbilities.maxAttack = 30;
                f.Defender.basicAbilities.minAttack = f.Defender.basicAbilities.maxAttack = 5;
                break;
            case "human-defending":
                g_GameManager.gameMode = CGameManager.CONQUEST;
                f.Defender.country.ai = false;
                f.Actor.basicAbilities.minAttack = f.Actor.basicAbilities.maxAttack = 30;
                f.Defender.basicAbilities.minAttack = f.Defender.basicAbilities.maxAttack = 5;
                break;
            case "human-normal":
                g_GameManager.gameMode = CGameManager.CONQUEST;
                f.Actor.country.ai = false;
                f.Actor.basicAbilities.minAttack = f.Actor.basicAbilities.maxAttack = 6;
                f.Defender.basicAbilities.minAttack = f.Defender.basicAbilities.maxAttack = 5;
                break;
            case "building":
                f.Actor.basicAbilities.combat.constructionLevelDegrade = 1;
                f.Actor.basicAbilities.combat.constructionLevelDegradeChance = 30;
                f.Target.info.constructionType = CITY;
                f.Target.info.constructionLevel = 3;
                break;
            case "entrenchment": f.Target.installationType = ENTRENCHMENT; break;
            case "sea-entry":
                f.Source.info.sea = true;
                f.Defender.hp = 1;
                f.Actor.basicAbilities.combat.movementRestoreAfterKill = 1;
                break;
            case "sea-clear":
                f.Source.info.sea = f.Target.info.sea = true;
                f.Defender.hp = 1;
                f.Actor.basicAbilities.combat.movementRestoreAfterKill = 1;
                break;
        }

        SetRandSeed(seed);
        SetAIRandSeed(seed + 10000);
        string damage;
        if (legacy)
        {
            var fight = new Depr.LegacyFight();
            fight.FirstAttack(0, 1);
            damage = $"{fight.startArmyReceiveDamage}/{fight.targetArmyReceiveDamage}/{fight.canCounter}";
            fight.ApplyResult();
            if (fight.startArmySecondAttack || fight.targetArmySecondAttack)
            {
                fight.SecondAttack();
                fight.ApplyResult();
            }
        }
        else
        {
            var fight = new CFight();
            fight.FirstAttack(0, 1);
            damage = $"{fight.startArmyReceiveDamage}/{fight.targetArmyReceiveDamage}/{fight.canCounter}";
            fight.ApplyResult();
        }

        object Unit(CArmy army) => army == null ? null : new
        {
            army.hp, army.exp, army.level,
            Movement = ReferenceEquals(army, f.Actor) ? (int?)null : army.movement,
            army.morale, army.moraleUpTurn
        };
        string state = JsonSerializer.Serialize(new
        {
            Actor = Unit(f.Actor), Defender = Unit(f.Defender),
            Areas = g_Scene.areaList.Select(a => new
            {
                Owner = a.country?.id, a.armyCount, a.info.constructionLevel, a.installationType,
                Moving = a.armyMovingIn == f.Actor ? "actor" : a.armyMovingIn == f.Defender ? "defender" : null,
                Units = a.army.Take(a.armyCount).Select(Unit).ToArray()
            }).ToArray()
        });
        g_FightTextMgr.existingText.Clear();
        g_Scene.medalList.Clear();
        ecEffectManager.Instance().RemoveAll();
        return new(damage, state, f.Actor.movement, GetRand(), GetAIRand());
    }
}
