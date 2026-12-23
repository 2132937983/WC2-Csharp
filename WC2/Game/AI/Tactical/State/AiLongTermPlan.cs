using System.Text.Json.Serialization;

namespace WC2.AI;

public enum AiLongTermKind
{
    LandObjective, Landing, Foothold, CoastalDefense, BridgeheadExpansion,
    RegionalDefense, RegionalCapture, AdvantageExpansion, MaritimeObjectiveGroup, SeaControl, Elimination
}

public enum AiPlanOutcome
{
    Continue, Created, Progress, Redirected, Transitioned, Completed, Cancelled, Failed, Suspended, Resumed
}

public enum AiPlanStage
{
    Unspecified, Holding, Advancing, Reinforcing, Concentrating, Withdrawing, Redirecting,
    Assembling, Sailing, ClearingRoute, DevelopingBase, ExpandingBase, HoldingExpansion, DefendingCoast, Coordinating,
    ContestingSea, Suspended
}

public enum AiPlanActivity { Active, Suspended }

/// <summary>One common identity, objective and progress clock for every persistent
/// intent. Derived records retain only their domain-specific assessments. No
/// executable orders or unit-object references belong in this state.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$plan")]
[JsonDerivedType(typeof(AiOperation), "objective")]
[JsonDerivedType(typeof(TacticalStrategicOperation), "regional")]
public abstract record AiLongTermPlan(int Target, int StartedTurn, int LastProgressTurn)
{
    public AiPlanActivity Activity { get; init; }
    public string SuspensionReason { get; init; } = "";
    public int SuspendedSinceTurn { get; init; } = -1;
    public int SuspendedTurns { get; init; }
    [JsonIgnore]
    public AiLongTermKind PlanKind => this switch
    {
        AiOperation o => o.Kind switch
        {
            AiOperationKind.Land => AiLongTermKind.LandObjective,
            AiOperationKind.Landing => AiLongTermKind.Landing,
            AiOperationKind.Foothold => AiLongTermKind.Foothold,
            AiOperationKind.CoastalDefense => AiLongTermKind.CoastalDefense,
            AiOperationKind.BridgeheadExpansion => AiLongTermKind.BridgeheadExpansion,
            AiOperationKind.SeaControl => AiLongTermKind.SeaControl,
            AiOperationKind.Elimination => AiLongTermKind.Elimination,
            _ => throw new InvalidDataException("Unknown objective kind")
        },
        TacticalStrategicOperation o when o.Maritime => AiLongTermKind.MaritimeObjectiveGroup,
        TacticalStrategicOperation o => o.Goal switch
        {
            StrategicGoal.Protect => AiLongTermKind.RegionalDefense,
            StrategicGoal.Capture => AiLongTermKind.RegionalCapture,
            StrategicGoal.ExpandAdvantage => AiLongTermKind.AdvantageExpansion,
            _ => throw new InvalidDataException("Unknown regional goal")
        },
        _ => throw new InvalidDataException("Unknown long-term plan type")
    };

    [JsonIgnore]
    public int AnchorArea => this switch { AiOperation o => o.Origin, TacticalStrategicOperation o => o.Anchor, _ => -1 };

    [JsonIgnore]
    public AiPlanStage Stage => this switch
    {
        { Activity: AiPlanActivity.Suspended } => AiPlanStage.Suspended,
        AiOperation { Kind: AiOperationKind.Landing, RequiresBreakthrough: true } => AiPlanStage.ClearingRoute,
        AiOperation { Kind: AiOperationKind.Landing, VoyageStartedTurn: >= 0 } => AiPlanStage.Sailing,
        AiOperation { Kind: AiOperationKind.Landing } => AiPlanStage.Assembling,
        AiOperation { Kind: AiOperationKind.Foothold } => AiPlanStage.DevelopingBase,
        AiOperation { Kind: AiOperationKind.BridgeheadExpansion, RingSecuredTurn: >= 0 } => AiPlanStage.HoldingExpansion,
        AiOperation { Kind: AiOperationKind.BridgeheadExpansion } => AiPlanStage.ExpandingBase,
        AiOperation { Kind: AiOperationKind.CoastalDefense } => AiPlanStage.DefendingCoast,
        AiOperation { Kind: AiOperationKind.SeaControl, SeaControl.Mode: AiSeaControlMode.CriticalCoastDefense } => AiPlanStage.DefendingCoast,
        AiOperation { Kind: AiOperationKind.SeaControl } => AiPlanStage.ContestingSea,
        AiOperation => AiPlanStage.Advancing,
        TacticalStrategicOperation { Maritime: true } => AiPlanStage.Coordinating,
        TacticalStrategicOperation o => o.Approach switch
        {
            StrategicApproach.Hold => AiPlanStage.Holding,
            StrategicApproach.Advance => AiPlanStage.Advancing,
            StrategicApproach.Reinforce => AiPlanStage.Reinforcing,
            StrategicApproach.Concentrate => AiPlanStage.Concentrating,
            StrategicApproach.Withdraw => AiPlanStage.Withdrawing,
            StrategicApproach.Redirect => AiPlanStage.Redirecting,
            _ => AiPlanStage.Unspecified
        },
        _ => AiPlanStage.Unspecified
    };

    // A region can change from capture to defence without losing its identity.
    // A local base has its own identity, independent of the current sea voyage.
    [JsonIgnore]
    public string PlanKey => this switch
    {
        AiOperation { Kind: AiOperationKind.Landing, KeyOverride: { } key } => key,
        AiOperation { Kind: AiOperationKind.Landing } => "landing",
        AiOperation { Kind: AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion } => $"base/{Target}",
        AiOperation { Kind: AiOperationKind.CoastalDefense } o => $"coast/{o.Origin}",
        AiOperation { Kind: AiOperationKind.SeaControl, SeaControl: { } sea } o => $"sea/{o.Origin}/{sea.Region}/{sea.LandingTarget}",
        AiOperation { Kind: AiOperationKind.Elimination, Elimination: { } goal } => goal.Key,
        AiOperation o => $"land/{o.Origin}",
        TacticalStrategicOperation { Maritime: true } => "maritime-group",
        TacticalStrategicOperation o => $"region/{o.Anchor}",
        _ => throw new InvalidDataException("Unknown long-term plan type")
    };

    internal AiLongTermPlan DetachedCopy() => this switch
    {
        AiOperation o => o with { ExpansionRing = o.ExpansionRing?.ToArray(), RouteAreas = o.RouteAreas?.ToArray(),
            SeaControl = o.SeaControl?.Copy(), Elimination = o.Elimination?.Copy() },
        TacticalStrategicOperation o => o.Copy(),
        _ => throw new InvalidDataException("Unknown long-term plan type")
    };
}

/// <summary>Bounded lifecycle evidence for diagnostics and saves. Terminal plans
/// leave the active registry; their reason remains here instead of vanishing.</summary>
public sealed record AiPlanTransition(string PlanKey, AiLongTermKind Kind, int Target, int Turn,
    AiPlanOutcome Outcome, string Reason, AiPlanStage Stage = AiPlanStage.Unspecified);
