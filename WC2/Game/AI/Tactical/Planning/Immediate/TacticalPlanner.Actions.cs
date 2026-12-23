namespace WC2.AI;

/// <summary>Generate legal single-unit move/fire alternatives from the shared facts.</summary>
internal static partial class TacticalPlanner
{
    private static IEnumerable<TacticalProposal> UnitPlans(TacticalRules rules, TacticalArea source,
        TacticalUnit unit, double[] pressure, int[] enemyDistance, double[] reinforcement, bool reserved,
        TacticalFrontlineAdvance advance)
    {
        var s = rules.Snapshot;
        if (TacticalTransportPlanner.PassengerAtSea(source, unit)
            && !TacticalTransportPlanner.CanFightLanding(rules, source, unit))
        {
            yield return new(AiAction.Hold, source.Id, source.Id, unit.Slot, unit.Key, 1,
                "await a legal hostile landing route");
            yield break;
        }
        double recovery = Math.Min(unit.MaxHp - unit.Hp, source.Recovery) * s.Policy.RecoveryWeight;
        bool assignedActiveTask = s.Organization?.State.Clusters.Any(c =>
            c.Task.Length > 0 && c.Units.Contains(unit.Key)) == true;
        // A lone unit on a safe island/coast is not a continental garrison
        // obligation. It may join an assigned operation, while inland lone
        // guards keep the ordinary breakthrough protection.
        bool safeIsolatedCoast = source.Sea == false
            && source.Neighbors.Any(id => s.Areas[id].Sea)
            && pressure[source.Id] <= 0
            && !TacticalFrontline.Contact(s, source)
            && !source.Neighbors.Select(id => s.Areas[id]).Where(a => a.Sea
                    && a.Owner >= 0 && a.Alliance != s.Alliance)
                .SelectMany(a => a.Units).Any(u => u.Hp > 0 && u.Definition.IsNavy());
        var enemies = TacticalPositioning.ContactEnemies(rules, source);
        bool favorableFire = false;
        var sourceTargets = rules.Targets(source.Id, unit).ToHashSet();
        yield return new(AiAction.Hold, source.Id, source.Id, unit.Slot, unit.Key, 1 + recovery, "preserve recovery / guard");
        // Evaluate fire before route searches can exhaust the sector's quota.
        // A useful shot reserves this unit for combat rather than empty land or
        // a different sector. Other idle units remain free to expand.
        foreach (var proposal in FirePlans(source, unit.Movement, source.Id)) yield return proposal;
        bool safeReserve = enemies.Length == 0 && pressure[source.Id] == 0
            && TacticalExpansion.QuietNeighborhood(rules, source);
        var reachable = rules.Reachable(source, unit);
        foreach (var (origin, path) in reachable)
        {
            if (origin == source.Id) continue;
            var position = rules.ReadArea(origin);
            // A transport-capable land unit must not bypass coastal-mission
            // planning through ordinary sea occupation or reinforcement scores.
            if (!source.Sea && position.Sea && !unit.Definition.IsNavy()) continue;
            double encirclement = TacticalEncirclement.MoveValue(s, source, position, unit, rules.Reads);
            bool capture = position.Owner != s.Country;
            if (capture && TacticalCaptureRaid.Plan(rules, source, position, unit, path.Remaining, path.First,
                Math.Max(0, pressure[origin] - pressure[source.Id])) is { } raid) yield return raid;
            bool openFront = false;
            bool opensFire = false;
            bool safeAdjacentCapture = false;
            // A regional attack is also a territorial objective. When its
            // selected hostile tile is empty, the normal contact heuristic
            // used to reject the move because it did not immediately open a
            // firing lane. Let the assigned operation authorize that direct
            // occupation, subject to the same endpoint risk forecast.
            var regional = s.AdaptivePlanning
                ? s.Operational?.ForArea(source.Id)
                    ?? s.Operational?.Operations.FirstOrDefault(o => !o.Maritime
                        && o.Goal is StrategicGoal.Capture or StrategicGoal.ExpandAdvantage
                        && o.Target == origin && o.Members.Contains(source.Id))
                : null;
            bool regionalAdvance = capture
                && regional is { Goal: StrategicGoal.Capture or StrategicGoal.ExpandAdvantage }
                && regional.Target == origin;
            OccupationRisk risk = default;
            if (capture)
            {
                // Open a firing lane even while already in contact. This is
                // separate from an idle support move or a remote cheap target.
                openFront = rules.Targets(origin, unit).Any(id =>
                {
                    var enemy = rules.ReadArea(id);
                    return rules.Hostile(enemy) && enemy.Units.Length > 0
                        && !sourceTargets.Contains(id);
                });
                opensFire = openFront;
                bool adjacentLand = s.PersistentPlanning && !source.Sea && !position.Sea
                    && source.Neighbors.Contains(origin) && position.Units.Length == 0;
                // A multi-step move may cross a ranged firing band and finish
                // inside its minimum range. Assess the endpoint, not its first hop.
                // The forecast still includes an enemy retreat-and-fire if legal.
                bool blindSpotApproach = s.AdaptivePlanning && !position.Sea && position.Neighbors
                    .Select(rules.ReadArea).Any(a => rules.Hostile(a) && a.Units.Any(u =>
                        u.Definition.combat.attack.range.minRange > 0
                        && !rules.CanTarget(a.Id, u with { Active = true,
                            Movement = TacticalUnitStrength.MaximumMovement(u) }, position.Id)));
                if (openFront || adjacentLand || blindSpotApproach || regionalAdvance) risk = TacticalOccupation.Assess(rules, source, position,
                    unit with { Movement = path.Remaining });
                safeAdjacentCapture = adjacentLand && risk.Complete
                    && risk.Damage < unit.Hp * s.Policy.AdvanceLossTolerance;
                regionalAdvance &= (position.Units.Length == 0 || risk.Complete)
                    && risk.Damage < unit.Hp * s.Policy.AdvanceLossTolerance;
                openFront &= risk.Complete && risk.Damage < unit.Hp * .7
                    && risk.Power < TacticalUnitStrength.Evaluate(unit).Power * 1.5;
            }
            // Ordinary reinforcement belongs to unengaged reserves. Occupation
            // during contact must serve the local battle (closing the ring);
            // leaving another guard is not a reason to abandon a useful attacker.
            bool localDuty = enemies.Length == 0 || encirclement > 0 || capture && openFront || safeAdjacentCapture || regionalAdvance;
            bool garrisonMove = !capture && position.Units.Length == 0
                && position.StrategicValue >= s.Policy.GarrisonValueThreshold
                && !(source.StrategicValue >= s.Policy.GarrisonValueThreshold && source.Units.Length == 1
                    && !assignedActiveTask && !safeIsolatedCoast);
            bool localSupport = !capture && enemies.Length == 0
                && position.Owner == s.Country && reinforcement[origin] > reinforcement[source.Id]
                && TacticalPositioning.ContactEnemies(rules, position).Length > 0
                && !(source.StrategicValue >= s.Policy.GarrisonValueThreshold && source.Units.Length == 1
                    && !assignedActiveTask && !safeIsolatedCoast);
            double advanceValue = favorableFire || enemies.Length > 0 ? 0 : advance.Value(source, position, unit);
            bool tacticalRelease = (encirclement >= 20 || capture && openFront || advanceValue > 0 || safeAdjacentCapture || regionalAdvance)
                && !(source.StrategicValue >= s.Policy.GarrisonValueThreshold && source.Units.Length == 1
                    && !assignedActiveTask && !safeIsolatedCoast);
            if ((!reserved || garrisonMove || tacticalRelease || localSupport) && (!favorableFire || encirclement >= 20)
                && localDuty && (capture || encirclement >= 20 || localSupport || advanceValue > 0
                || safeReserve && s.SupportMoved?.Contains(unit.Key) != true))
            {
                bool eliminates = capture && rules.WouldEliminate(position, true);
                double danger = Math.Max(0, pressure[origin] - position.Units.Sum(u => u.Hp) * .3);
                if (safeAdjacentCapture) danger = risk.Damage;
                else if (s.AdaptivePlanning && risk.Complete) danger = Math.Min(danger, risk.Damage);
                bool quietCapture = TacticalExpansion.QuietCapture(rules, position);
                var factors = new TacticalMovementFactors
                {
                    Capture = capture,
                    Eliminates = eliminates,
                    EnemyDistanceGain = enemyDistance[source.Id] - enemyDistance[origin],
                    SourcePressure = pressure[source.Id],
                    Danger = danger,
                    ReinforcementGain = position.Owner == s.Country
                        ? TacticalReinforcement.Gain(source, position, unit, reinforcement, pressure) : 0,
                    QuietCapture = quietCapture,
                    OpensFront = openFront,
                    Incoming = risk.Damage,
                    GarrisonMove = garrisonMove,
                    LocalSupport = localSupport,
                    Advance = advanceValue,
                    ContactRisk = TacticalPositioning.ContactRisk(rules, position, unit),
                    Encirclement = encirclement,
                    RemainingMovement = path.Remaining
                };
                double score = TacticalPreferences.MovementValue(s.Policy, position, unit, factors);
                if (score > 0) yield return Proposal(AiAction.Move, path.First, score,
                    advanceValue > 0 ? "advance a superior local formation"
                        : localSupport ? "local frontline reinforcement"
                        : quietCapture && pressure[origin] == 0 ? "safe expansion" : "capture / reinforce / recover", origin);
            }
            foreach (var proposal in FirePlans(position, path.Remaining, path.First,
                s.PostAttackPlanning ? opensFire : openFront, risk.Damage)) yield return proposal;
        }

        IEnumerable<TacticalProposal> FirePlans(TacticalArea position, int remaining, int first,
            bool widening = false, double incoming = 0)
        {
            int origin = position.Id;
            var profile = unit.Definition.combat.attack;
            if (remaining <= 0 || (profile.mode == COMBAT_ATTACK_AIRSTRIKE
                && profile.attackCost > 0 && remaining < profile.attackCost)) yield break;
            foreach (int targetId in origin == source.Id ? sourceTargets.Order() : rules.Targets(origin, unit))
            {
                if (origin != source.Id && !widening && !TacticalPositioning.LocalAttack(enemies, targetId)) continue;
                var target = rules.ReadArea(targetId);
                if (!rules.Hostile(target) || target.Busy || target.Units.Length == 0) continue;
                var defender = target.Units[0];
                var forecast = rules.Forecast(position, target, unit, defender);
                if (rules.Exhausted) yield break;
                double score = TacticalCombatPlanner.HitUtility(s, rules, position, target,
                    unit with { Movement = remaining }, forecast);
                score -= (unit.Movement - remaining) * 4 + recovery * .5;
                if (origin == source.Id && TacticalPreferences.FavorableExchange(unit, forecast, score, 1 + recovery))
                    favorableFire = true;
                if (origin != source.Id && s.PostAttackPlanning)
                {
                    var after = TacticalAttackAdvance.AfterShot(rules, source, position, target, unit, forecast);
                    score -= TacticalAttackAdvance.RiskCost(s, unit, forecast, after);
                    if (widening) score += 20;
                }
                else
                {
                    if (origin != source.Id) score -= pressure[origin] * .1;
                    if (widening) score += 20 - incoming * .2;
                }
                if (score > 0) yield return Proposal(origin == source.Id ? AiAction.Attack : AiAction.Move,
                    origin == source.Id ? targetId : first, score, "fire preparation / harvest / eliminate",
                    origin == source.Id ? -1 : origin, targetId, forecast);
            }
        }

        TacticalProposal Proposal(AiAction action, int target, double score, string reason,
            int destination = -1, int attackTarget = -1, CombatForecast forecast = default)
        {
            TacticalSequence sequence = action == AiAction.Move && attackTarget >= 0
                ? new([new(AiAction.Move, source.Id, target, unit.Key, destination, FiringTarget: attackTarget),
                    new(AiAction.Attack, destination, attackTarget, unit.Key,
                        ExpectedCounter: forecast.Counter, ExpectedDeath: forecast.DeathChance)]) : null;
            return new(action, source.Id, target, unit.Slot, unit.Key, score, reason,
                Destination: destination, Sequence: sequence);
        }
    }

}
