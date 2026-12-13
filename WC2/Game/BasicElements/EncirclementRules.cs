namespace WC2;

public readonly record struct EncirclementNeighbor(int? Alliance, bool HasTroops, bool Spectator = false);
public readonly record struct EncirclementEvaluation(bool Encircled, double Progress);

/// <summary>
/// The single, side-effect-free encirclement definition used by real areas and AI
/// hypothetical boards. Change this rule here, not in an AI-specific copy.
/// Progress describes how close this same rule is to fulfillment for planning.
/// </summary>
public static class EncirclementRules
{
    public static EncirclementEvaluation Evaluate(int? ownerAlliance, IEnumerable<EncirclementNeighbor> neighbors)
    {
        if (!ownerAlliance.HasValue) return default;
        int total = 0, hostile = 0;
        foreach (var neighbor in neighbors)
        {
            total++;
            if (neighbor.Alliance.HasValue && neighbor.HasTroops && !neighbor.Spectator
                && neighbor.Alliance != ownerAlliance && neighbor.Alliance != (int)NEUTRAL)
                hostile++;
        }
        return total == 0 ? default : new(hostile == total, (double)hostile / total);
    }
}
