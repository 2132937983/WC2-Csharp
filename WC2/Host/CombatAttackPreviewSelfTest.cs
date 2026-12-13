namespace WC2;

internal static partial class CombatPipelineSelfTest
{
    internal static void RunAttackPreview()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        var f = MakeFixture();
        GUIRect leftFlag = new(35, 48, 50, 34), rightFlag = new(173, 48, 50, 34);
        GUIRect versus = new(111, 78, 36, 30);
        IReadOnlyList<AttackConfirmationArrow> Preview() => AttackConfirmationArrows.Build(
            f.Source, f.Target, leftFlag, rightFlag, versus, 1);

        var arrows = Preview();
        Check(arrows.Count == 2 && !arrows[0].Projectile && !arrows[1].Projectile,
            "close attack and eligible close counter display two red arrows");
        Check(arrows[0].From.X < arrows[0].To.X && arrows[0].To.Y > versus.y + versus.h
            && arrows[1].From.X > arrows[1].To.X && arrows[1].To.Y > arrows[0].To.Y,
            "both red arrows are below VS, with attack above the lower defence arrow");

        f.Actor.basicAbilities.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        f.Defender.basicAbilities.combat.counter.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        Check(!Preview()[0].Projectile && !Preview()[1].Projectile,
            "direct-mode artillery retains red attack and counter arrows despite projectile engagement");

        f.Actor.basicAbilities.combat.attack.mode = COMBAT_ATTACK_PROJECTILE;
        f.Actor.basicAbilities.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        f.Actor.basicAbilities.combat.attack.range.maxRange = 3000;
        f.Defender.basicAbilities.combat.counter.range.maxRange = 0;
        arrows = Preview();
        Check(arrows.Count == 1 && arrows[0].Projectile,
            "out-of-range defender cannot display a counter arrow");
        Check(arrows[0].To.X == rightFlag.x && arrows[0].To.Y == rightFlag.y + rightFlag.h
            && arrows[0].From.Y < versus.y
            && Math.Abs(arrows[0].To.X - arrows[0].From.X) == arrows[0].To.Y - arrows[0].From.Y,
            "yellow ranged arrow descends at 45 degrees to defender flag's lower-left corner");

        f.Defender.basicAbilities.combat.counter.range.maxRange = 1000;
        f.Defender.basicAbilities.combat.counter.mode = COMBAT_ATTACK_PROJECTILE;
        arrows = Preview();
        Check(arrows.Count == 2 && arrows[1].Projectile && arrows[1].To.X == leftFlag.x + leftFlag.w
            && arrows[1].To.Y == leftFlag.y + leftFlag.h && arrows[1].From.X > arrows[1].To.X,
            "ranged counter descends left to attacker flag's lower-right corner");

        f.Defender.basicAbilities.combat.attack.mode = COMBAT_ATTACK_AIRSTRIKE;
        f.Defender.basicAbilities.combat.counter.mode = COMBAT_ATTACK_DIRECT;
        arrows = Preview();
        Check(arrows.Count == 2 && !arrows[1].Projectile,
            "carrier defence uses its counter profile rather than its air-strike attack profile");

        f.Actor.basicAbilities.combat.attack.mode = COMBAT_ATTACK_AIRSTRIKE;
        Check(Preview().Count == 1 && Preview()[0].Projectile,
            "air-strike preview is yellow and never invents a counter");

        f.Actor.basicAbilities.combat.attack.mode = COMBAT_ATTACK_PROJECTILE;
        f.Actor.basicAbilities.combat.attack.engagementMode = COMBAT_ENGAGEMENT_CLOSE;
        Check(Preview()[0].Projectile && Preview().Count == 2,
            "infiltration mode keeps a yellow arrow while retaining close engagement counter rules");

        f.Actor.basicAbilities.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        f.Defender.basicAbilities.combat.counter.range.maxRange = 100;
        f.Target.installationType = FORT;
        Check(Preview().Count == 2 && f.Defender.basicAbilities.combat.counter.range.maxRange == 100,
            "fort range extension matches combat without mutating the defender's definition");

        SetRandSeed(1234); int expectedCombat = GetRand(); SetRandSeed(1234);
        SetAIRandSeed(5678); int expectedAi = GetAIRand(); SetAIRandSeed(5678);
        for (int i = 0; i < 100; i++) Preview();
        Check(GetRand() == expectedCombat && GetAIRand() == expectedAi
            && f.Actor.hp == 100 && f.Defender.hp == 100 && f.Actor.movement == 3,
            "repeated previews never roll combat/AI RNG, apply damage or spend movement");
        f.Target.ClearAllArmy();
        Check(Preview().Count == 0, "missing defender produces no stale attack or counter arrows");
        Console.WriteLine($"Attack preview: {checks} checks passed.");
    }
}
