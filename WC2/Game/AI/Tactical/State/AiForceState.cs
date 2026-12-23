namespace WC2.AI;

public enum AiForceRole { Garrison, Defense, Attack, Landing, SeaControl, Recovery }
public enum AiForceCooperationStatus { Proposed, Accepted, Deferred, Declined, Expired }
public sealed record AiForceCooperationRequest(string Key, int FromCountry, long FromCluster,
    int ToCountry, int Target, string Purpose, double OfferedPower, double RequiredPower,
    int CreatedTurn, int ExpiresTurn, AiForceCooperationStatus Status = AiForceCooperationStatus.Proposed);

/// <summary>Persistent command ownership, independent of any particular plan.
/// Members are real unit instance IDs, never stack slots or unit definitions.</summary>
public sealed record AiForceCluster(long Id, AiForceRole Role, int Home, int Anchor, int Target,
    string Task, int CreatedTurn, int ChangedTurn, long[] Units, string Reason, string[] SupportingTasks = null,
    string[] PlanKeys = null, double Priority = 0, int GuardAnchor = -1, int[] Areas = null,
    int[] ProtectedAreas = null, int DepartureCoast = -1);

public sealed record AiForceTheater(int Home, int[] Areas, long[] Clusters);

/// <summary>A local army is formed from actual colocated units before missions
/// are selected. Its identity survives movement; a physical split creates children.</summary>
public sealed record AiForceArmy(long Id, int Anchor, int CreatedTurn, long[] Units);

public sealed record AiForceState
{
    public long NextId { get; init; } = 1;
    public long NextArmyId { get; init; } = 1;
    public AiForceArmy[] Armies { get; init; } = [];
    public int ReviewedTurn { get; init; } = -1;
    public string TaskSignature { get; init; } = "";
    public AiForceCluster[] Clusters { get; init; } = [];
    public AiForceTheater[] Theaters { get; init; } = [];
    public AiForceCooperationRequest[] Cooperation { get; init; } = [];

    internal AiForceState Copy() => this with
    {
        Armies = Armies.Select(a => a with { Units = a.Units.ToArray() }).ToArray(),
        Clusters = Clusters.Select(c => c with { Units = c.Units.ToArray(), SupportingTasks = c.SupportingTasks?.ToArray(),
            PlanKeys = c.PlanKeys?.ToArray(), Areas = c.Areas?.ToArray(), ProtectedAreas = c.ProtectedAreas?.ToArray() }).ToArray(),
        Theaters = Theaters.Select(t => t with { Areas = t.Areas.ToArray(), Clusters = t.Clusters.ToArray() }).ToArray(),
        Cooperation = Cooperation.ToArray()
    };

    internal void Validate(int count)
    {
        bool Area(int id) => id >= 0 && id < count;
        if (NextArmyId <= 0 || Armies == null || Armies.Any(a => a == null || a.Id <= 0 || a.Id >= NextArmyId
                || !Area(a.Anchor) || a.CreatedTurn < 0 || a.Units == null || a.Units.Length == 0 || a.Units.Any(id => id <= 0))
            || Armies.Select(a => a.Id).Distinct().Count() != Armies.Length
            || Armies.SelectMany(a => a.Units).Distinct().Count() != Armies.Sum(a => a.Units.Length))
            throw new InvalidDataException("Invalid local army formation");
        if (NextId <= 0 || ReviewedTurn < -1 || TaskSignature == null || TaskSignature.Length > 65536
            || Clusters == null || Theaters == null || Clusters.Length > count * 8L + 128 || Theaters.Length > count
            || Clusters.Any(c => c == null || c.Id <= 0 || c.Id >= NextId || !Enum.IsDefined(c.Role)
                || !Area(c.Home) || !Area(c.Anchor) || !Area(c.Target) || c.Task == null || c.Task.Length > 128
                || c.CreatedTurn < 0 || c.ChangedTurn < c.CreatedTurn || c.Units == null
                || c.GuardAnchor < -1 || c.GuardAnchor >= count || c.Areas != null && c.Areas.Any(id => !Area(id))
                || c.DepartureCoast < -1 || c.DepartureCoast >= count
                || c.ProtectedAreas != null && c.ProtectedAreas.Any(id => !Area(id))
                || c.Units.Any(id => id <= 0) || c.Reason == null || c.Reason.Length > 256)
            || Clusters.Any(c => c.SupportingTasks != null && (c.SupportingTasks.Length > 128
                || c.SupportingTasks.Any(t => string.IsNullOrEmpty(t) || t.Length > 128 || t == c.Task)
                || c.SupportingTasks.Distinct(StringComparer.Ordinal).Count() != c.SupportingTasks.Length))
            || Clusters.Any(c => c.PlanKeys != null && (c.PlanKeys.Length > 128
                || c.PlanKeys.Any(t => string.IsNullOrEmpty(t) || t.Length > 128)
                || c.PlanKeys.Distinct(StringComparer.Ordinal).Count() != c.PlanKeys.Length))
            || Clusters.Select(c => c.Id).Distinct().Count() != Clusters.Length
            || Clusters.SelectMany(c => c.Units).Distinct().Count() != Clusters.Sum(c => c.Units.Length)
            || Cooperation == null || Cooperation.Length > 256 || Cooperation.Any(r => r == null
                || string.IsNullOrWhiteSpace(r.Key) || r.Key.Length > 128 || r.FromCountry < 0 || r.ToCountry < 0
                || !Area(r.Target) || r.FromCluster <= 0 || r.CreatedTurn < 0 || r.ExpiresTurn < r.CreatedTurn
                || !Enum.IsDefined(r.Status) || r.Purpose == null || r.Purpose.Length > 128
                || !double.IsFinite(r.OfferedPower) || !double.IsFinite(r.RequiredPower)
                || r.OfferedPower < 0 || r.RequiredPower < 0)
            || Cooperation.Select(r => r.Key).Distinct(StringComparer.Ordinal).Count() != Cooperation.Length)
            throw new InvalidDataException("Invalid force command ownership");
        var ids = Clusters.Select(c => c.Id).ToHashSet();
        if (Theaters.Any(t => t == null || !Area(t.Home) || t.Areas == null || t.Areas.Any(id => !Area(id))
            || t.Clusters == null || t.Clusters.Any(id => !ids.Contains(id)))
            || Theaters.Select(t => t.Home).Distinct().Count() != Theaters.Length
            || Theaters.SelectMany(t => t.Clusters).Distinct().Count() != Theaters.Sum(t => t.Clusters.Length)
            || Theaters.Any(t => t.Clusters.Any(id => Clusters.First(c => c.Id == id).Home != t.Home)))
            throw new InvalidDataException("Invalid force theaters");
    }
}
