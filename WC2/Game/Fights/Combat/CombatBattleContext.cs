namespace WC2;

/// <summary>Snapshot values needed after the attacking unit dies or its area changes owner.</summary>
public sealed record CombatAttackRules(uint Traits, int ConstructionDamage, int ConstructionChance,
    int KillMovementRefund, int MaximumMovement)
{
    public static CombatAttackRules Capture(CArmy unit)
    {
        var rules = unit.basicAbilities.combat;
        return new(rules.traits, rules.constructionLevelDegrade, rules.constructionLevelDegradeChance,
            rules.movementRestoreAfterKill, unit.basicAbilities.movement);
    }
}

/// <summary>One root command owns all exchanges, damage facts and deferred battle settlement.</summary>
public sealed class CombatBattleContext
{
    private readonly List<CombatDamageResult> damage = new();
    private readonly List<CombatPhaseRecord> phases = new();
    private readonly Queue<CombatAdditionalAttack> additional = new();
    private int nextDamageId;
    private int queuedCount;
    public Guid Id { get; } = Guid.NewGuid();
    public CArmy Actor { get; }
    public CCountry ActorCountry { get; }
    public CArea SourceArea { get; }
    public CArea TargetArea { get; }
    public int StartingMovement { get; }
    public CombatAttackRules ActorRules { get; internal set; }
    public IReadOnlyList<CombatDamageResult> Damage => damage;
    public IReadOnlyList<CombatPhaseRecord> Phases => phases;
    public bool IsCompleted { get; internal set; }
    public bool IsSettling { get; internal set; }
    public int ExchangeCount { get; internal set; }
    public bool ActorHadKill => damage.Any(d => d.Killed && ReferenceEquals(d.Context.Source, Actor));
    public bool DidAdvanceIntoTarget { get; internal set; }
    public int AttackMovementSpent { get; internal set; }
    public int MovementRefunded { get; internal set; }
    public int OccupationMovementSpent { get; internal set; }
    public int AdditionalMovementSpent { get; internal set; }

    /// <summary>Compatibility default: non-refunding units already paid their advance
    /// in the old attack cost. Refunding units account for the separate advance explicitly.</summary>
    public int AdditionalOccupationCost { get; set; }

    internal CombatBattleContext(CArea source, CArea target, CArmy actor)
    {
        SourceArea = source; TargetArea = target;
        Actor = actor; ActorCountry = actor.country;
        StartingMovement = actor.movement;
        ActorRules = CombatAttackRules.Capture(actor);
        AdditionalOccupationCost = ActorRules.KillMovementRefund > 0 ? 1 : 0;
    }

    public void QueueAttack(CombatAdditionalAttack attack)
    {
        ArgumentNullException.ThrowIfNull(attack);
        if (attack.SourceArea == null || attack.TargetArea == null || attack.Source?.basicAbilities == null
            || attack.Target?.basicAbilities == null || attack.Source == attack.Target || attack.MovementCost < 0)
            throw new ArgumentException("Additional attacks need distinct locked units and a nonnegative cost.", nameof(attack));
        if (attack.Kind != CombatDamageKind.FortCounter && attack.Source.basicAbilities.combat.attack.mode == COMBAT_ATTACK_AIRSTRIKE)
            throw new ArgumentException("Unit air strikes use the separate air-mission path in this migration.", nameof(attack));
        if (IsSettling || IsCompleted)
            throw new InvalidOperationException("Cannot append attacks after battle settlement begins.");
        if (attack.Kind is CombatDamageKind.Attack or CombatDamageKind.Counter)
            throw new ArgumentException("A later action must have an additional-attack kind.", nameof(attack));
        if (++queuedCount > 64)
            throw new InvalidOperationException("Combat additional-attack limit exceeded.");
        additional.Enqueue(attack);
    }

    internal bool TryDequeue(out CombatAdditionalAttack attack) => additional.TryDequeue(out attack);
    internal int NextDamageId() => nextDamageId++;
    internal void AddDamage(CombatDamageResult result) => damage.Add(result);
    internal void RecordPhase(CombatPhase phase, int? damageId = null) => phases.Add(new(phase, damageId));
}

internal sealed class CombatExchange
{
    public required int Index;
    public required CArea SourceArea, TargetArea;
    public required CArmy Source, Target;
    public required CCountry SourceCountry, TargetCountry;
    public required CombatAttackRules Rules;
    public required CombatDamageKind Kind;
    public bool AllowCounter, AllowFurtherAttacks;
    public bool CounterOccurred;
    public required CombatDamageContext Attack;
    public CombatDamageContext Counter;
    public int AttackDamage, CounterDamage;
    public bool SourceKilled, TargetKilled;
}
