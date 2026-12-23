using System.Text.Json.Serialization;

namespace WC2.AI;

public enum AiOperationKind
{
    Land, Landing, Foothold, CoastalDefense, BridgeheadExpansion, SeaControl, Elimination
}

/// <summary>A strategic objective, not a queue of stale moves. Area identities
/// survive turns and saves; live movement and combat remain revalidated.</summary>
public sealed record AiOperation(AiOperationKind Kind, int Origin, int Target,
    int StartedTurn, int LastProgressTurn, int BestDistance, int TargetHp, bool AssaultCommitted = false,
    int[] ExpansionRing = null, int RingSecuredTurn = -1, int ThreatArea = -1,
    int VoyageStartedTurn = -1, int InitialContactTurns = -1, int ExpectedContactTurn = -1,
    int PredictedContactTurn = -1, int[] RouteAreas = null, int RouteBlocker = -1, bool RequiresBreakthrough = false,
    AiSeaControlObjective SeaControl = null, AiEliminationObjective Elimination = null, bool SecondFront = false,
    string KeyOverride = null)
    : AiLongTermPlan(Target, StartedTurn, LastProgressTurn);

[JsonConverter(typeof(AiCampaignStateConverter))]
public sealed record AiCampaignState
{
    private AiLongTermPlan[] plans = [];
    private AiOperation[] objectives = [];
    private TacticalStrategicOperation[] regions = [];

    /// <summary>The sole authoritative collection. Typed views below are cached
    /// projections for domain algorithms, not independent persistent registries.</summary>
    public AiLongTermPlan[] Plans
    {
        get => plans;
        init
        {
            plans = value ?? throw new InvalidDataException("Missing long-term plans");
            objectives = plans.OfType<AiOperation>().ToArray();
            regions = plans.OfType<TacticalStrategicOperation>().ToArray();
        }
    }

    [JsonIgnore]
    public AiOperation[] Operations
    {
        get => objectives;
        init
        {
            objectives = value ?? throw new InvalidDataException("Missing objectives");
            plans = objectives.Cast<AiLongTermPlan>().Concat(regions).ToArray();
        }
    }

    public int LandingLossTurn { get; init; } = -1;
    [JsonIgnore]
    public TacticalStrategicOperation[] StrategicOperations
    {
        get => regions;
        init
        {
            regions = value ?? throw new InvalidDataException("Missing regional plans");
            plans = objectives.Cast<AiLongTermPlan>().Concat(regions).ToArray();
        }
    }

    public AiPlanTransition[] Transitions { get; init; } = [];
    public AiForceState Forces { get; init; } = new();

    internal AiCampaignState DetachedCopy() => this with
    {
        Plans = Plans.Select(p => p.DetachedCopy()).ToArray(),
        Transitions = Transitions.ToArray(),
        Forces = Forces.Copy()
    };

    internal void Validate(int areaCount)
    {
        Forces.Validate(areaCount);
        if (Plans.Length > 128 || Plans.Any(p => p is not (AiOperation or TacticalStrategicOperation)
                || !Enum.IsDefined(p.Activity) || p.SuspensionReason == null || p.SuspensionReason.Length > 256
                || p.SuspendedSinceTurn < -1 || p.SuspendedTurns < 0)
            || Transitions == null || Transitions.Length > 64 || Transitions.Any(t => t == null
                || t.PlanKey == null || t.PlanKey.Length > 64 || t.Reason == null || t.Reason.Length > 256
                || t.Turn < 0 || t.Target < 0 || t.Target >= areaCount || !Enum.IsDefined(t.Kind)
                || !Enum.IsDefined(t.Outcome) || !Enum.IsDefined(t.Stage)))
            throw new InvalidDataException("Invalid long-term plan registry");
        if (LandingLossTurn < -1 || Operations == null || Operations.Length > 64 || Operations.Any(o => o == null
            || !Enum.IsDefined(o.Kind) || o.Origin < 0 || o.Origin >= areaCount
            || o.Target < 0 || o.Target >= areaCount || o.StartedTurn < 0
            || o.LastProgressTurn < o.StartedTurn || o.BestDistance < 0 || o.TargetHp < 0
            || o.RingSecuredTurn < -1 || o.ThreatArea < -1 || o.ThreatArea >= areaCount
            || o.VoyageStartedTurn < -1 || o.InitialContactTurns < -1 || o.ExpectedContactTurn < -1 || o.PredictedContactTurn < -1
            || o.RouteBlocker < -1 || o.RouteBlocker >= areaCount
            || o.KeyOverride != null && (o.KeyOverride.Length == 0 || o.KeyOverride.Length > 64)
            || new[] { o.ExpansionRing, o.RouteAreas }.Any(ids => ids != null && (ids.Length > areaCount || ids.Any(id => id < 0 || id >= areaCount)))))
            throw new InvalidDataException("Invalid AI campaign data");
        if (StrategicOperations == null || StrategicOperations.Length > 64)
            throw new InvalidDataException("Invalid strategic operation count");
        foreach (var operation in StrategicOperations)
        {
            if (operation == null)
                throw new InvalidDataException("Missing strategic operation");
            operation.Validate(areaCount);
        }
        foreach (var operation in Operations)
        {
            if (operation.Kind == AiOperationKind.SeaControl && operation.SeaControl == null)
                throw new InvalidDataException("Missing sea-control objective");
            operation.SeaControl?.Validate(areaCount);
            if (operation.Kind == AiOperationKind.Elimination && operation.Elimination == null)
                throw new InvalidDataException("Missing elimination objective");
            operation.Elimination?.Validate(areaCount);
        }
    }
}

internal sealed record TacticalLandingCost(int Area, int BuildCard, int DraftCard, int Money, int Industry);
