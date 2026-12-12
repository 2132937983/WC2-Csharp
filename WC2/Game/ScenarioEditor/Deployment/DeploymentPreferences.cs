using System.Text.Json;

namespace WC2.ScenarioEditor;

/// <summary>Local editor preferences, independent of scenario data and undo history.</summary>
public sealed class DeploymentPreferences
{
    public sealed class Defaults
    {
        public int Level
        {
            get; set;
        }
        public int Buffs
        {
            get; set;
        }
    }

    public int OrderVersion
    {
        get; set;
    }

    public void ResetOrder()
    {
        Order.Clear();
        OrderVersion = 1;
    }

    public List<string> Order { get; set; } = new();
    public Dictionary<string, Defaults> Units { get; set; } = new();

    public Defaults For(string unit)
    {
        if (!Units.TryGetValue(unit, out var value))
            Units[unit] = value = new();
        value.Level = Math.Clamp(value.Level, 0, MAX_ARMY_LEVEL);
        value.Buffs &= Enum.GetValues<ARMY_CARD>().Aggregate(0, (mask, buff) => mask | (1 << (int)buff));
        return value;
    }

    public static int SecondaryOrder(string type) => armydef_internal.TryResolveArmyTypeId(type, out int id) ? id : int.MaxValue;
    public string[] Sort(IEnumerable<string> units)
    {
        var definitions = CObjectDef.Instance().armyDefsById.Values.ToDictionary(a => a.name, StringComparer.OrdinalIgnoreCase);
        return units
            .OrderBy(n => Order.IndexOf(n) is int i && i >= 0 ? i : int.MaxValue)
            .ThenBy(n => definitions.TryGetValue(n, out var a) && a.IsNavy() ? 1 : 0)
            .ThenBy(n => definitions.TryGetValue(n, out var a) ? SecondaryOrder(a.armyType) : int.MaxValue)
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public void SetPrefix(IEnumerable<string> selected, IEnumerable<string> available)
    {
        var valid = available.ToHashSet(StringComparer.Ordinal);
        Order = selected.Where(valid.Contains).Distinct().ToList();
        OrderVersion = 1;
    }

    public void Move(string unit, int delta, IEnumerable<string> available)
    {
        var values = Sort(available).ToList();
        int index = values.IndexOf(unit);
        if (index < 0)
            return;
        int target = Math.Clamp(index + delta, 0, values.Count - 1);
        values.RemoveAt(index);
        values.Insert(target, unit);
        Order = values;
    }

    public static DeploymentPreferences Load()
    {
        try
        {
            var value = JsonSerializer.Deserialize<DeploymentPreferences>(File.ReadAllText(GetDocumentPath("editor-deployment.json"))) ?? new();
            value.Order ??= new();
            value.Units ??= new();
            // Old full-list snapshots encode the former alphabetical default, including carriers first.
            // Migrate order once; per-unit levels and buffs remain intact.
            if (value.OrderVersion < 1)
                value.ResetOrder();
            foreach (string key in value.Units.Where(p => p.Value == null).Select(p => p.Key).ToArray())
                value.Units.Remove(key);
            return value;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save()
    {
        OrderVersion = 1;
        string path = GetDocumentPath("editor-deployment.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path, true);
    }
}
