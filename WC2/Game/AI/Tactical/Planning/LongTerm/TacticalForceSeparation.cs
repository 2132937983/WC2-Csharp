namespace WC2.AI;

internal sealed partial class TacticalForceOrganization
{
    private bool CanSupport(Bundle a, Bundle b)
    {
        if (a.Area == b.Area) return true;
        if (board.Areas[a.Area].Sea != board.Areas[b.Area].Sea)
            return board.Areas[a.Area].Neighbors.Contains(b.Area) || board.Areas[b.Area].Neighbors.Contains(a.Area);
        int distance = Math.Min(LocalDistance(a.Area, b.Area), LocalDistance(b.Area, a.Area));
        if (distance >= TacticalLandingClusters.Far) return false;
        // Sea steps consume a turn under the current movement adapter. On
        // land use the slower of these real formations, not unit-type IDs.
        int pace = board.Areas[a.Area].Sea ? 1 : Math.Max(1,
            a.Units.Concat(b.Units).Min(TacticalUnitStrength.MaximumMovement));
        return (distance + pace - 1) / pace <= board.Policy.ForceMutualSupportTurns;
    }

    private void SplitDistantCommands(List<AiForceCluster> list, ref long nextId)
    {
        foreach (var group in list.Where(c => c.Task.Length > 0 && c.Units.Length > 1).ToArray())
        {
            token.ThrowIfCancellationRequested();
            var sections = group.Units.GroupBy(id => positions[id])
                .Select(g => new Bundle(g.Key, g.Select(id => liveUnits[id]).ToArray())).OrderBy(b => b.Area).ToArray();
            var unassigned = Enumerable.Range(0, sections.Length).ToHashSet();
            var components = new List<Bundle[]>();
            while (unassigned.Count > 0)
            {
                int seed = unassigned.Min(); unassigned.Remove(seed);
                var component = new List<Bundle> { sections[seed] }; var queue = new Queue<int>(); queue.Enqueue(seed);
                while (queue.TryDequeue(out int index))
                {
                    foreach (int other in unassigned.ToArray())
                        if (CanSupport(sections[index], sections[other]) && component.All(member => CanSupport(member, sections[other])))
                        { unassigned.Remove(other); component.Add(sections[other]); queue.Enqueue(other); }
                }
                components.Add(component.ToArray());
            }
            if (components.Count <= 1) continue;
            var duties = tasks.Values.Where(t => t.Role is AiForceRole.Attack or AiForceRole.Defense or AiForceRole.Landing
                && t.Scope.Any(id => sections.Any(s => s.Area == id))).ToArray();
            if (duties.Length == 0) duties = Duties(group).ToArray();
            if (duties.Length == 0) continue;
            double Time(Task task, Bundle[] members) => members.Sum(b => (double)TaskDistance(task, b.Area) * Math.Max(1, b.Power))
                / members.Sum(b => Math.Max(1, b.Power));
            var ordered = components.OrderBy(c => Time(tasks[group.Task], c)).ThenBy(c => c.Min(b => b.Area)).ToArray();
            for (int i = 0; i < ordered.Length; i++)
            {
                var members = ordered[i];
                var task = i == 0 ? tasks[group.Task] : duties.OrderBy(t => Time(t, members))
                    .ThenByDescending(t => t.Priority).ThenBy(t => t.Key, StringComparer.Ordinal).First();
                if (nextId == long.MaxValue) throw new InvalidOperationException("Force identity space exhausted");
                var child = group with
                {
                    Id = i == 0 ? group.Id : nextId++,
                    CreatedTurn = i == 0 ? group.CreatedTurn : board.Turn,
                    ChangedTurn = i == 0 && task.Key == group.Task ? group.ChangedTurn : board.Turn,
                    Units = members.SelectMany(b => b.Units).Select(u => u.Key).Order().ToArray(),
                    Task = task.Key, Role = task.Role, Anchor = members.OrderBy(b => TaskDistance(task, b.Area)).First().Area,
                    Target = task.Target,
                    SupportingTasks = [],
                    Reason = "separated formations retain local duties and cooperate without shared command ownership"
                };
                if (i == 0) list[list.FindIndex(c => c.Id == group.Id)] = child;
                else list.Add(child);
            }
        }
    }
}
