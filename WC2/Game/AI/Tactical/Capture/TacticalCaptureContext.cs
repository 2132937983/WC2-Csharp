namespace WC2.AI;

/// <summary>Main-thread, turn-local identity table. Workers never receive this
/// object or its CArmy references. Stable keys let unchanged sectors retain plans.</summary>
internal sealed class TacticalCaptureContext
{
    internal readonly Dictionary<ArmyDef, ArmyDef> Definitions = new();
    internal readonly Dictionary<(CardDef Card, int Area, int Slot, int CommanderLevel),
        (TacticalArea Source, TacticalImprovement Result)> ImprovementPreviews = new();
    private readonly Dictionary<CArmy, int> keys = new();
    internal TacticalSnapshot Previous;
    internal readonly HashSet<int> SupportMoved = new();
    internal readonly Dictionary<(int Area, int Payload), (TacticalFootholdOptions Options, string Catalog,
        Dictionary<int, TacticalArea> Dependencies)> FootholdPreviews = new();
    internal readonly Dictionary<(int Area, int Mover), (TacticalArea Source, string Catalog,
        TacticalHarvestPreparation Preparation)> HarvestPreparationPreviews = new();

    internal int Key(CArmy army)
    {
        if (!keys.TryGetValue(army, out int key)) keys.Add(army, key = keys.Count);
        return key;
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
