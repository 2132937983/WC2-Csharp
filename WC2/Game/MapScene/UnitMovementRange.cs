namespace WC2;

/// <summary>A movement tree over authored links, preferring routes with more points left.
/// Searching is read-only: no unit, ownership, movement point or AI state is changed.</summary>
public sealed class UnitMovementRange
{
    public int Source { get; }
    public int[] Previous { get; }
    public int[] Remaining { get; }
    /// <summary>Attack target -> reachable firing position, preferring the current position.
    /// Only positions with movement left may attack under the existing action rules.</summary>
    public Dictionary<int, int> AttackOrigins { get; } = new();
    public IReadOnlyList<int> Destinations => destinations;
    private readonly List<int> destinations = new();
    private readonly bool[] continuesFrom;

    /// <summary>Whether the displayed tree continues from this area into another
    /// movement segment or an attack. Intermediate arrows stay fully extended.</summary>
    public bool ContinuesFrom(int area) => area >= 0 && area < continuesFrom.Length && continuesFrom[area];

    private UnitMovementRange(int source, int count)
    {
        Source = source;
        Previous = Enumerable.Repeat(-1, count).ToArray();
        Remaining = Enumerable.Repeat(-1, count).ToArray();
        continuesFrom = new bool[count];
    }

    public bool CanReach(int target) => target >= 0 && target < Remaining.Length
        && target != Source && Remaining[target] >= 0;

    public int[] PathTo(int target)
    {
        if (!CanReach(target))
            return [];
        var path = new List<int>();
        for (int id = target; id != Source; id = Previous[id])
            path.Add(id);
        path.Reverse();
        return path.ToArray();
    }

    /// <summary>Balance after the entire selected operation, including approach and attack.
    /// This deliberately does not infer exhaustion from graph depth or tree leaves.</summary>
    public int RemainingAfterOperation(CScene scene, CArmy army, int target)
    {
        if (AttackOrigins.TryGetValue(target, out int origin))
            return ActionMovementRules.AfterAttack(army, scene.GetArea(target), Remaining[origin]);
        return CanReach(target) ? Remaining[target] : -1;
    }

    public static bool IsBusy(CArea area) => area.armyDrafting != null
        || area.armyMovingIn != null || area.armyMovingToFront != null;

    /// <summary>Same terrain, ownership and stacking rules as a normal move.
    /// The original owner is retained while searching through not-yet-captured cells.</summary>
    public static bool CanEnter(CArea target, CCountry owner, CArmy army, bool forbidAlliedLand = false)
    {
        if (target == null || !target.info.enable || owner == null || army?.basicAbilities == null || IsBusy(target))
            return false;
        if (owner.IsSpectator || target.country?.IsSpectator == true) return false;
        if (target.country != owner && target.armyCount > 0)
            return false;
        // Preserve the existing AI restriction in read-only enemy previews too.
        if ((owner.ai || forbidAlliedLand) && target.country != null && target.country != owner
            && target.country.alliance == owner.alliance && owner.alliance != (int)NO_BELONGING
            && !target.info.sea)
            return false;
        return target.CanContainArmy(army);
    }

    public static bool CanStep(CScene scene, int source, int target, CCountry owner, CArmy army, bool forbidAlliedLand = false)
    {
        return source >= 0 && source < scene.areaList.Count
            && target >= 0 && target < scene.areaList.Count
            && scene.CheckAdjacent(source, target) && army != null && army.active && army.movement > 0
            && CanEnter(scene.GetArea(target), owner, army, forbidAlliedLand);
    }

    /// <summary>Virtual-position combat check shared by preview and route completion.
    /// Ownership is supplied explicitly because a reachable firing position may not yet be captured.</summary>
    public static bool CanAttackTarget(CArea target, CCountry owner)
    {
        if (target == null || !target.info.enable || target.armyCount == 0 || owner == null || IsBusy(target))
            return false;
        int targetAlliance = target.country?.alliance ?? (int)NO_BELONGING;
        return targetAlliance != owner.alliance || owner.alliance == (int)NO_BELONGING;
    }

    public void FindAttackOrigins(CScene scene, CArmy army, CCountry owner, bool includeMovement = true)
    {
        AttackOrigins.Clear();
        Array.Clear(continuesFrom);
        foreach (int target in destinations)
            continuesFrom[Previous[target]] = true;
        if (Source < 0 || Source >= Remaining.Length || army?.basicAbilities == null)
            return;
        // Source first, then highest remaining balance: avoid needless approaches.
        var approaches = includeMovement ? destinations.OrderByDescending(id => Remaining[id]) : Enumerable.Empty<int>();
        foreach (int origin in new[] { Source }.Concat(approaches))
        {
            if (!ActionMovementRules.CanAttack(army, Remaining[origin]))
                continue;
            foreach (int target in scene.GetCombatTargetAreas(origin, army.basicAbilities.combat.attack, owner))
                if (!AttackOrigins.ContainsKey(target) && CanAttackTarget(scene.GetArea(target), owner))
                {
                    AttackOrigins.Add(target, origin);
                    continuesFrom[origin] = true;
                }
        }
    }

    public static UnitMovementRange Search(CScene scene, int source, CArmy army, int movement, bool adjacentOnly = false,
        bool forbidAlliedLand = false)
    {
        int count = scene.areaList.Count;
        var result = new UnitMovementRange(source, count);
        if (source < 0 || source >= count || army?.basicAbilities == null || movement <= 0)
            return result;
        var start = scene.GetArea(source);
        var owner = start.country;
        if (!start.info.enable || owner == null)
            return result;
        result.Previous[source] = source;
        result.Remaining[source] = movement;
        // Prefer the route leaving the most points. Relax improved routes rather than
        // marking the first visit final, so varying move costs need no BFS-depth shortcut.
        var queue = new PriorityQueue<int, (int Cost, int Sequence)>();
        int sequence = 0;
        queue.Enqueue(source, (-movement, sequence++));
        while (queue.TryDequeue(out int current, out var priority))
        {
            if (-priority.Cost != result.Remaining[current])
                continue;
            if (adjacentOnly && current != source)
                continue;
            for (int i = 0; i < scene.GetNumAdjacentAreas(current); i++)
            {
                int next = scene.GetAdjacentAreaID(current, i);
                if (next < 0 || next >= count)
                    continue;
                var target = scene.GetArea(next);
                if (!CanEnter(target, owner, army, forbidAlliedLand))
                    continue;
                // Existing rules: land-to-land costs one; touching sea exhausts
                // the unit, including ships and transported land units.
                int remaining = ActionMovementRules.AfterMove(army, scene.GetArea(current), target, result.Remaining[current]);
                if (remaining <= result.Remaining[next])
                    continue;
                if (result.Remaining[next] < 0)
                    result.destinations.Add(next);
                result.Previous[next] = current;
                result.Remaining[next] = remaining;
                if (remaining > 0)
                    queue.Enqueue(next, (-remaining, sequence++));
            }
        }
        foreach (int target in result.destinations)
            result.continuesFrom[result.Previous[target]] = true;
        return result;
    }
}
