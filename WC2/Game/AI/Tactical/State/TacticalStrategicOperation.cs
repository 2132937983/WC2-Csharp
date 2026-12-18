namespace WC2.AI;

public enum StrategicGoal
{
    Protect,
    Capture,
    ExpandAdvantage
}

public enum StrategicApproach
{
    Hold,
    Advance,
    Reinforce,
    Concentrate,
    Withdraw,
    Redirect
}

/// <summary>Persist intent, context and the re-evaluation reason, never live
/// unit keys or an executable route. Regions may share a geographic island;
/// a maritime operation may include several islands.</summary>
public sealed record TacticalStrategicOperation(
    int Region,
    int Anchor,
    int Target,
    StrategicGoal Goal,
    StrategicApproach Approach,
    int StartedTurn,
    int ReviewedTurn,
    double OwnPower,
    double EnemyPower,
    double Threat,
    double Value,
    int[] Members,
    int[] ProtectedAreas,
    int[] IslandIds,
    string Reason,
    bool Maritime = false,
    int LastProgressTurn = -1,
    double TargetProgressValue = -1,
    double RegionalProgressValue = -1,
    int[] ProgressAreas = null,
    bool NeedsSiegeReinforcement = false
) : AiLongTermPlan(Target, StartedTurn, LastProgressTurn)
{
    internal TacticalStrategicOperation Copy() => this with
    {
        Members = (int[])Members.Clone(),
        ProtectedAreas = (int[])ProtectedAreas.Clone(),
        IslandIds = (int[])IslandIds.Clone(),
        ProgressAreas = ProgressAreas == null ? null : (int[])ProgressAreas.Clone()
    };
    internal void Validate(int count)
    {
        bool Valid(int[] ids) => ids != null && ids.Length <= count && ids.All(id => id >= 0 && id < count);
        if (LastProgressTurn < -1 || LastProgressTurn > ReviewedTurn || !double.IsFinite(TargetProgressValue)
            || !double.IsFinite(RegionalProgressValue) || TargetProgressValue < -1 || RegionalProgressValue < -1
            || ProgressAreas != null && !Valid(ProgressAreas)) throw new InvalidDataException("Invalid strategic progress");
        if (Region < 0 || Anchor < 0 || Anchor >= count || Target < 0 || Target >= count || !Enum.IsDefined(Goal) || !Enum.IsDefined(Approach) || StartedTurn < 0
            || ReviewedTurn < StartedTurn || new[]
        {
            OwnPower,
            EnemyPower,
            Threat,
            Value
        }.Any(v => !double.IsFinite(v)) || OwnPower < 0 || EnemyPower < 0 || Threat < 0 || !Valid(Members) || !Valid(ProtectedAreas) || !Valid(IslandIds) || Reason == null || Reason.Length > 256)
            throw new InvalidDataException("Invalid strategic operation");
    }
}

internal sealed record TacticalEnemyProduction(
    int Country,
    int Area,
    TacticalFootholdOptions Options,
    int[] CooldownCards,
    int InitialCity = 0,
    int InitialIndustry = 0,
    int OccupierArmyId = -1
);
