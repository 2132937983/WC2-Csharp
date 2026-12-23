namespace WC2.AI;

/// <summary>Runtime landing-region evidence. Area identities are candidates,
/// while time is the estimated number of turns to establish a usable land
/// front: sea travel, clearing, occupation and the first follow-up wave.</summary>
internal sealed record TacticalLandingCandidate(int Target, int Origin, int SeaTravel,
    int ClearTurns, int OccupyTurns, int FollowupTurns, double AssaultPower,
    double SupportPower, double LossBudget, bool Port, bool SecondFront)
{
    internal int EstablishmentTime => SeaTravel + ClearTurns + OccupyTurns + FollowupTurns;
    internal double Value => AssaultPower + SupportPower * .65 - LossBudget;
}

internal sealed record TacticalLandingRegion(int[] Areas, TacticalLandingCandidate[] Candidates,
    int SelectedTarget = -1, TacticalLandingCluster[] Clusters = null)
{
    internal TacticalLandingCandidate Selected => Candidates.FirstOrDefault(c => c.Target == SelectedTarget)
        ?? Candidates.OrderBy(c => c.EstablishmentTime).ThenByDescending(c => c.Value).FirstOrDefault();
    internal TacticalLandingCluster ClusterAt(int source) => Clusters?.FirstOrDefault(c => c.Sea.Contains(source)
        || c.DepartureLand.Contains(source) || c.LaunchLand.Contains(source));
    internal string Signature => string.Join(';', Candidates.OrderBy(c => c.Target).Select(c =>
        $"{c.Target}/{c.Origin}/{c.EstablishmentTime}/{c.AssaultPower:0.0}/{c.SupportPower:0.0}/{c.LossBudget:0.0}"))
        + ":clusters=" + string.Join(';', (Clusters ?? []).Select(c =>
            string.Join(',', c.Sea) + "/land=" + string.Join(',', c.DepartureLand)
            + "/launch=" + string.Join(',', c.LaunchLand)
            + "/faces=" + string.Join(',', c.Faces.Select(id => $"{id}:{c.CaptureDelay(id)}"))
            + "/times=" + string.Join(',', c.Sea.Select(id => $"{id}:{c.FaceDepth[id]}:{c.NextStep(id)}"))));
}

internal static class TacticalLandingRegionResolver
{
    internal static TacticalLandingRegion Resolve(TacticalSnapshot board, TacticalLandingAccess access,
        CancellationToken token)
    {
        if (!board.AdaptivePlanning) return null;
        var clusters = TacticalLandingClusters.Build(board, token);
        // A landing plan is a strategic decision. Existing landing clusters are
        // execution state, not its trigger. A safe coastal homeland can start a
        // voyage even before the first transport or passenger exists.
        bool SafeCoast(TacticalArea area)
        {
            if (!area.Enabled || area.Sea || area.Owner != board.Country) return false;
            if (TacticalFrontline.Contact(board, area)) return false;
            if (area.Neighbors.Any(id => board.Areas[id].Sea && board.Areas[id].Units.Any(u =>
                u.Hp > 0 && u.Definition.IsNavy() && board.Areas[id].Alliance != board.Alliance))) return false;
            return access.Departure?.NearestEnemy(area.Id) is not int enemy
                || enemy >= board.Policy.LandingDepartureEnemyDistance;
        }
        bool safeCoastExists = board.Areas.Any(SafeCoast);
        bool seaArmyExists = board.Areas.Any(a => a.Enabled && a.Sea && a.Owner == board.Country
            && a.Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy()));
        if (!safeCoastExists && !seaArmyExists && clusters.Length == 0) return null;
        var distance = Enumerable.Repeat(int.MaxValue / 4, board.Areas.Length).ToArray();
        var queue = new Queue<int>();
        foreach (var area in board.Areas.Where(a => a.Enabled && a.Sea && a.Owner == board.Country))
        { distance[area.Id] = 0; queue.Enqueue(area.Id); }
        foreach (var coast in board.Areas.Where(SafeCoast))
            foreach (int next in coast.Neighbors.Where(id => board.Areas[id].Sea && distance[id] > 1))
            { distance[next] = 1; queue.Enqueue(next); }
        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int next in board.Areas[id].Neighbors)
            {
                var area = board.Areas[next];
                if (!area.Enabled || !area.Sea || distance[next] <= distance[id] + 1) continue;
                distance[next] = distance[id] + 1; queue.Enqueue(next);
            }
        }
        var clusterFaces = clusters.SelectMany(c => c.Faces).ToHashSet();
        var candidates = new List<TacticalLandingCandidate>();
        foreach (var target in board.Areas.Where(a => a.Enabled && !a.Sea && !a.Spectator
            && a.Owner != board.Country && a.Alliance != board.Alliance
            // Any enemy coast reachable through the sea is a legitimate
            // strategic candidate. Land-barrier checks decide whether to use a
            // second-front bypass, not whether the island can be considered.
            && (a.Owner < 0 || clusterFaces.Contains(a.Id) || access.Allows(a.Id) || a.Owner != board.Country)
            && a.Neighbors.Any(id => board.Areas[id].Enabled && board.Areas[id].Sea)))
        {
            int seaDistance = target.Neighbors.Where(id => board.Areas[id].Sea)
                .Select(id => distance[id]).DefaultIfEmpty(int.MaxValue / 4).Min();
            if (seaDistance >= int.MaxValue / 4) continue;
            var formation = board.Areas.Where(a => a.Owner == board.Country && a.Sea)
                .SelectMany(a => a.Units.Where(u => !u.Definition.IsNavy() && u.Hp > 0
                    && !TacticalAmphibiousRoles.FireSupport(u)))
                .OrderBy(u => u.Slot).ThenBy(u => u.Key).ToArray();
            // The leading assault unit bears the largest exposure.  Later
            // units still add usable reserve HP, but cannot make a weak head
            // unit look equally protected.
            double formationHp = formation.Select((u, i) => u.Hp * Math.Max(.4, 1 - i * .15)).Sum();
            double assault = formation.Sum(TacticalUnitStrength.EvaluatePower);
            double support = board.Areas.Where(a => a.Owner == board.Country && a.Sea)
                .SelectMany(a => a.Units.Where(TacticalAmphibiousRoles.FireSupport))
                .Sum(TacticalUnitStrength.EvaluatePower);
            assault = Math.Max(1, assault);
            int clear = target.Units.Length == 0 ? 0 : Math.Max(1,
                (int)Math.Ceiling(target.Units.Sum(u => (double)Math.Max(0, u.Hp)) / assault));
            var timedClusters = clusters.Where(c => c.Faces.Contains(target.Id)).ToArray();
            if (timedClusters.Length > 0) clear = timedClusters.Min(c => c.CaptureDelay(target.Id));
            int followup = target.Units.Length == 0 ? 1 : 2;
            double navalLoss = target.Neighbors.SelectMany(id => board.Areas[id].Units)
                .Where(u => u.Definition.IsNavy()).Sum(u => TacticalUnitStrength.Evaluate(u).Output)
                / Math.Max(1, formationHp);
            candidates.Add(new(target.Id, target.Neighbors.Where(id => distance[id] == seaDistance)
                .OrderBy(id => id).FirstOrDefault(-1), seaDistance, clear, 1, followup,
                assault, support, navalLoss, target.Type == PORT, false));
        }
        return candidates.Count == 0 && clusters.Length == 0 ? null : new(candidates.Select(c => c.Target).ToArray(),
            candidates.OrderBy(c => c.EstablishmentTime).ThenBy(c => c.LossBudget).ThenByDescending(c => c.Value).ToArray(), Clusters: clusters);
    }
}
