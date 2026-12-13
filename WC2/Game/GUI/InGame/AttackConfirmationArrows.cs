using Microsoft.Xna.Framework;

namespace WC2;

internal readonly record struct AttackConfirmationArrow(Vector2 From, Vector2 To, bool Projectile);

/// <summary>Read-only preview geometry. Counter eligibility is the same query used by combat;
/// drawing never constructs a battle, rolls dice or changes movement.</summary>
internal static class AttackConfirmationArrows
{
    // Match CScene.SetSelAreaTargets / pyramid markers: engagement controls how
    // counter range is measured, not the arrow type. Artillery is mode=0,
    // engagement=1 and must retain the normal red arrow.
    internal static bool UsesProjectileArrow(ArmyCombatProfile profile) => profile != null
        && profile.mode != COMBAT_ATTACK_DIRECT;

    internal static IReadOnlyList<AttackConfirmationArrow> Build(CArea source, CArea target,
        GUIRect sourceFlag, GUIRect targetFlag, GUIRect versus, int topologicalDistance = -1)
    {
        var attacker = source?.GetArmy(0);
        var defender = target?.GetArmy(0);
        if (attacker?.basicAbilities == null || defender?.basicAbilities == null)
            return Array.Empty<AttackConfirmationArrow>();

        float centre = versus.x + versus.w * .5f;
        float attackLine = versus.y + versus.h + 10;
        float counterLine = versus.y + versus.h + 26;
        var arrows = new List<AttackConfirmationArrow>(2);
        arrows.Add(UsesProjectileArrow(attacker.basicAbilities.combat.attack)
            ? Diagonal(centre, new Vector2(targetFlag.x, targetFlag.y + targetFlag.h))
            : new(new Vector2(centre - 29, attackLine), new Vector2(centre + 29, attackLine), false));

        if (CombatCounterRules.CanCounter(attacker, defender, source, target, topologicalDistance))
        {
            // A carrier can have an air-strike attack and a close counter. The counter
            // profile, not its ordinary attack profile, determines this arrow's shape.
            arrows.Add(UsesProjectileArrow(defender.basicAbilities.combat.counter)
                ? Diagonal(centre, new Vector2(sourceFlag.x + sourceFlag.w, sourceFlag.y + sourceFlag.h))
                : new(new Vector2(centre + 29, counterLine),
                    new Vector2(centre - 29, counterLine), false));
        }
        return arrows;
    }

    private static AttackConfirmationArrow Diagonal(float centre, Vector2 tip) => new(
        new Vector2(centre, tip.Y - Math.Abs(tip.X - centre)), tip, true);

    internal static void Draw(AttackConfirmationArrow arrow, float x, float y,
        ecImage attackImage, ecImage projectileImage)
    {
        var image = arrow.Projectile ? projectileImage : attackImage;
        if (image == null) return;
        Vector2 start = arrow.From + new Vector2(x, y);
        Vector2 end = arrow.To + new Vector2(x, y);
        Vector2 direction = Vector2.Normalize(end - start);
        Vector2 side = new Vector2(-direction.Y, direction.X) * (arrow.Projectile ? 6 : 7);
        // The original red artwork points up; the yellow projectile artwork points
        // down. Map their opposite texture edges accordingly, retaining native color,
        // shading and alpha without modifying the shared map-arrow sprite instance.
        Vector2 top = arrow.Projectile ? start : end;
        Vector2 bottom = arrow.Projectile ? end : start;
        image.Render4V(top.X - side.X, top.Y - side.Y, top.X + side.X, top.Y + side.Y,
            bottom.X + side.X, bottom.Y + side.Y, bottom.X - side.X, bottom.Y - side.Y);
    }
}
