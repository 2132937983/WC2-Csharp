using System.Globalization;
using System.Xml.Linq;

namespace WC2.AI;

/// <summary>Effective policy values, copied into snapshots and save extensions.
/// Numeric knobs describe actual behaviour rather than hidden difficulty bonuses.</summary>
public sealed partial record AiPolicy
{
    public double CaptureMilliseconds { get; init; } = 2;
    public int CaptureItemsPerFrame { get; init; } = 4096;
    public int Workers { get; init; } = 2;
    public int SearchNodes { get; init; } = 2048;
    public int PlanningNodes { get; init; } = 65536;
    public int ZoneSize { get; init; } = 24;
    public int GarrisonValueThreshold { get; init; } = 80;
    public int OccupationThreatMode { get; init; } = 0;
    public int OccupationThreatRadius { get; init; } = 3;
    public int TransportLandSearchOffset { get; init; } = 2;
    public double MaritimeIncomeRatio { get; init; } = .8;
    public int OperationStallTurns { get; init; } = 4;
    public int MaxOperations { get; init; } = 8;
    public double SiegeAssaultRatio { get; init; } = 2.5;
    public double AdvanceStrengthRatio { get; init; } = 1.5;
    public double AdvanceLossTolerance { get; init; } = .85;
    public double AlliedSupportWeight { get; init; } = .75;
    public double AlliedEarlierSupportWeight { get; init; } = .85;
    public double BottleneckAssaultRatio { get; init; } = 1.2;
    public int SiegeMinimumAttackers { get; init; } = 3;
    public int MaxCardCandidates { get; init; } = 256;
    public int CardTargetsPerCategory { get; init; } = 32;
    public int CombatDepth { get; init; } = 3;
    public int CombatBeamWidth { get; init; } = 4;
    public int CombatBranches { get; init; } = 6;
    public int CombatUnits { get; init; } = 12;
    public int CombatPlanningNodes { get; init; } = 65536;
    public int CombatRecruitCandidates { get; init; } = 4;
    public double ReserveFraction { get; init; } = .25;
    public double EmergencyReserveFraction { get; init; } = 0;
    public double LossWeight { get; init; } = 1.3;
    public double RecoveryWeight { get; init; } = 1;
    public double ExtinctionBonus { get; init; } = 500;
    public double CostWeight { get; init; } = .35;
    public double RecruitAssaultWeight { get; init; } = 1;
    public double RecruitExpansionWeight { get; init; } = 1;
    public double RecruitDefenceWeight { get; init; } = 1;
    public double RecruitEncirclementWeight { get; init; } = 1;
    public double RecruitHarvestWeight { get; init; } = 1;
    public int RecruitHarvestEnemiesPerUnit { get; init; } = 5;
    public int RecruitHarvestEnemyIncrement { get; init; } = 1;
    public int RecruitHarvestRadius { get; init; } = 5;
    public int AirborneLandSearchOffset { get; init; } = 2;
    public double AirborneLossTolerance { get; init; } = .75;
    public int AirStrikesPerTarget { get; init; } = 2;
    public double ReinforcementShare { get; init; } = .40;
    public double ConstructionShare { get; init; } = .20;
    public double EnhancementShare { get; init; } = .20;
    public double FortificationShare { get; init; } = .15;
    public double StrikeShare { get; init; } = .20;

    public void Validate()
    {
        static void Range(double v, double min, double max, string name)
        {
            if (!double.IsFinite(v) || v < min || v > max)
                throw new InvalidDataException($"AI policy {name} must be in {min}..{max}");
        }
        ValidateOperationalPreferences();
        Range(CaptureMilliseconds, .1, 8, nameof(CaptureMilliseconds));
        Range(CaptureItemsPerFrame, 1, 16384, nameof(CaptureItemsPerFrame));
        Range(Workers, 1, 4, nameof(Workers));
        Range(SearchNodes, 32, 65536, nameof(SearchNodes));
        Range(PlanningNodes, 256, 1000000, nameof(PlanningNodes));
        Range(ZoneSize, 1, 256, nameof(ZoneSize));
        Range(GarrisonValueThreshold, 1, 100000, nameof(GarrisonValueThreshold));
        Range(OccupationThreatMode, 0, 1, nameof(OccupationThreatMode));
        Range(OccupationThreatRadius, 2, 3, nameof(OccupationThreatRadius));
        Range(TransportLandSearchOffset, 0, 100, nameof(TransportLandSearchOffset));
        Range(MaritimeIncomeRatio, .1, 10, nameof(MaritimeIncomeRatio));
        Range(OperationStallTurns, 1, 50, nameof(OperationStallTurns));
        Range(MaxOperations, 1, 64, nameof(MaxOperations));
        Range(SiegeAssaultRatio, 1.5, 10, nameof(SiegeAssaultRatio));
        Range(AdvanceStrengthRatio, 1, 10, nameof(AdvanceStrengthRatio));
        Range(AdvanceLossTolerance, .1, 1, nameof(AdvanceLossTolerance));
        Range(AlliedSupportWeight, 0, 1, nameof(AlliedSupportWeight));
        Range(AlliedEarlierSupportWeight, 0, 1, nameof(AlliedEarlierSupportWeight));
        Range(BottleneckAssaultRatio, 1, 10, nameof(BottleneckAssaultRatio));
        Range(SiegeMinimumAttackers, 2, 20, nameof(SiegeMinimumAttackers));
        Range(MaxCardCandidates, 5, 2048, nameof(MaxCardCandidates));
        Range(CardTargetsPerCategory, 4, 256, nameof(CardTargetsPerCategory));
        Range(CombatDepth, 0, 4, nameof(CombatDepth));
        Range(CombatBeamWidth, 1, 8, nameof(CombatBeamWidth));
        Range(CombatBranches, 1, 16, nameof(CombatBranches));
        Range(CombatUnits, 1, 32, nameof(CombatUnits));
        Range(CombatPlanningNodes, 128, 262144, nameof(CombatPlanningNodes));
        Range(CombatRecruitCandidates, 0, 8, nameof(CombatRecruitCandidates));
        Range(ReserveFraction, 0, 1, nameof(ReserveFraction));
        Range(EmergencyReserveFraction, 0, ReserveFraction, nameof(EmergencyReserveFraction));
        Range(LossWeight, 0, 10, nameof(LossWeight));
        Range(RecoveryWeight, 0, 10, nameof(RecoveryWeight));
        Range(ExtinctionBonus, 0, 100000, nameof(ExtinctionBonus));
        Range(CostWeight, 0, 100, nameof(CostWeight));
        foreach (double weight in new[] { RecruitAssaultWeight, RecruitExpansionWeight,
            RecruitDefenceWeight, RecruitEncirclementWeight, RecruitHarvestWeight }) Range(weight, 0, 10, "recruit task weight");
        Range(RecruitHarvestEnemiesPerUnit, 1, 1000, nameof(RecruitHarvestEnemiesPerUnit));
        Range(RecruitHarvestEnemyIncrement, 0, 1000, nameof(RecruitHarvestEnemyIncrement));
        Range(RecruitHarvestRadius, 1, 12, nameof(RecruitHarvestRadius));
        Range(AirborneLandSearchOffset, 0, 100, nameof(AirborneLandSearchOffset));
        Range(AirborneLossTolerance, .1, 1, nameof(AirborneLossTolerance));
        Range(AirStrikesPerTarget, 0, 20, nameof(AirStrikesPerTarget));
        foreach (double share in new[] { ReinforcementShare, ConstructionShare, EnhancementShare, FortificationShare, StrikeShare })
            Range(share, 0, 1, "budget share");
    }
}

public sealed record AiSelection(string Engine, AiPolicy Policy)
{
    public static AiSelection Legacy { get; } = new("legacy", new());
    public bool Tactical => Engine is "tactical-v1" or "tactical-v2" or "tactical-v3" or "tactical-v4" or "tactical-v5" or "tactical-v6";
    public bool PersistentPlanning => Engine is "tactical-v4" or "tactical-v5" or "tactical-v6";
    public bool AdaptivePlanning => Engine is "tactical-v5" or "tactical-v6";
    public bool OrganizedPlanning => Engine == "tactical-v6";
    public bool PostAttackPlanning => Engine is "tactical-v3" or "tactical-v4" or "tactical-v5" or "tactical-v6";

    /// <summary>Missing XML always selects legacy, including on imported old scenarios.</summary>
    public static AiSelection Read(XElement country, XElement battle, string scenarioPath)
    {
        string engine = ((string)country?.Attribute("ai-engine")
            ?? (string)battle?.Attribute("ai-engine") ?? "legacy").Trim().ToLowerInvariant();
        if (engine == "legacy") return Legacy;
        if (engine is not ("tactical-v1" or "tactical-v2" or "tactical-v3" or "tactical-v4" or "tactical-v5" or "tactical-v6")) throw new InvalidDataException($"Unknown AI engine: {engine}");
        string config = (string)country?.Attribute("ai-config") ?? (string)battle?.Attribute("ai-config");
        var policy = new AiPolicy();
        XElement root = country?.Element("ai-policy");
        if (root == null && !string.IsNullOrWhiteSpace(config))
        {
            string path = config.StartsWith("asset://") || config.StartsWith("user://") || Path.IsPathRooted(config)
                ? GetPath(config) : Path.Combine(Path.GetDirectoryName(GetPath(scenarioPath))!, config);
            root = XDocument.Load(path).Root ?? throw new InvalidDataException("Empty AI configuration");
        }
        if (root != null)
        {
            var values = typeof(AiPolicy).GetProperties().ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var attribute in root.Attributes())
            {
                string key = attribute.Name.LocalName.Replace("-", "");
                if (!values.TryGetValue(key, out var property))
                    throw new InvalidDataException($"Unknown AI policy field: {attribute.Name}");
                object value = property.PropertyType == typeof(int)
                    ? (object)int.Parse(attribute.Value, CultureInfo.InvariantCulture)
                    : double.Parse(attribute.Value, CultureInfo.InvariantCulture);
                property.SetValue(policy, value);
            }
        }
        policy.Validate();
        // v1 remains the one-action evaluator for comparison. Its infrastructure
        // is shared with v2, but a template cannot silently turn on v2's beam search.
        if (engine == "tactical-v1") policy = policy with { CombatDepth = 0 };
        return new(engine, policy);
    }
}
