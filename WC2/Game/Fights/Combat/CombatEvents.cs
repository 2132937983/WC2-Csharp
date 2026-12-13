namespace WC2;

public enum CombatPhase { BeforeBattle, BeforeDamage, AfterDamage, AfterBattle }
public enum CombatDamageKind { Attack, Counter, AdditionalAttack, FortCounter }

/// <summary>Four separate extension points. BeforeDamage runs before reading combat stats;
/// AfterDamage sees committed HP and confirmed deaths; AfterBattle fires once for the root action.</summary>
public sealed class CombatHooks
{
    public event Action<CombatBattleContext> BeforeBattle;
    public event Action<CombatDamageContext> BeforeDamage;
    public event Action<CombatDamageResult> AfterDamage;
    public event Action<CombatBattleContext> AfterBattle;

    internal void FireBeforeBattle(CombatBattleContext battle)
    {
        battle.RecordPhase(CombatPhase.BeforeBattle);
        BeforeBattle?.Invoke(battle);
    }

    internal void FireBeforeDamage(CombatDamageContext damage)
    {
        damage.Battle.RecordPhase(CombatPhase.BeforeDamage, damage.Id);
        BeforeDamage?.Invoke(damage);
    }

    internal void FireAfterDamage(CombatDamageResult result)
    {
        result.Context.Battle.RecordPhase(CombatPhase.AfterDamage, result.Context.Id);
        AfterDamage?.Invoke(result);
    }

    internal void FireAfterBattle(CombatBattleContext battle)
    {
        battle.RecordPhase(CombatPhase.AfterBattle);
        AfterBattle?.Invoke(battle);
    }
}

/// <summary>Temporary, per-damage adjustments. Modifiers never edit shared ArmyDef objects.</summary>
public sealed class CombatDamageContext
{
    public CombatBattleContext Battle { get; }
    public int Id { get; }
    public int ExchangeIndex { get; }
    public CombatDamageKind Kind { get; }
    public CArmy Source { get; }
    public CArmy Target { get; }
    public CCountry SourceCountry { get; }
    public CCountry TargetCountry { get; }
    public CArea SourceArea { get; }
    public CArea TargetArea { get; }
    public int ExtraAttack { get; set; }
    public int ExtraDefence { get; set; }
    public float DamageMultiplier { get; set; } = 1;
    public bool AllowsFurtherAttacks { get; internal set; }

    internal CombatDamageContext(CombatBattleContext battle, int exchangeIndex, CombatDamageKind kind,
        CArmy source, CArmy target, CArea sourceArea, CArea targetArea)
    {
        Battle = battle;
        Id = battle.NextDamageId();
        ExchangeIndex = exchangeIndex;
        Kind = kind;
        Source = source; Target = target;
        SourceCountry = source.country; TargetCountry = target.country;
        SourceArea = sourceArea; TargetArea = targetArea;
    }
}

/// <summary>Immutable damage fact; retains the original units after death or stack changes.</summary>
public sealed record CombatDamageResult(CombatDamageContext Context, int CalculatedDamage,
    int ActualDamage, int HpBefore, int HpAfter, bool Killed);

public sealed record CombatPhaseRecord(CombatPhase Phase, int? DamageId);

/// <summary>An explicit later attack, not the counter damage belonging to an exchange.
/// Unit references are locked; a dead/replaced target is never silently retargeted.
/// FortCounter retains the original attacker as Source and defender as Target;
/// it adds only defender-to-attacker counter damage without reversing battle roles.</summary>
public sealed record CombatAdditionalAttack(CArea SourceArea, CArea TargetArea, CArmy Source, CArmy Target,
    CombatDamageKind Kind = CombatDamageKind.AdditionalAttack, bool AllowCounter = false,
    bool AllowFurtherAttacks = false, int MovementCost = 0);
