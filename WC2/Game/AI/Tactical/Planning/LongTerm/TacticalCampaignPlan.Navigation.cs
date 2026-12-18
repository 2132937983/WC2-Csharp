namespace WC2.AI;

internal sealed partial class TacticalCampaignPlan
{
    private int BestDistance(AiOperationKind kind, int target)
    {
        var field = Field(target, kind == AiOperationKind.Landing);
        return board.Areas.Where(a => a.Owner == board.Country && Passable(a)
            && (kind == AiOperationKind.Land ? !a.Sea : a.Id == target || a.Sea || board.Maritime?.Coasts.ContainsKey(a.Id) == true)
            && a.Units.Any(u => !u.Definition.IsNavy() && u.Hp > 0))
            .Select(a => field[a.Id]).DefaultIfEmpty(Unreachable).Min();
    }

    private int[] Field(int target, bool sea)
    {
        if (distances.TryGetValue((target, sea), out var field)) return field;
        field = Enumerable.Repeat(Unreachable, board.Areas.Length).ToArray();
        var queue = new Queue<int>(); field[target] = 0; queue.Enqueue(target);
        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int previous in incoming[id])
            {
                var area = board.Areas[previous];
                if (!Passable(area) || field[previous] <= field[id] + 1 || !sea && area.Sea) continue;
                field[previous] = field[id] + 1;
                if (!sea || area.Sea) queue.Enqueue(previous);
            }
        }
        distances[(target, sea)] = field;
        return field;
    }

    internal int LandingDistance(int area) => board.LandingRegion?.ClusterAt(area) is { Faces.Length: > 0 } cluster
        ? cluster.FaceDepth[area] : Landing == null ? Unreachable : Field(Landing.Target, true)[area];
    internal int LandingTime(int area) => Landing == null ? Unreachable
        : board.LandingRegion?.Candidates.FirstOrDefault(c => c.Target == Landing.Target)?.EstablishmentTime
            ?? LandingDistance(area);
}
