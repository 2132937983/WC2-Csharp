namespace WC2.AI;

/// <summary>Main-thread capture caches. Real unit keys are their persistent
/// instance IDs; capture no longer assigns or remaps turn-local identities.
/// Workers never receive this object or its live references.</summary>
internal sealed class TacticalCaptureContext
{
    internal readonly Dictionary<ArmyDef, ArmyDef> Definitions = new();
    internal readonly Dictionary<(CardDef Card, int Area, int Slot, int CommanderLevel),
        (TacticalArea Source, TacticalImprovement Result)> ImprovementPreviews = new();
    internal TacticalSnapshot Previous;
    internal readonly HashSet<long> SupportMoved = new();
    internal readonly Dictionary<(int Area, int Payload), (TacticalFootholdOptions Options, string Catalog,
        Dictionary<int, TacticalArea> Dependencies)> FootholdPreviews = new();
    internal readonly Dictionary<(int Area, long Mover), (TacticalArea Source, string Catalog,
        TacticalHarvestPreparation Preparation)> HarvestPreparationPreviews = new();

    internal long Key(CArmy army)
    {
        if (army.instanceId <= 0) army.instanceId = ArmyInstanceIds.Allocate();
        return army.instanceId;
    }

    internal TacticalArea Reuse(TacticalArea area)
    {
        var previous = Previous;
        if (previous == null || area.Id >= previous.Areas.Length) return area;
        var old = previous.Areas[area.Id];
        if (!old.Units.SequenceEqual(area.Units) || !old.Neighbors.SequenceEqual(area.Neighbors)) return area;
        return old == area with { Units = old.Units, Neighbors = old.Neighbors } ? old : area;
    }
}
