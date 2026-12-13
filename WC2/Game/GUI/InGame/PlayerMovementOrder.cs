namespace WC2;

/// <summary>Shared route executor. Submit ordinary adjacent MOVE actions one
/// at a time so animation, capture, encirclement and movement costs stay authoritative.</summary>
public sealed class PlayerMovementOrder
{
    private readonly Queue<int> steps = new();
    private CCountry owner;
    private CArmy army;
    private int current, turn;
    private int attackTarget = -1;
    private bool allowAi;
    public bool IsActive => army != null;

    public bool Begin(CScene scene, CCountry player, int source, int target, int turnNumber, bool enhanced = true)
    {
        if (IsActive || player == null || player.ai || !player.IsActionFinish()
            || source < 0 || source >= scene.areaList.Count)
            return false;
        var area = scene.GetArea(source);
        var selected = area.GetArmy(0);
        if (area.country != player || selected == null || !selected.active
            || selected.movement <= 0 || UnitMovementRange.IsBusy(area))
            return false;
        var range = UnitMovementRange.Search(scene, source, selected, selected.movement, adjacentOnly: !enhanced);
        range.FindAttackOrigins(scene, selected, player, includeMovement: enhanced);
        int destination = target;
        int pendingAttack = -1;
        if (range.AttackOrigins.TryGetValue(target, out int origin))
        {
            destination = origin;
            pendingAttack = target;
        }
        int[] path = range.PathTo(destination);
        if (path.Length == 0 && pendingAttack < 0)
            return false;
        attackTarget = pendingAttack;
        foreach (int id in path)
            steps.Enqueue(id);
        owner = player;
        army = selected;
        current = source;
        turn = turnNumber;
        return true;
    }

    /// <summary>AI support movement uses the same path search, step validation and
    /// ordinary move actions as the player, without player undo or confirmation UI.</summary>
    internal bool BeginMove(CScene scene, CCountry actor, int source, int target, int slot, int turnNumber)
    {
        if (IsActive || actor == null || !actor.IsActionFinish() || source < 0 || source >= scene.areaList.Count)
            return false;
        var area = scene.GetArea(source);
        var selected = area.GetArmy(slot);
        if (area.country != actor || selected == null || !selected.active || selected.movement <= 0
            || UnitMovementRange.IsBusy(area)) return false;
        int[] path = UnitMovementRange.Search(scene, source, selected, selected.movement, forbidAlliedLand: true).PathTo(target);
        if (path.Length == 0) return false;
        foreach (int id in path) steps.Enqueue(id);
        owner = actor; army = selected; current = source; turn = turnNumber; allowAi = true;
        return true;
    }

    /// <summary>Revalidate each hop after the preceding animation/action finishes.
    /// A changed owner, unit, turn, link or capacity cancels the remaining route.</summary>
    public void Advance(CScene scene, CCountry currentPlayer, int turnNumber, Action<CountryAction> submit, Action<int, int> confirmAttack = null)
    {
        if (!IsActive)
            return;
        if (owner != currentPlayer || owner.ai && !allowAi || turn != turnNumber || owner.defeated)
        {
            Cancel();
            return;
        }
        if (!owner.IsActionFinish())
            return;
        var source = scene.GetArea(current);
        if (source.country != owner || source.GetArmyIdx(army) < 0 || UnitMovementRange.IsBusy(source))
        {
            Cancel();
            return;
        }
        if (steps.Count == 0)
        {
            int target = attackTarget;
            bool canAttack = target >= 0 && army.active && ActionMovementRules.CanAttack(army, army.movement)
                && UnitMovementRange.CanAttackTarget(scene.GetArea(target), owner)
                && scene.GetCombatTargetAreas(current, army.basicAbilities.combat.attack, owner).Contains(target);
            int origin = current;
            Cancel();
            if (canAttack)
                confirmAttack?.Invoke(origin, target);
            return;
        }
        if (!army.active || army.movement <= 0)
        {
            Cancel();
            return;
        }
        int next = steps.Peek();
        if (!UnitMovementRange.CanStep(scene, current, next, owner, army, forbidAlliedLand: allowAi))
        {
            Cancel();
            return;
        }
        int from = current;
        current = steps.Dequeue();
        submit(new CountryAction(CountryAction.MOVE_ACTION, NO_CARD, from, current, source.GetArmyIdx(army)));
    }

    public void Cancel()
    {
        steps.Clear();
        owner = null;
        army = null;
        attackTarget = -1;
        allowAi = false;
    }
}
