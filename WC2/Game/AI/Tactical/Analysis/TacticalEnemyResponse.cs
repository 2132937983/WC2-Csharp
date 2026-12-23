namespace WC2.AI;

internal sealed record TacticalResponse(TacticalSnapshot Board, double Loss, double ProductionSpent, bool Complete);
/// <summary>A bounded, legal opposing turn over detached state. Each unit owns
/// one AP ledger; casualties, occupation and fresh recruits affect later actions.
/// Construction/draft packages are captured through native card conditions.</summary>
internal static class TacticalEnemyResponse
{
    internal static TacticalResponse Evaluate(TacticalSnapshot original, IReadOnlySet<int> scope, int work, CancellationToken token)
    {
        // One private array for the entire linear response. This search has no
        // competing branches, so subsequent hits can update this array directly.
        var areas = (TacticalArea[])original.Areas.Clone();
        foreach (int id in scope)
        {
            var area = areas[id];
            if (area.Alliance == original.Alliance || area.Units.Length == 0) continue;
            areas[id] = area with
            {
                Units = area.Units.Select(u => u with
                {
                    Movement = TacticalUnitStrength.MaximumMovement(u), Active = true
                }).ToArray()
            };
        }
        var allowance = new TacticalWorkBudget(work);
        var queue = new Queue<long>(scope.Select(id => areas[id])
            .Where(Hostile)
            .SelectMany(a => a.Units)
            .Where(u => u.Hp > 0).OrderByDescending(TacticalUnitStrength.EvaluatePower)
            .ThenBy(u => u.Key)
            .Select(u => u.Key));
        var locations = new Dictionary<long, int>();
        foreach (int id in scope)
            if (Hostile(areas[id]))
                foreach (var unit in areas[id].Units) locations[unit.Key] = id;
        var production = (original.EnemyProduction ?? []).GroupBy(p => (p.Country, p.Area))
            .ToDictionary(g => g.Key, g => g.First());
        var money = original.Countries.ToDictionary(c => c.Id, c => c.Money);
        var industry = original.Countries.ToDictionary(c => c.Id, c => c.Industry);
        var used = new HashSet<(int, int)>();
        int actions = 0, spawned = -3000000;
        double productionSpent = 0;
        bool unknownProduction = false;
        var distance = DistanceField();
        while (queue.TryDequeue(out long key) && actions < original.Policy.ResponseActions && !allowance.Exhausted)
        {
            while (actions < original.Policy.ResponseActions && !allowance.Exhausted)
            {
                token.ThrowIfCancellationRequested();
                var source = locations.TryGetValue(key, out int location) ? areas[location] : null;
                var actor = source?.Units.FirstOrDefault(u => u.Key == key);
                if (actor == null || actor.Hp <= 0 || actor.Movement <= 0)
                    break;
                var view = original with
                {
                    Areas = areas,
                    Country = source.Owner,
                    Alliance = source.Alliance
                };
                var rules = new TacticalRules(view, token, sharedBudget: allowance);
                var reachable = rules.Reachable(source, actor, within: scope);
                (int Origin, int Target, int Remaining, CombatForecast Forecast, double Value, bool Fire)? best = null;
                var goals = scope.Select(id => areas[id]).Where(a => a.Owner == original.Country && a.Enabled && !a.Spectator).ToArray();
                foreach (var route in reachable.OrderBy(p => p.Key))
                {
                    if (!rules.TryWork())
                        break;
                    var origin = areas[route.Key];
                    if (route.Key != source.Id && origin.Owner == original.Country && origin.Units.Length == 0)
                    {
                        double value = TacticalPreferences.ProtectedAreaValue(origin, original.Policy);
                        if (best == null || value > best.Value.Value)
                            best = (route.Key, route.Key, route.Value.Remaining, default, value, false);
                    }

                    if (!ActionMovementRules.CanAttack(actor.Definition.combat.attack, route.Value.Remaining))
                        continue;
                    foreach (var target in goals.Where(a => a.Units.Length > 0))
                    {
                        if (!rules.CanTarget(origin.Id, actor, target.Id))
                            continue;
                        var forecast = rules.Forecast(origin, target, actor, target.Units[0]);
                        bool occupies = origin.Sea == target.Sea && actor.Definition.combat.attack.mode != COMBAT_ATTACK_AIRSTRIKE
                            && (actor.Definition.combat.traits & ARMY_COMBAT_TRAIT_CANNOT_OCCUPY) == 0;
                        double value = TacticalPreferences.ResponseHitValue(target, target.Units[0], forecast, original.Policy, occupies);
                        if (forecast.Damage > 0 && (best == null || value > best.Value.Value))
                            best = (origin.Id, target.Id, route.Value.Remaining, forecast, value, true);
                    }
                }

                if (allowance.Exhausted)
                    break;
                if (best is { } selected)
                {
                    if (selected.Fire)
                    {
                        var hit = TacticalBattleProjection.Hit(view, source.Id, selected.Origin, selected.Target,
                            actor, selected.Forecast, selected.Remaining, copyAreas: false);
                        if (hit.Died) locations.Remove(key);
                        else locations[key] = hit.Occupied ? selected.Target : selected.Origin;
                    }
                    else
                        Move(source.Id, selected.Origin, actor, selected.Remaining);
                    actions++;
                    if (selected.Origin != selected.Target && original.Areas[selected.Origin].Owner == original.Country)
                        while (actions < original.Policy.ResponseActions && !allowance.Exhausted && Produce(selected.Origin, source.Owner))
                            actions++;
                    while (actions < original.Policy.ResponseActions && !allowance.Exhausted && Produce(selected.Target, source.Owner))
                        actions++;
                    continue;
                }

                int next = reachable
                    .Where(p => p.Key != source.Id && distance[p.Key] < distance[source.Id])
                    .OrderBy(p => distance[p.Key])
                    .ThenBy(p => p.Key)
                    .Select(p => p.Key).FirstOrDefault(-1);
                if (next < 0)
                    break;
                Move(source.Id, next, actor, reachable[next].Remaining);
                actions++;
            }
        }

        var result = original with
        {
            Areas = areas
        };
        return new(
            result,
            TacticalPreferences.ResponseLossValue(original, result, scope),
            productionSpent,
            !allowance.Exhausted && actions < original.Policy.ResponseActions && !unknownProduction
        );
        bool Hostile(TacticalArea a) => a.Enabled && !a.Spectator && a.Owner >= 0 && a.Alliance != original.Alliance;
        void Move(int from, int to, TacticalUnit unit, int remaining)
        {
            var source = areas[from];
            int previousOwner = areas[to].Owner;
            areas[from] = source with
            {
                Units = TacticalBattleProjection.Slots(source.Units.Where(u => u.Key != unit.Key))
            };
            areas[to] = areas[to] with
            {
                Owner = source.Owner,
                Alliance = source.Alliance,
                Units = TacticalBattleProjection.Slots(areas[to].Units.Append(unit with { Movement = remaining }))
            };
            if (original.AdaptivePlanning && previousOwner != source.Owner)
                TacticalDefeatRules.Settle(original, areas, previousOwner, source.Owner);
            locations[unit.Key] = to;
        }

        bool Produce(int id, int country)
        {
            var site = areas[id];
            if (site.Sea || site.Owner != country || site.Units.Length >= AREA_TROOP_LIMIT)
                return false;
            var catalog = production.GetValueOrDefault((country, id));
            if (catalog == null)
            {
                if (original.AdaptivePlanning && (money.GetValueOrDefault(country) > 0 || industry.GetValueOrDefault(country) > 0))
                    unknownProduction = true;
                return false;
            }

            if (catalog.OccupierArmyId >= 0 && site.Units.Length > 0 && site.Units[0].Definition.id != catalog.OccupierArmyId)
            {
                // Native target-army conditions were captured for one invading
                // definition. A different occupier needs another preview; never
                // claim that its unexamined production risk is zero.
                unknownProduction = true;
                return false;
            }

            var choices =
                from option in catalog.Options.Options
                from draft in option.Recruits.Choices
                where site.City == catalog.InitialCity && site.Industry == catalog.InitialIndustry
                    || site.City == option.ProjectedCity && site.Industry == option.ProjectedIndustry
                let builds = site.City == option.ProjectedCity && site.Industry == option.ProjectedIndustry
                    ? Array.Empty<TacticalCard>() : option.Builds.ToArray()
                let costMoney = builds.Sum(c => c.Money) + draft.Money
                let costIndustry = builds.Sum(c => c.Industry) + draft.Industry
                where draft.Recruit != null && costMoney <= money.GetValueOrDefault(country) && costIndustry <= industry.GetValueOrDefault(country)
                    && !builds
                    .Select(c => c.Id).Append(draft.CardId).Any(card => used.Contains((country, card)))
                orderby TacticalUnitStrength.EvaluatePower(draft.Recruit) descending, costMoney + costIndustry * 2
                select (option, draft, builds, costMoney, costIndustry);
            var choice = choices.FirstOrDefault();
            if (choice.draft == null)
                return false;
            var unit = choice.draft.Recruit with
            {
                Key = spawned--,
                Slot = site.Units.Length,
                Active = true
            };
            var check = new TacticalRules(original with { Areas = areas, Country = country, Alliance = site.Alliance }, token, sharedBudget: allowance);
            if (!check.TryWork() || !check.CanEnter(site, unit, country, site.Alliance))
                return false;
            money[country] -= choice.costMoney;
            industry[country] -= choice.costIndustry;
            productionSpent += choice.costMoney + choice.costIndustry * 2;
            foreach (int card in choice.builds.Select(c => c.Id).Append(choice.draft.CardId).Where(catalog.CooldownCards.Contains))
                used.Add((country, card));
            areas[id] = site with
            {
                City = Math.Max(site.City, choice.option.ProjectedCity),
                Industry = Math.Max(site.Industry, choice.option.ProjectedIndustry),
                Units = site.Units.Append(unit).ToArray()
            };
            queue.Enqueue(unit.Key);
            locations[unit.Key] = id;
            return true;
        }

        int[] DistanceField()
        {
            var incoming = scope.ToDictionary(id => id, _ => new List<int>());
            foreach (int id in scope)
                foreach (int next in areas[id].Neighbors.Where(scope.Contains))
                    incoming[next].Add(id);
            var distances = Enumerable.Repeat(int.MaxValue / 4, areas.Length).ToArray();
            var wave = new Queue<int>();
            foreach (int id in scope.Where(id => areas[id].Owner == original.Country))
            {
                distances[id] = 0;
                wave.Enqueue(id);
            }

            while (wave.TryDequeue(out int id))
                foreach (int next in incoming[id])
                    if (distances[next] > distances[id] + 1)
                    {
                        distances[next] = distances[id] + 1;
                        wave.Enqueue(next);
                    }

            return distances;
        }
    }
}
