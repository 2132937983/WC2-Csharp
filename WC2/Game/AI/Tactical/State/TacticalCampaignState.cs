namespace WC2.AI;

public enum AiOperationKind { Land, Landing, Foothold, CoastalDefense, BridgeheadExpansion }

/// <summary>A strategic objective, not a queue of stale moves. Area identities
/// survive turns and saves; live movement and combat remain revalidated.</summary>
public sealed record AiOperation(AiOperationKind Kind, int Origin, int Target,
    int StartedTurn, int LastProgressTurn, int BestDistance, int TargetHp, bool AssaultCommitted = false,
    int[] ExpansionRing = null, int RingSecuredTurn = -1, int ThreatArea = -1,
    int VoyageStartedTurn = -1, int InitialContactTurns = -1, int ExpectedContactTurn = -1,
    int PredictedContactTurn = -1, int[] RouteAreas = null, int RouteBlocker = -1, bool RequiresBreakthrough = false);

public sealed record AiCampaignState
{
    public AiOperation[] Operations { get; init; } = [];
    public int LandingLossTurn { get; init; } = -1;
    public TacticalStrategicOperation[] StrategicOperations { get; init; } = [];

    internal void Validate(int areaCount)
    {
        if (LandingLossTurn < -1 || Operations == null || Operations.Length > 64 || Operations.Any(o => o == null
            || !Enum.IsDefined(o.Kind) || o.Origin < 0 || o.Origin >= areaCount
            || o.Target < 0 || o.Target >= areaCount || o.StartedTurn < 0
            || o.LastProgressTurn < o.StartedTurn || o.BestDistance < 0 || o.TargetHp < 0
            || o.RingSecuredTurn < -1 || o.ThreatArea < -1 || o.ThreatArea >= areaCount
            || o.VoyageStartedTurn < -1 || o.InitialContactTurns < -1 || o.ExpectedContactTurn < -1 || o.PredictedContactTurn < -1
            || o.RouteBlocker < -1 || o.RouteBlocker >= areaCount
            || new[] { o.ExpansionRing, o.RouteAreas }.Any(ids => ids != null && (ids.Length > areaCount || ids.Any(id => id < 0 || id >= areaCount)))))
            throw new InvalidDataException("Invalid AI campaign data");
        if (StrategicOperations == null || StrategicOperations.Length > 64)
            throw new InvalidDataException("Invalid strategic operation count");
        foreach (var operation in StrategicOperations)
        {
            if (operation == null) throw new InvalidDataException("Missing strategic operation");
            operation.Validate(areaCount);
        }
    }
}

internal sealed record TacticalLandingCost(int Area, int BuildCard, int DraftCard, int Money, int Industry);
