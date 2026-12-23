namespace WC2.AI;

/// <summary>A zone-local quota shared by all hypothetical boards in one search.
/// Creating another board must never reset the search allowance.</summary>
internal sealed class TacticalWorkBudget(int nodes, Func<bool> parentWork = null)
{
    private int remaining = nodes;
    internal bool Exhausted => remaining <= 0;
    internal bool CanSpend(int count) => parentWork == null && remaining >= count;
    internal bool Spend() => remaining-- > 0 && (parentWork == null || parentWork());
}
