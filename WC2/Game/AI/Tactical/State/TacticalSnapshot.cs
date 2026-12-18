namespace WC2.AI;

internal enum AiSpend
{
    Reinforcement, Construction, Enhancement, Fortification, Strike
}
internal enum AiAction
{
    Move, Attack, Front, Hold, Card
}

/// <summary>Worker-owned copied data. No live CArea/CArmy/CCountry, renderer or RNG
/// is reachable from this graph. Definitions are deep copies shared read-only by workers.</summary>
internal sealed record TacticalUnit(int Key, int Slot, ArmyDef Definition, int Hp, int MaxHp,
    int Movement, bool Active, int Cards, int Level, int AttackBonus, int Defence,
    int Recovery, double Value, float AirRadius, int AirBonus, ArmyDef Payload = null,
    int Morale = 0, int MoraleTurns = 0);

internal sealed record TacticalArea(int Id, int Owner, int Alliance, bool Enabled, bool Sea,
    bool Busy, float X, float Y, AREA_TYPE Type, INSTALLATION_TYPE Installation,
    int Recovery, int City, int Industry, int[] Neighbors, TacticalUnit[] Units, bool Spectator = false,
    int StrategicValue = 0);

internal sealed record TacticalCard(int Id, int Area, int Slot, int UnitKey, AiSpend Category,
    int Money, int Industry, int ArmyId, double Power, int Buff, int Healing,
    CONSTRUCTION_TYPE Construction, INSTALLATION_TYPE Installation, TacticalUnit Recruit = null,
    TacticalRecruitCost Followup = null, double EconomicGain = 0, double TaxGain = 0, double IndustryGain = 0,
    TacticalStrikeProfile Strike = null, TacticalImprovement Improvement = null,
    TacticalDeploymentProfile Deployment = null, TacticalRecruitmentOptions RecruitmentOptions = null,
    TacticalRecruitmentOptions LandingRecruitments = null, TacticalFootholdOptions Footholds = null,
    bool Repeatable = true, TacticalHealingProfile HealingProfile = null);

internal sealed record TacticalHealingProfile(int Amount, bool Percent, bool All)
{
    internal TacticalUnit Apply(TacticalUnit unit) => unit with
    {
        Hp = (int)Math.Min(unit.MaxHp, unit.Hp + (Percent ? (long)Amount * unit.MaxHp / 100 : Amount))
    };
}

internal sealed record TacticalFootholdOption(int MoveDestination, int Site, TacticalCard Build, TacticalRecruitmentOptions Recruits,
    TacticalCard[] BuildChain = null, TacticalCard[] AirOperations = null, int ProjectedCity = -1,
    int ProjectedIndustry = -1, double EconomicGain = 0)
{
    internal IReadOnlyList<TacticalCard> Builds => BuildChain ?? (Build == null ? [] : [Build]);
}

internal sealed class TacticalFootholdOptions(IEnumerable<TacticalFootholdOption> options) : IEquatable<TacticalFootholdOptions>
{
    internal readonly TacticalFootholdOption[] Options = options.ToArray();
    public bool Equals(TacticalFootholdOptions other) => other != null && Options.SequenceEqual(other.Options);
    public override bool Equals(object obj) => obj is TacticalFootholdOptions other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var option in Options)
            hash.Add(option);
        return hash.ToHashCode();
    }
}

internal sealed record TacticalAirportOption(TacticalCard Build, TacticalCard Operation);

internal sealed record TacticalExpeditionOptions(
    Dictionary<int, TacticalRecruitmentOptions> Ports, TacticalAirportOption[] Airports,
    Dictionary<int, TacticalFootholdOptions> Ground = null);

internal sealed record TacticalDeploymentProfile(bool Capture);

/// <summary>Capability changes independent of the mechanism that grants them.
/// The card adapter is currently one producer of these detached unit states.</summary>
internal sealed class TacticalImprovement(IEnumerable<TacticalUnit> units) : IEquatable<TacticalImprovement>
{
    private readonly TacticalUnit[] units = units.ToArray();
    internal IReadOnlyList<TacticalUnit> Units => Array.AsReadOnly(units);
    public bool Equals(TacticalImprovement other) => other != null && units.SequenceEqual(other.units);
    public override bool Equals(object obj) => obj is TacticalImprovement other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var unit in units)
            hash.Add(unit);
        return hash.ToHashCode();
    }
}

/// <summary>Resolved strike capability, independent of the card identifier or name.</summary>
internal sealed record TacticalStrikeProfile(int Payload, int MinAttack, int MaxAttack);

internal sealed record TacticalResourceDemand(double Money, double Industry);

internal sealed record TacticalRecruitCost(int CardId, int ArmyId, int Money, int Industry, double Power,
    TacticalUnit Recruit = null, bool Repeatable = true);

internal sealed class TacticalRecruitmentOptions : IEquatable<TacticalRecruitmentOptions>
{
    private readonly TacticalRecruitCost[] choices;
    private readonly IReadOnlyList<TacticalRecruitCost> view;
    internal TacticalRecruitmentOptions(IEnumerable<TacticalRecruitCost> choices)
    {
        this.choices = choices.ToArray();
        view = Array.AsReadOnly(this.choices);
    }
    internal IReadOnlyList<TacticalRecruitCost> Choices => view;
    public bool Equals(TacticalRecruitmentOptions other) => other != null && choices.SequenceEqual(other.choices);
    public override bool Equals(object obj) => obj is TacticalRecruitmentOptions other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var choice in choices)
            hash.Add(choice);
        return hash.ToHashCode();
    }
}

internal sealed record TacticalCountry(int Id, string Name, int Alliance, DEFEAT_TYPE Defeat,
    int MoneyIncome = 0, int IndustryIncome = 0, int Money = 0, int Industry = 0);

internal sealed record TacticalHarvestPreparation(int Area, int VacateUnitKey, TacticalFootholdOptions Options);

internal sealed record TacticalSnapshot(int Country, int Alliance, int Turn, long Revision,
    int Money, int Industry, AiPolicy Policy, TacticalArea[] Areas, TacticalCountry[] Countries,
    TacticalCard[] Cards, Dictionary<ushort, ushort> WeaponRates, int[] SupportMoved = null,
    TacticalCard[] TransportCards = null, int[] GarrisonReserved = null, TacticalResourceDemand ResourceDemand = null,
    int MoneyIncome = 0, int IndustryIncome = 0, TacticalObjectives Objectives = null, bool PostAttackPlanning = false,
    TacticalExpeditionOptions Expeditions = null, TacticalMaritimeCampaign Maritime = null,
    bool PersistentPlanning = false, AiCampaignState CampaignState = null, TacticalCampaignPlan Campaign = null,
    TacticalLandingCost[] LandingCosts = null, TacticalHarvestPreparation[] HarvestPreparations = null,
    bool AdaptivePlanning = false, TacticalOperationalPlan Operational = null,
    TacticalEnemyProduction[] EnemyProduction = null,
    Dictionary<int, TacticalFootholdOptions> ExpansionSites = null, TacticalTopologyIndex Topology = null,
    TacticalCard[] CoverRecruits = null, Dictionary<int, TacticalFootholdOptions> LocalProductionSites = null,
    int LandingArmorReferenceHp = 130, TacticalLandingAccess LandingAccess = null, TacticalMaritimeFunding MaritimeFunding = null,
    TacticalRecoveryOption[] RecoveryOptions = null, TacticalRecoveryReserve RecoveryReserve = null,
    TacticalLandingRegion LandingRegion = null);

internal sealed record TacticalRecoveryOption(TacticalCard Card, int ReadyIn);

internal sealed record TacticalProposal(AiAction Action, int Source, int Target, int Slot,
    int UnitKey, double Score, string Reason, TacticalCard Card = null, int Destination = -1,
    TacticalSequence Sequence = null, int EncirclementTarget = -1, bool ResolvesBlindSpot = false,
    bool MaritimePriority = false, int OperationPriority = 0, int ConvoyRendezvous = -1, bool CoordinatedConvoy = false,
    int FootholdTarget = -1, int NavalRegion = -1, bool PortOccupation = false);

/// <summary>A small, detached executable plan. Unit identity survives stack changes;
/// actual location, damage, movement and range are checked again after every action.</summary>
internal sealed record TacticalCommand(AiAction Action, int Source, int Target, int UnitKey,
    int Destination = -1, double ExpectedCounter = 0, double ExpectedDeath = 0, TacticalCard Card = null,
    bool Embarkation = false, int EncirclementTarget = -1, int ProducesUnitKey = -1,
    int ReviewRecruitTarget = -1, int FiringTarget = -1, bool RequiresSparseEnemyArea = false,
    int LandingBypassTarget = -1, bool RequiresEmbarkEscort = false);

/// <summary>Immutable value equality keeps deterministic/cached plans comparable.</summary>
internal sealed class TacticalSequence(IEnumerable<TacticalCommand> commands) : IEquatable<TacticalSequence>
{
    private readonly TacticalCommand[] commands = commands.ToArray();
    internal IReadOnlyList<TacticalCommand> Commands => Array.AsReadOnly(commands);
    public bool Equals(TacticalSequence other) => other != null && commands.SequenceEqual(other.commands);
    public override bool Equals(object obj) => obj is TacticalSequence other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var command in commands)
            hash.Add(command);
        return hash.ToHashCode();
    }
}

internal sealed record TacticalPlan(TacticalProposal[] Proposals, int Zones, int Visited,
    double Milliseconds, TacticalPlanningCache Cache = null, int ReusedZones = 0, int ReusedThreats = 0,
    AiCampaignState CampaignState = null, TacticalLandingRegion LandingRegion = null);

internal static class TacticalDefinitions
{
    internal static ArmyDef Copy(ArmyDef source)
    {
        ArmyCombatDamageRates Rates(ArmyCombatDamageRates r) => new()
        {
            unitTypes = new(r.unitTypes, StringComparer.OrdinalIgnoreCase),
            armyTypes = new(r.armyTypes, StringComparer.OrdinalIgnoreCase),
            armyIds = new(r.armyIds)
        };
        var c = source.combat;
        return new ArmyDef
        {
            id = source.id,
            name = source.name,
            unitType = source.unitType,
            armyType = source.armyType,
            hp = source.hp,
            movement = source.movement,
            minAttack = source.minAttack,
            maxAttack = source.maxAttack,
            weaponType = source.weaponType,
            armorType = source.armorType,
            isNavy = source.IsNavy(),
            combat = new ArmyCombatRules
            {
                attack = c.attack.Clone(),
                counter = c.counter.Clone(),
                traits = c.traits,
                movementRestoreAfterKill = c.movementRestoreAfterKill,
                constructionLevelDegrade = c.constructionLevelDegrade,
                constructionLevelDegradeChance = c.constructionLevelDegradeChance,
                attackDamageRates = Rates(c.attackDamageRates),
                counterDamageRates = Rates(c.counterDamageRates),
                receivedAttackDamageRates = Rates(c.receivedAttackDamageRates),
                receivedCounterDamageRates = Rates(c.receivedCounterDamageRates)
            }
        };
    }
}
