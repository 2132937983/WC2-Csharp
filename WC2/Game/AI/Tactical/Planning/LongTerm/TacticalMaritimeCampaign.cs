namespace WC2.AI;

/// <summary>Overseas commitment compares real coalition income against the sum
/// of reachable enemy coalitions. Unowned and neutral land can connect a
/// land front; an allied corridor cannot provide transit.</summary>
internal sealed class TacticalMaritimeCampaign
{
    internal int[] Targets { get; }
    internal Dictionary<int, int> Coasts { get; }
    internal bool Active => Targets.Length > 0;
    internal string Signature => string.Join(",", Targets) + ":" + string.Join(",", Coasts.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"));
    private readonly HashSet<int> targetSet;

    private TacticalMaritimeCampaign(int[] targets, Dictionary<int, int> coasts)
    { Targets = targets; targetSet = targets.ToHashSet(); Coasts = coasts; }

    internal bool TargetsCountry(int country) => targetSet.Contains(country);

    internal static TacticalMaritimeCampaign Assess(TacticalSnapshot board, CancellationToken token)
    {
        TacticalMaritimeCampaign None() => new([], new());
        if (!board.PostAttackPlanning) return None();
        var access = TacticalLandingAccess.Resolve(board, token);
        var starts = board.Areas.Where(a => a.Enabled && !a.Sea && a.Owner == board.Country && !a.Spectator)
            .Select(a => a.Id).ToArray();
        if (starts.Length == 0) return None();
        bool Hostile(TacticalArea a) => a.Owner >= 0 && !a.Spectator && a.Alliance != board.Alliance;
        var seen = new HashSet<int>();
        var safeOrigins = new HashSet<int>();
        var pending = new Queue<int>();
        bool landEnemy = false;
        foreach (int seed in starts)
        {
            if (!seen.Add(seed)) continue;
            bool regionEnemy = false;
            var owned = new List<int>();
            pending.Enqueue(seed);
            while (pending.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                var current = board.Areas[id];
                if (current.Owner == board.Country) owned.Add(id);
                if (Hostile(current)) regionEnemy = true;
                foreach (int next in current.Neighbors)
                {
                    var area = board.Areas[next];
                    if (!area.Enabled || area.Sea || area.Spectator) continue;
                    if (Hostile(area)) regionEnemy = true;
                    if (area.Owner != board.Country && area.Owner >= 0 && area.Alliance != (int)NEUTRAL
                        || !seen.Add(next)) continue;
                    pending.Enqueue(next);
                }
            }
            landEnemy |= regionEnemy;
            if (!regionEnemy) safeOrigins.UnionWith(owned);
        }
        // Countries remain in the manager after defeat. Only members retaining
        // enabled, non-observer territory contribute to coalition income.
        var activeCountries = board.Areas.Where(a => a.Enabled && !a.Spectator && a.Owner >= 0)
            .Select(a => a.Owner).ToHashSet();
        double Income(TacticalCountry country) => country.Id == board.Country
            ? board.MoneyIncome + board.IndustryIncome * 2d
            : country.MoneyIncome + country.IndustryIncome * 2d;
        double income = board.Countries.Where(c => c.Alliance == board.Alliance && activeCountries.Contains(c.Id))
            .Sum(Income);
        if (income <= 0) return None();
        // Sea ownership alone is not an invasion objective. Nor can enemy sea
        // territory count as a land front in the component traversal above.
        // Strategic reachability is physical map connectivity, not this turn's
        // empty movement slots: an enemy fleet blocking a strait must not hide
        // a rich opponent from the income comparison. Disabled/spectator areas
        // are excluded, and only reachable LAND identifies an enemy coalition.
        seen.Clear();
        foreach (var origin in board.Areas.Where(a => a.Enabled && !a.Spectator && a.Owner == board.Country))
            if (seen.Add(origin.Id)) pending.Enqueue(origin.Id);
        var opponents = new HashSet<int>();
        while (pending.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            var area = board.Areas[id];
            if (!area.Sea && Hostile(area)) opponents.Add(area.Owner);
            foreach (int next in area.Neighbors)
            {
                var neighbor = board.Areas[next];
                if (neighbor.Enabled && !neighbor.Spectator && seen.Add(next)) pending.Enqueue(next);
            }
        }
        var targets = opponents.Order().ToArray();
        // Once a hostile coalition is reachable, count its surviving members
        // together, just like our own allies, rather than cherry-picking its
        // weakest country. Different reachable hostile coalitions are combined.
        var enemyAlliances = targets.Select(id => board.Countries[id].Alliance).ToHashSet();
        double enemyIncome = board.Countries.Where(c => activeCountries.Contains(c.Id)
            && enemyAlliances.Contains(c.Alliance)).Sum(Income);
        if (targets.Length == 0 || income <= board.Policy.MaritimeIncomeRatio * enemyIncome) return None();
        var eligible = targets.ToHashSet();
        var incoming = board.Areas.Select(_ => new List<int>()).ToArray();
        foreach (var area in board.Areas)
            foreach (int id in area.Neighbors) incoming[id].Add(area.Id);
        var distance = new Dictionary<int, int>();
        // Sea cells beside the selected countries, plus their ports, are staging
        // objectives even when every enemy coastal land tile is still occupied.
        foreach (var area in board.Areas.Where(a => a.Enabled && a.Sea && !a.Spectator
            && (eligible.Contains(a.Owner) && a.Type == PORT
                || a.Neighbors.Any(n => board.Areas[n].Enabled && !board.Areas[n].Sea
                    && eligible.Contains(board.Areas[n].Owner)))))
        { distance[area.Id] = 0; pending.Enqueue(area.Id); }
        while (pending.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int previous in incoming[id])
            {
                var area = board.Areas[previous];
                if (!area.Enabled || !area.Sea || area.Spectator || distance.ContainsKey(previous)) continue;
                distance[previous] = distance[id] + 1; pending.Enqueue(previous);
            }
        }
        var secondSources = access.SecondFront?.Sources(board) ?? [];
        bool hasOptionalLanding = board.Areas.Any(a => eligible.Contains(a.Owner) && (access.Allows(a.Id)
            || !a.Sea && a.Enabled && !a.Spectator && access.SecondFront?.AnyOpportunity(a.Id, secondSources) == true));
        var origins = safeOrigins.Concat(hasOptionalLanding ? starts : []);
        var coasts = origins.Distinct().Where(id => board.Areas[id].Neighbors.Any(distance.ContainsKey))
            .ToDictionary(id => id, id => board.Areas[id].Neighbors.Where(distance.ContainsKey).Min(n => distance[n]) + 1);
        // Once a beachhead touches the enemy, keep the quiet homeland's convoy
        // assembly gradient even though full-country overseas mode has ended.
        return new(landEnemy ? [] : targets, coasts);
    }
}
