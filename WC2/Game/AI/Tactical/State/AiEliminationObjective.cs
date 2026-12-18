namespace WC2.AI;

/// <summary>Stable country identity and the latest rule-derived requirements.
/// Requirements are refreshed from the world, never a fixed conquest checklist.</summary>
public sealed record AiEliminationObjective(string Country, DEFEAT_TYPE Defeat, int[] CriticalAreas)
{
    internal string Key => "eliminate/" + (Country.Length <= 54 ? Country
        : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Country)))[..32]);
    internal AiEliminationObjective Copy() => this with { CriticalAreas = CriticalAreas.ToArray() };
    internal void Validate(int count)
    {
        if (string.IsNullOrWhiteSpace(Country) || Country.Length > 128 || !Enum.IsDefined(Defeat)
            || CriticalAreas == null || CriticalAreas.Length == 0 || CriticalAreas.Length > count
            || CriticalAreas.Any(id => id < 0 || id >= count) || CriticalAreas.Distinct().Count() != CriticalAreas.Length)
            throw new InvalidDataException("Invalid elimination objective");
    }
}
