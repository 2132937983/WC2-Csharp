namespace WC2.AI;

internal enum TacticalLandingNeed { FootholdFunds, Assault, FireSupport }

/// <summary>Rebuilt from each detached board: the locked coast is a continuing
/// operation, not a fixed wave. Nearby vacant shores and current force density
/// decide whether the next marginal purchase is seed money, assault or support.</summary>
internal sealed class TacticalLandingDemand
{
    internal TacticalLandingNeed Need { get; }
    internal TacticalArea[] Shores { get; }
    internal TacticalLandingCost Seed { get; }
    private readonly HashSet<int> supplyLand = new();

    internal TacticalLandingDemand(TacticalSnapshot board, TacticalCampaignPlan campaign, CancellationToken token)
    {
        var seeds = (board.AdaptivePlanning ? board.LandingRegion?.Clusters?.SelectMany(c => c.Faces) ?? []
                : board.LandingRegion?.Candidates.Select(c => c.Target) ?? [])
            .Append(campaign.LandingGoal)
            .Where(id => id >= 0 && id < board.Areas.Length)
            .Distinct().ToArray();
        var seen = seeds.ToHashSet();
        var queue = new Queue<(int Id, int Depth)>();
        foreach (var seed in seeds) queue.Enqueue((seed, 0));
        var region = new List<TacticalArea>();
        while (queue.TryDequeue(out var node))
        {
            token.ThrowIfCancellationRequested();
            var area = board.Areas[node.Id];
            if (!area.Enabled || area.Spectator) continue;
            region.Add(area);
            if (node.Depth >= 2) continue;
            foreach (int next in area.Neighbors)
                if (seen.Add(next)) queue.Enqueue((next, node.Depth + 1));
        }
        bool Hostile(TacticalArea a) => a.Owner >= 0 && a.Alliance != board.Alliance;
        Shores = region.Where(a => !a.Sea && (a.Owner < 0 || a.Owner == board.Country && a.Id == campaign.LandingGoal || Hostile(a))
            && a.Neighbors.Any(id => board.Areas[id].Enabled && board.Areas[id].Sea && !board.Areas[id].Spectator)).ToArray();
        bool vacant = Shores.Any(a => a.Units.Length == 0);
        var nearby = board.Areas.Where(a => a.Enabled && !a.Spectator && a.Owner == board.Country
            && (a.Sea && campaign.LandingDistance(a.Id) <= 4 || Shores.Any(s => s.Id == a.Id)))
            .SelectMany(a => a.Units).Where(u => u.Hp > 0).ToArray();
        double assault = nearby.Where(u => !u.Definition.IsNavy() && !TacticalAmphibiousRoles.FireSupport(u))
            .Sum(TacticalUnitStrength.EvaluatePower);
        double support = nearby.Where(TacticalAmphibiousRoles.FireSupport).Sum(TacticalUnitStrength.EvaluatePower);
        double enemy = region.Where(a => !a.Sea && Hostile(a)).SelectMany(a => a.Units).Where(u => u.Hp > 0)
            .Sum(TacticalUnitStrength.EvaluatePower);
        Need = TacticalPreferences.LandingNeed(assault, support, enemy, vacant);
        Seed = board.LandingCosts?.Where(c => Shores.Any(a => a.Id == c.Area && a.Units.Length == 0))
            .OrderBy(c => c.Money + c.Industry * 2d).ThenBy(c => c.Area).FirstOrDefault()
            ?? board.LandingCosts?.FirstOrDefault(c => seeds.Contains(c.Area));

        // Only domestic factories connected by legal own land to a useful
        // assembly coast receive the overseas recruit bonus.
        var pending = new Queue<int>();
        foreach (int coast in campaign.AssemblyCoasts().Keys)
            if (supplyLand.Add(coast)) pending.Enqueue(coast);
        while (pending.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int next in board.Areas[id].Neighbors)
            {
                var area = board.Areas[next];
                if (area.Enabled && !area.Spectator && !area.Sea && area.Owner == board.Country && supplyLand.Add(next))
                    pending.Enqueue(next);
            }
        }
    }

    internal bool Wants(TacticalCard card) => supplyLand.Contains(card.Area) && card.Recruit is { } unit
        && !unit.Definition.IsNavy() && (Need == TacticalLandingNeed.Assault
            ? !TacticalAmphibiousRoles.FireSupport(unit)
            : Need == TacticalLandingNeed.FireSupport && TacticalAmphibiousRoles.FireSupport(unit));
}
