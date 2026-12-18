namespace WC2.AI;

public enum AiSeaControlMode
{
    Nearshore, Oceanic, CriticalCoastDefense
}

/// <summary>Persistent geographic intent only. Ship assignments and matchup
/// forecasts are rebuilt from current units, never persisted as live unit keys.</summary>
public sealed record AiSeaControlObjective(int Region, AiSeaControlMode Mode, int[] HomeLand, int[] SeaAreas,
    int[] ApproachRoute, int LandingTarget = -1, double OwnPower = 0, double EnemyPower = 0)
{
    internal AiSeaControlObjective Copy() => this with
    {
        HomeLand = HomeLand.ToArray(),
        SeaAreas = SeaAreas.ToArray(),
        ApproachRoute = ApproachRoute.ToArray()
    };

    internal void Validate(int count)
    {
        bool Valid(int[] ids) => ids != null && ids.Length <= count && ids.All(id => id >= 0 && id < count);
        if (!Enum.IsDefined(Mode) || Region < 0 || Region >= count || !Valid(HomeLand) || HomeLand.Length == 0
            || !Valid(SeaAreas) || SeaAreas.Length == 0 || !Valid(ApproachRoute)
            || LandingTarget < -1 || LandingTarget >= count || !double.IsFinite(OwnPower) || OwnPower < 0
            || !double.IsFinite(EnemyPower) || EnemyPower < 0)
            throw new InvalidDataException("Invalid sea-control objective");
    }
}
