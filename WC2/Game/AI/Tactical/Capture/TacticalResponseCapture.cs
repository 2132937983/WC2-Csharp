namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    /// <summary>Detached opponent foothold previews. Never changes live ownership,
    /// purchases cards, consumes cooldowns or invokes an AI controller. Yield after
    /// each site/state so capture still obeys the main-thread frame budget.</summary>
    private IEnumerable<TacticalEnemyProduction> CaptureEnemyProduction()
    {
        int owner = manager.allCountry.IndexOf(country);
        foreach (var opponent in manager.allCountry.Where(c => c.alliance != country.alliance && !c.IsSpectator))
        {
            int enemyId = manager.allCountry.IndexOf(opponent);
            var origins = areas.Where(a => a.Enabled && a.Owner == enemyId && a.Units.Length > 0).ToArray();
            if (origins.Length == 0)
                continue;
            var distances = Enumerable.Repeat(int.MaxValue, areas.Length).ToArray();
            var queue = new Queue<int>();
            foreach (var origin in origins)
            {
                distances[origin.Id] = 0;
                queue.Enqueue(origin.Id);
            }

            int radius = country.Ai.Policy.OperationalRadius;
            while (queue.TryDequeue(out int id))
            {
                yield return null;
                if (distances[id] >= radius)
                    continue;
                foreach (int next in areas[id].Neighbors)
                    if (areas[next].Enabled && !areas[next].Spectator && distances[next] > distances[id] + 1)
                    {
                        distances[next] = distances[id] + 1;
                        queue.Enqueue(next);
                    }
            }

            var available = CObjectDef.Instance().GetCardDefs(opponent).ToArray();
            var passenger = origins.SelectMany(a => Enumerable.Range(0, scene.GetArea(a.Id).armyCount)
                .Select(scene.GetArea(a.Id).GetArmy)).FirstOrDefault(u => u != null && !u.IsNavy());
            if (passenger == null)
                continue;
            foreach (var area in areas
                .Where(a => a.Enabled && !a.Sea && !a.Spectator && a.Owner == owner && distances[a.Id] <= radius)
                .OrderBy(a => distances[a.Id]).ThenByDescending(a => a.StrategicValue)
                .ThenBy(a => a.Id).Take(country.Ai.Policy.ResponseCandidates * 2))
            {
                var claimed = Claim(scene.GetArea(area.Id), sourceCountry: opponent);
                // After a successful occupation the previous defenders are gone;
                // reserve one real invading troop slot for recruitment conditions.
                claimed.army = new CArmy[claimed.army.Length];
                claimed.army[0] = passenger;
                claimed.armyCount = 1;
                var options = new List<TacticalFootholdOption>();
                foreach (var option in PreviewSiteCapability(area.Id, area.Id, claimed, available,
                    allowAir: false, sourceCountry: opponent, sliced: true))
                {
                    if (option != null) options.Add(option);
                    yield return null;
                }

                yield return new(
                    enemyId,
                    area.Id,
                    new(options),
                    available
                    .Where(c => c.round > 0)
                    .Select(c => (int)c.id)
                    .ToArray(),
                    area.City,
                    area.Industry,
                    passenger.basicAbilities.id
                );
            }
        }
    }
}
