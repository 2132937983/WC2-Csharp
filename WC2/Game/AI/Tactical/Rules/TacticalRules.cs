namespace WC2.AI;

internal readonly record struct CombatForecast(double Damage, double Counter, double KillChance,
    double DeathChance, bool CanCounter);

/// <summary>Detached, RNG-free rules for planning. Actual execution always revalidates
/// through production movement/card/range rules on the main thread.</summary>
internal sealed class TacticalRules(TacticalSnapshot snapshot, CancellationToken cancellation,
    int workLimit = int.MaxValue, TacticalWorkBudget sharedBudget = null, TacticalReadSet reads = null,
    Func<bool> parentWork = null)
{
    private int remainingWork = workLimit;
    internal int WorkUsed
    {
        get; private set;
    }
    private readonly Dictionary<(int Source, long Key, ArmyDef Definition, float Radius), int[]> targetCache = new();
    private readonly Dictionary<(int Source, TacticalUnit Unit, bool NextTurn), Dictionary<int, (int Remaining, int First)>> routeCache = new();
    private readonly Dictionary<(TacticalArea Source, TacticalArea Target, TacticalUnit Actor, TacticalUnit Defender), CombatForecast> forecastCache = new();
    private readonly Dictionary<(int Target, int Origin), SiegeForces> siegeCache = new();
    private readonly Dictionary<(int Area, long Key, int CandidateHash), TacticalAttackCoverage> attackCoverageCache = new();
    private readonly Dictionary<int, TacticalThreatReverseIndex> threatReverseCache = new();
    private readonly Dictionary<(int Position, TacticalUnit Unit), (TacticalThreatCell Cell, int Work)> unitThreatCache = new();
    internal TacticalThreatCell UnitThreat(int position, TacticalUnit unit)
    {
        var key = (position, unit);
        if (unitThreatCache.TryGetValue(key, out var saved))
        {
            // Replay the logical charge: caching must not extend a bounded search.
            if (ChargeCachedWork(saved.Work)) return saved.Cell;
            if (parentWork == null && remainingWork >= saved.Work && sharedBudget?.CanSpend(saved.Work) == true)
            {
                for (int i = 0; i < saved.Work; i++)
                    TryWork();
                return saved.Cell;
            }
        }
        int before = WorkUsed;
        var result = TacticalThreatField.ForUnitUncached(this, position, unit);
        if (!Exhausted) unitThreatCache[key] = (result, WorkUsed - before);
        return result;
    }
    private readonly Dictionary<int, TacticalSiegeFacts> siegeFacts = new();
    private TacticalObjectives objectives;
    private TacticalDefeatIndex defeatIndex;
    private TacticalAttackOpportunity attackOpportunity;
    internal TacticalAttackCoverage AttackCoverage(TacticalArea source, TacticalUnit unit,
        IReadOnlySet<int> candidates)
    {
        int hash = 17;
        foreach (int id in candidates.Order()) hash = unchecked(hash * 31 + id);
        long identity = unit.Key;
        var key = (source.Id, identity, hash);
        if (attackCoverageCache.TryGetValue(key, out var saved)) return saved;
        var coverage = TacticalAttackCoverage.Build(this, source, unit, candidates);
        if (!Exhausted) attackCoverageCache[key] = coverage;
        return coverage;
    }
    internal TacticalThreatReverseIndex ThreatReverseIndex(IReadOnlySet<int> candidates)
    {
        int hash = 19;
        foreach (int id in candidates.Order()) hash = unchecked(hash * 31 + id);
        if (threatReverseCache.TryGetValue(hash, out var saved)) return saved;
        var index = TacticalThreatReverseIndex.Build(this, candidates);
        if (!Exhausted) threatReverseCache[hash] = index;
        return index;
    }
    internal double AttackOpportunity(TacticalArea target, CombatForecast forecast, bool occupied = false) =>
        (attackOpportunity ??= new(this)).Value(target, forecast, occupied);
    internal TacticalAttackComparison CompareAttack(TacticalArea target, CombatForecast forecast, bool occupied = false) =>
        (attackOpportunity ??= new(this)).Compare(target, forecast, occupied);
    private TacticalTopologyIndex topology;
    internal bool SoleLandObjective(TacticalArea target) => target.Id == (objectives ??=
        snapshot.Objectives is { } saved && saved.Matches(snapshot) ? saved : new(snapshot)).SoleLandTarget;
    internal bool Friendly(TacticalArea area)
    {
        reads?.Area(area.Id);
        return TacticalCoalition.Friendly(snapshot, area);
    }
    /// <summary>Native per-tile recovery capability. Callers use this adapter
    /// instead of inferring recovery from area type or construction IDs.</summary>
    internal int Recovery(TacticalArea area) => area?.Recovery ?? 0;
    internal SiegeForces Siege(TacticalArea target, int attackingFrom = -1)
    {
        var key = (target.Id, attackingFrom);
        if (siegeCache.TryGetValue(key, out var saved))
            return saved;
        var result = TacticalSiege.Assess(this, target, attackingFrom);
        if (!Exhausted)
            siegeCache[key] = result;
        return result;
    }
    internal bool Exhausted => remainingWork <= 0 || sharedBudget?.Exhausted == true;
    private bool Step()
    {
        cancellation.ThrowIfCancellationRequested();
        if (remainingWork-- > 0 && (sharedBudget?.Spend() ?? true) && (parentWork?.Invoke() ?? true))
        {
            WorkUsed++;
            return true;
        }
        remainingWork = 0;
        return false;
    }
    internal bool TryWork() => Step();
    internal CancellationToken Cancellation => cancellation;
    internal TacticalSiegeFacts SiegeFacts(TacticalArea target)
    {
        if (siegeFacts.TryGetValue(target.Id, out var facts))
            return facts;
        facts = TacticalSiege.BuildFacts(this, target);
        if (facts.Complete)
            siegeFacts[target.Id] = facts;
        return facts;
    }
    /// <summary>Only the root threat-budget owner may charge a cached result.
    /// Keep logical work identical so cache warmth cannot change search cutoff.</summary>
    internal bool ChargeCachedWork(int count)
    {
        cancellation.ThrowIfCancellationRequested();
        if (sharedBudget != null || parentWork != null || count < 0 || remainingWork < count)
            return false;
        remainingWork -= count;
        WorkUsed += count;
        return true;
    }
    internal TacticalSnapshot Snapshot => snapshot;
    internal TacticalReadSet Reads => reads;
    internal TacticalRules Project(TacticalSnapshot board) => new(board, cancellation, reads: reads, parentWork: TryWork);
    internal TacticalArea ReadArea(int id)
    {
        reads?.Area(id);
        return snapshot.Areas[id];
    }
    internal bool Hostile(TacticalArea area)
    {
        reads?.Area(area.Id);
        return !area.Spectator && area.Owner >= 0 && area.Alliance != snapshot.Alliance;
    }

    internal IEnumerable<(int Id, int Depth)> Distances(int source, int maxDepth, IReadOnlySet<int> within = null,
        bool coastalRings = false)
    {
        var seen = new HashSet<int> { source };
        var queue = new Queue<(int Id, int Depth)>();
        queue.Enqueue((source, 0));
        int visited = 0;
        while (queue.TryDequeue(out var node) && visited++ < snapshot.Policy.SearchNodes)
        {
            if (!Step())
                yield break;
            yield return node;
            if (node.Depth >= maxDepth)
                continue;
            reads?.Map(node.Id);
            foreach (int next in snapshot.Areas[node.Id].Neighbors)
            {
                reads?.Map(next);
                if (coastalRings && node.Depth > 0)
                {
                    reads?.Area(node.Id);
                    reads?.Area(next);
                    if (snapshot.Areas[node.Id].Sea != snapshot.Areas[next].Sea)
                        continue;
                }
                if ((within == null || within.Contains(next)) && snapshot.Areas[next].Enabled && seen.Add(next))
                    queue.Enqueue((next, node.Depth + 1));
            }
        }
    }

    internal IEnumerable<int> Targets(int source, TacticalUnit unit, IReadOnlySet<int> within = null, int[] orderedWithin = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (within != null)
            return EnumerateTargets(source, unit, within, orderedWithin);
        var key = (source, unit.Key, unit.Definition, unit.AirRadius);
        if (targetCache.TryGetValue(key, out var saved))
            return saved;
        var targets = EnumerateTargets(source, unit, null).ToArray();
        // Never memoize an incomplete range scan as a full target set.
        if (!Exhausted)
            targetCache[key] = targets;
        return targets;
    }

    private IEnumerable<int> EnumerateTargets(int source, TacticalUnit unit, IReadOnlySet<int> within, int[] orderedWithin = null)
    {
        var range = unit.Definition.combat.attack.range;
        if (range.shape == COMBAT_RANGE_CIRCLE)
        {
            var a = snapshot.Areas[source];
            reads?.Map(source);
            foreach (var target in within == null ? snapshot.Areas.AsEnumerable()
                : (orderedWithin?.AsEnumerable() ?? within.Order()).Select(id => snapshot.Areas[id]))
            {
                if (!Step())
                    yield break;
                reads?.Map(target.Id);
                if (CircleHits(a, target, unit))
                    yield return target.Id;
            }
        }
        else
        {
            int min = (int)Math.Ceiling(range.minRange / 1000d);
            int max = (int)Math.Ceiling(range.maxRange / 1000d);
            if (!range.maxInclusive && max >= range.maxRange / 1000d && max > 0)
                max--;
            foreach (var (id, depth) in Distances(source, max, within))
                if (depth > 0 && depth >= min)
                    yield return id;
        }
    }

    private static bool CircleHits(TacticalArea origin, TacticalArea target, TacticalUnit unit)
    {
        var range = unit.Definition.combat.attack.range;
        double min = range.minRange / 10d, max = range.radiusFromCountry ? unit.AirRadius : range.maxRange / 10d;
        double distance = Math.Sqrt(Math.Pow(origin.X - target.X, 2) + Math.Pow(origin.Y - target.Y, 2));
        return origin.Id != target.Id && target.Enabled && distance >= min
            && (range.maxInclusive ? distance <= max : distance < max);
    }

    /// <summary>Single-target range query sharing the exact targeting geometry.
    /// Avoid a full-map circle scan for each strategic recruitment path node.</summary>
    internal bool CanTarget(int source, TacticalUnit unit, int target)
    {
        if (unit.Definition.combat.attack.range.shape != COMBAT_RANGE_CIRCLE)
            return Targets(source, unit).Contains(target);
        if (!Step())
            return false;
        reads?.Map(source);
        reads?.Map(target);
        return CircleHits(snapshot.Areas[source], snapshot.Areas[target], unit);
    }

    internal bool CanEnter(TacticalArea target, TacticalUnit unit, int owner, int alliance)
    {
        reads?.Area(target.Id);
        if (!target.Enabled || target.Busy || target.Spectator || (target.Owner != owner && target.Units.Length > 0))
            return false;
        // AI action preference, currently always enabled; not a universal game
        // rule. Keep its behaviour here until the action-policy adapter is split.
        if (target.Owner >= 0 && target.Owner != owner && target.Alliance == alliance && !target.Sea)
            return false;
        bool navy = unit.Definition.IsNavy();
        if ((!target.Sea && navy) || (target.Sea && !navy && (unit.Cards & (1 << (int)CARRIER)) == 0))
            return false;
        int navies = target.Units.Count(u => u.Definition.IsNavy()) + (navy ? 1 : 0);
        int troops = target.Units.Length + 1 - navies;
        return target.Units.Length < AREA_RENDER_ARMY_LIMIT && navies <= AREA_NAVY_LIMIT
            && troops <= AREA_TROOP_LIMIT && !(navies == AREA_NAVY_LIMIT && troops > 0);
    }

    /// <summary>Inverse of Targets for firing-position planning. Circle ranges
    /// are symmetric; graph ranges traverse reversed edges, including directed
    /// map links, with the same minimum, maximum and inclusive-end rules.</summary>
    internal IEnumerable<int> FiringOrigins(int target, TacticalUnit unit)
    {
        var range = unit.Definition.combat.attack.range;
        if (range.shape == COMBAT_RANGE_CIRCLE)
        {
            foreach (int id in Targets(target, unit))
                yield return id;
            yield break;
        }
        int min = (int)Math.Ceiling(range.minRange / 1000d);
        int max = (int)Math.Ceiling(range.maxRange / 1000d);
        if (!range.maxInclusive && max >= range.maxRange / 1000d && max > 0)
            max--;
        var incoming = (topology ??= TacticalTopologyIndex.Resolve(snapshot, cancellation)).Incoming;
        var queue = new Queue<(int Id, int Depth)>();
        var seen = new HashSet<int> { target };
        queue.Enqueue((target, 0));
        int visited = 0;
        while (queue.TryDequeue(out var node) && visited++ < snapshot.Policy.SearchNodes)
        {
            if (!Step())
                yield break;
            if (node.Depth > 0 && node.Depth >= min)
                yield return node.Id;
            if (node.Depth >= max)
                continue;
            foreach (int previous in incoming[node.Id])
                if (snapshot.Areas[previous].Enabled && seen.Add(previous))
                    queue.Enqueue((previous, node.Depth + 1));
        }
    }

    internal Dictionary<int, (int Remaining, int First)> Reachable(TacticalArea source, TacticalUnit unit, bool nextTurn = false,
        IReadOnlySet<int> within = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (within != null)
            return CalculateReachable(source, unit, nextTurn, within);
        var key = (source.Id, unit, nextTurn);
        if (routeCache.TryGetValue(key, out var saved))
            return saved;
        var routes = CalculateReachable(source, unit, nextTurn, null);
        if (!Exhausted)
            routeCache[key] = routes;
        return routes;
    }

    private Dictionary<int, (int Remaining, int First)> CalculateReachable(TacticalArea source, TacticalUnit unit,
        bool nextTurn, IReadOnlySet<int> within)
    {
        reads?.Area(source.Id);
        int movement = nextTurn ? unit.Definition.movement : unit.Movement;
        var result = new Dictionary<int, (int Remaining, int First)> { [source.Id] = (movement, source.Id) };
        var queue = new PriorityQueue<int, int>();
        queue.Enqueue(source.Id, -movement);
        int visited = 0;
        while (queue.TryDequeue(out int id, out int cost) && visited++ < snapshot.Policy.SearchNodes)
        {
            if (!Step())
                break;
            if (result[id].Remaining != -cost || cost >= 0)
                continue;
            foreach (int next in snapshot.Areas[id].Neighbors)
            {
                if (within != null && !within.Contains(next))
                    continue;
                var target = snapshot.Areas[next];
                if (!CanEnter(target, unit, source.Owner, source.Alliance))
                    continue;
                int remaining = snapshot.Areas[id].Sea || target.Sea ? 0 : -cost - 1;
                if (result.TryGetValue(next, out var old) && old.Remaining >= remaining)
                    continue;
                result[next] = (remaining, id == source.Id ? next : result[id].First);
                if (remaining > 0)
                    queue.Enqueue(next, -remaining);
            }
        }
        return result;
    }

    internal static int Dice(int hp, int maximum)
    {
        return CombatDiceRules.Count(hp, maximum);
    }

    private static int Defence(TacticalArea area, TacticalUnit unit) => unit.Defence
        + (area.Installation is INSTALLATION_TYPE.FORT or INSTALLATION_TYPE.ENTRENCHMENT || area.Type == CAPITAL ? 1 : 0);

    private bool Counter(TacticalArea source, TacticalArea target, TacticalUnit actor, TacticalUnit defender)
    {
        var attack = actor.Definition.combat.attack;
        if (attack.mode == COMBAT_ATTACK_AIRSTRIKE)
            return false;
        var range = defender.Definition.combat.counter.range;
        double min = range.minRange, max = range.maxRange;
        if (target.Installation == FORT)
            max = Math.Max(1000, max);
        double distance = 0;
        if (range.shape == COMBAT_RANGE_CIRCLE)
        {
            min /= 10;
            max = range.radiusFromCountry ? defender.AirRadius : max / 10;
            if (attack.engagementMode == COMBAT_ENGAGEMENT_PROJECTILE)
                distance = Math.Sqrt(Math.Pow(source.X - target.X, 2) + Math.Pow(source.Y - target.Y, 2));
        }
        else if (attack.engagementMode == COMBAT_ENGAGEMENT_PROJECTILE)
        {
            int depth = source.Neighbors.Contains(target.Id) ? 1
                : Distances(source.Id, snapshot.Policy.SearchNodes)
                    .FirstOrDefault(p => p.Id == target.Id, (Id: -1, Depth: -1)).Depth;
            if (depth < 0)
                return false;
            distance = depth * 1000d;
            if (attack.range.shape != COMBAT_RANGE_CIRCLE)
                distance = Math.Min(distance, attack.range.radiusFromCountry ? actor.AirRadius * 10 : attack.range.maxRange);
        }
        return max >= min && distance >= min && (range.maxInclusive ? distance <= max : distance < max);
    }

    private double Rate(TacticalUnit source, TacticalUnit target, byte phase) =>
        GetCombatDamageRate(source.Definition.combat, target.Definition, phase)
        * GetReceivedCombatDamageRate(target.Definition.combat, source.Definition, phase)
        * GetWeaponArmorDamageRate(snapshot.WeaponRates, source.Definition.weaponType, target.Definition.armorType);

    /// <summary>Initial estimator uses bounded deterministic dice-sum quantiles. It shares
    /// production parameter/multiplier semantics but is an estimate, not an exact simulator
    /// for arbitrary future triggers. Fixed dice are evaluated exactly.</summary>
    private static (double Damage, double Kill) Estimate(TacticalUnit source, TacticalUnit target,
        int defence, double rate, bool radar)
    {
        if (double.IsPositiveInfinity(rate))
            return (target.Hp, 1);
        int dice = Dice(source.Hp, source.MaxHp);
        int receiverDice = Dice(target.Hp, target.MaxHp);
        double mean = dice * (source.Definition.minAttack + source.Definition.maxAttack) * .5;
        double variance = dice * (Math.Pow(source.Definition.maxAttack - source.Definition.minAttack + 1, 2) - 1) / 12;
        ReadOnlySpan<double> quantiles = [-1.64, -1.04, -.67, -.39, -.13, .13, .39, .67, 1.04, 1.64];
        double sum = 0, kills = 0;
        foreach (double quantile in quantiles)
        {
            double raw = Math.Clamp(Math.Round(mean + Math.Sqrt(Math.Max(0, variance)) * quantile),
                dice * source.Definition.minAttack, dice * source.Definition.maxAttack);
            int damage = (int)raw + dice * source.AttackBonus - receiverDice * defence;
            if (radar)
                damage /= 2;
            damage = Math.Max(1, (int)(damage * rate));
            sum += Math.Min(target.Hp, damage);
            if (damage >= target.Hp)
                kills++;
        }
        return (sum / quantiles.Length, kills / quantiles.Length);
    }

    /// <summary>Exact discrete dice-sum estimator for ordinary attacks.  The
    /// fast forecast above uses a bounded normal-quantile approximation; this
    /// path keeps the real integer attack distribution and is available to
    /// threat fields and multi-unit projections without consuming gameplay RNG.
    /// </summary>
    internal static (double Damage, double Kill) EstimateDiscrete(TacticalUnit source,
        TacticalUnit target, int defence, double rate, bool radar)
    {
        if (double.IsPositiveInfinity(rate))
            return (target.Hp, 1);
        int dice = Dice(source.Hp, source.MaxHp);
        if (dice <= 0) return (0, 0);
        var distribution = new Dictionary<int, double> { [0] = 1 };
        int faces = Math.Max(1, source.Definition.maxAttack - source.Definition.minAttack + 1);
        for (int roll = 0; roll < dice; roll++)
        {
            var next = new Dictionary<int, double>();
            foreach (var (sum, probability) in distribution)
                for (int face = source.Definition.minAttack; face <= source.Definition.maxAttack; face++)
                    next[sum + face] = next.GetValueOrDefault(sum + face) + probability / faces;
            distribution = next;
        }
        double damage = 0, kills = 0;
        foreach (var (sum, probability) in distribution)
        {
            int value = sum + dice * source.AttackBonus - Dice(target.Hp, target.MaxHp) * defence;
            if (radar) value /= 2;
            value = Math.Max(1, (int)(value * rate));
            damage += Math.Min(target.Hp, value) * probability;
            if (value >= target.Hp) kills += probability;
        }
        return (damage, kills);
    }

    internal CombatForecast Forecast(TacticalArea source, TacticalArea target, TacticalUnit actor, TacticalUnit defender)
    {
        cancellation.ThrowIfCancellationRequested();
        reads?.Area(source.Id);
        reads?.Area(target.Id);
        var key = (source, target, actor, defender);
        if (forecastCache.TryGetValue(key, out var saved))
            return saved;
        var forecast = CalculateForecast(source, target, actor, defender);
        if (!Exhausted)
            forecastCache[key] = forecast;
        return forecast;
    }

    private CombatForecast CalculateForecast(TacticalArea source, TacticalArea target, TacticalUnit actor, TacticalUnit defender)
    {
        reads?.Area(source.Id);
        reads?.Area(target.Id);
        var attack = actor.Definition.combat.attack;
        if (attack.mode == COMBAT_ATTACK_AIRSTRIKE)
        {
            if (actor.Payload == null)
                return new(0, 0, 0, 0, false);
            if (actor.Payload.armyType == "nuclearbomb")
                return new(defender.Hp, 0, 1, 0, false);
            double factor = target.Installation == ANTIAIRCRAFT ? 1.5 : target.Installation == RADAR ? 2.5 : 5;
            double min = (actor.Payload.minAttack + actor.AirBonus) * factor;
            double max = (actor.Payload.maxAttack + actor.AirBonus) * factor;
            double chance = max == min ? (min >= defender.Hp ? 1 : 0)
                : Math.Clamp((max - defender.Hp) / Math.Max(1, max - min), 0, 1);
            return new(Math.Min(defender.Hp, (min + max) * .5), 0, chance, 0, false);
        }
        bool counter = Counter(source, target, actor, defender);
        bool radar = target.Installation == RADAR && attack.engagementMode != COMBAT_ENGAGEMENT_CLOSE
            && attack.range.maxRange >= 1000;
        var dealt = Estimate(actor, defender, Defence(target, defender), Rate(actor, defender, COMBAT_DAMAGE_ATTACK), radar);
        var received = counter ? Estimate(defender, actor, Defence(source, actor), Rate(defender, actor, COMBAT_DAMAGE_COUNTER), false) : default;
        // A fort's extra retaliation retains the same attacker/defender roles.
        // Forecast it only when both survive the primary exchange, using their
        // reduced dice. It is another counter packet, not a second enemy attack.
        if (counter && target.Installation == FORT
            && (actor.Definition.combat.traits & ARMY_COMBAT_TRAIT_RECV_FORT_SECOND_COUNTER) != 0
            && dealt.Kill < 1 && received.Kill < 1)
        {
            var remainingActor = actor with
            {
                Hp = Math.Max(1, actor.Hp - (int)Math.Round(received.Damage))
            };
            var remainingDefender = defender with
            {
                Hp = Math.Max(1, defender.Hp - (int)Math.Round(dealt.Damage))
            };
            var extra = Estimate(remainingDefender, remainingActor, Defence(source, actor),
                Rate(defender, actor, COMBAT_DAMAGE_COUNTER), false);
            double survives = (1 - dealt.Kill) * (1 - received.Kill);
            received = (Math.Min(actor.Hp, received.Damage + extra.Damage * survives),
                Math.Min(1, received.Kill + extra.Kill * survives));
        }
        return new(dealt.Damage, received.Damage, dealt.Kill, received.Kill, counter);
    }

    internal bool WouldEliminate(TacticalArea target, bool occupied)
    {
        return (defeatIndex ??= new(snapshot)).AfterClear(target, occupied);
    }
}
