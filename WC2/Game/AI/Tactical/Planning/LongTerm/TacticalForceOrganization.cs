namespace WC2.AI;

/// <summary>One coordinator owns transfers. Existing groups are reused before
/// recruiting, splitting or promoting a standing garrison. Stack bundles keep
/// screens and passengers together; tactical fire may cooperate across groups.</summary>
internal sealed partial class TacticalForceOrganization
{
    private sealed record Task(string Key, AiForceRole Role, int Anchor, int Target,
        HashSet<int> Scope, double Need, double Priority, AiLongTermPlan Intent = null, int[] Travel = null,
        int SourceDistrict = -1, int DepartureCoast = -1);
    private sealed record Bundle(int Area, TacticalUnit[] Units)
    {
        internal double Power => Units.Sum(TacticalUnitStrength.EvaluatePower);
    }
    private readonly TacticalSnapshot board;
    private readonly CancellationToken token;
    private readonly Dictionary<long, AiForceCluster> owners;
    private readonly Dictionary<long, AiForceCluster> groups;
    private readonly Dictionary<long, int> positions;
    private readonly Dictionary<long, TacticalUnit> liveUnits;
    private readonly Dictionary<string, Task> tasks;
    private readonly Dictionary<(int Target, bool Sea), int[]> fields = new();
    private readonly Dictionary<int, int> garrisonArrivalTimes = new();
    // Sea reinforcement distance is queried once per production proposal. A
    // target-rooted field avoids rebuilding the same bounded sea BFS for every
    // source cluster in the force organization pass.
    private readonly Dictionary<int, int[]> seaFields = new();
    private readonly Dictionary<string, int[]> landingFields = new(StringComparer.Ordinal);
    private readonly int[] home;
    private readonly TacticalGuardRegions guardRegions;
    private readonly List<AiForceCluster> workingGroups;
    internal AiForceState State { get; }
    internal string Signature { get; }
    private readonly string inputSignature;
    internal bool Matches(TacticalSnapshot current)
        => InputSignature(current) == inputSignature;
    internal AiForceCluster Owner(long unit) => owners.GetValueOrDefault(unit);

    internal TacticalForceOrganization(TacticalSnapshot board, CancellationToken token)
    {
        this.board = board; this.token = token;
        inputSignature = InputSignature(board);
        home = Enumerable.Repeat(-1, board.Areas.Length).ToArray();
        PartitionHomes();
        guardRegions = new(board, token);
        var units = board.Areas.Where(a => a.Enabled && a.Owner == board.Country && !a.Spectator)
            .SelectMany(a => a.Units.Where(u => u.Hp > 0 && u.Key > 0).Select(u => (Area: a.Id, Unit: u))).ToArray();
        positions = units.ToDictionary(p => p.Unit.Key, p => p.Area);
        liveUnits = units.ToDictionary(p => p.Unit.Key, p => p.Unit);
        var persisted = (board.CampaignState?.Forces ?? new()).Copy();
        // A very large persistent command can hide separate fronts from the
        // locality checks. Re-form the colocated army layer before assigning
        // tasks again, then let the normal request pass rebuild clusters.
        bool reformLarge = persisted.Clusters.Any(c => c.Units.Length
            >= board.Policy.ForceLargeClusterUnitThreshold);
        var foundation = !reformLarge && board.ForceFoundation != null
            ? board.ForceFoundation
            : TacticalForceArmies.Form(board, token);
        var previous = persisted with
            { Armies = foundation.Armies, NextArmyId = foundation.NextArmyId };
        var bundles = previous.Armies.Select(a => new Bundle(a.Anchor, a.Units.Select(id => liveUnits[id]).ToArray())).ToArray();
        long nextId = previous.NextId;
        var list = previous.Clusters.Select(c => c with { Units = c.Units.Where(positions.ContainsKey).ToArray() }).ToList();
        if (reformLarge)
        {
            foreach (var oversized in list.Where(c => c.Units.Length >= board.Policy.ForceLargeClusterUnitThreshold).ToArray())
            {
                var sections = previous.Armies
                    .Where(a => a.Units.Any(oversized.Units.Contains))
                    .Select(a => a.Units.Where(oversized.Units.Contains).ToArray())
                    .Where(ids => ids.Length > 0).ToArray();
                if (sections.Length <= 1) continue;
                var first = sections[0];
                int oversizedIndex = list.FindIndex(c => c.Id == oversized.Id);
                list[oversizedIndex] = oversized with { Units = first, Task = "", SupportingTasks = [],
                    PlanKeys = [], Role = AiForceRole.Garrison, Anchor = positions[first[0]],
                    Target = positions[first[0]], Reason = "large command re-formed into local armies" };
                for (int i = 1; i < sections.Length; i++)
                {
                    if (nextId == long.MaxValue) throw new InvalidOperationException("Force identity space exhausted");
                    list.Add(oversized with { Id = nextId++, Units = sections[i], Task = "",
                        SupportingTasks = [], PlanKeys = [], Role = AiForceRole.Garrison,
                        Anchor = positions[sections[i][0]], Target = positions[sections[i][0]],
                        CreatedTurn = board.Turn, ChangedTurn = board.Turn,
                        Reason = "large command re-formed into local armies" });
                }
            }
        }
        workingGroups = list;
        var requests = Requests().OrderByDescending(t => t.Priority).ThenBy(t => t.Key, StringComparer.Ordinal).ToArray();
        tasks = requests.ToDictionary(t => t.Key, StringComparer.Ordinal);
        string taskSignature = "local-armies-v1:" + string.Join(';', requests.OrderBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => $"{t.Key}:{t.Role}:{t.Target}:{string.Join(',', t.Scope.Order())}"));
        var assigned = list.SelectMany(c => c.Units).ToHashSet();
        AiForceCluster Create(AiForceRole role, int source, string task = "", int target = -1)
        {
            if (nextId == long.MaxValue) throw new InvalidOperationException("Force identity space exhausted");
            var cluster = new AiForceCluster(nextId++, role, Home(source), source, target < 0 ? source : target,
                task, board.Turn, board.Turn, [], "standing local command", GuardAnchor: guardRegions.At(source));
            list.Add(cluster); return cluster;
        }
        int District(AiForceCluster c) => guardRegions.At(c.GuardAnchor >= 0 ? c.GuardAnchor : c.Anchor);
        AiForceCluster Garrison(int source) => list.FirstOrDefault(c => c.Task.Length == 0
                && c.Role == AiForceRole.Garrison && LocalMerge(c, source))
            ?? Create(AiForceRole.Garrison, source);
        void Replace(AiForceCluster cluster) { int at = list.FindIndex(c => c.Id == cluster.Id); list[at] = cluster; }
        foreach (int region in guardRegions.Centers) Garrison(region);
        foreach (var stack in bundles.Where(b => b.Units.Any(u => !assigned.Contains(u.Key))))
        {
            // Formation precedes mission matching, including for newborns.
            var recipient = list.Where(c => c.Units.Intersect(stack.Units.Select(u => u.Key)).Any())
                .OrderByDescending(c => c.Units.Intersect(stack.Units.Select(u => u.Key)).Count()).ThenBy(c => c.Id).FirstOrDefault()
                ?? Garrison(stack.Area);
            Replace(recipient with { Units = recipient.Units.Concat(stack.Units.Where(u => !assigned.Contains(u.Key))
                .Select(u => u.Key)).Order().ToArray() });
        }
        foreach (var cluster in list.ToArray())
        {
            bool obsolete = cluster.Task.Length > 0 && !tasks.ContainsKey(cluster.Task);
            var supporting = (cluster.SupportingTasks ?? []).Where(tasks.ContainsKey)
                .Where(key => !key.StartsWith("voyage/", StringComparison.Ordinal)).ToArray();
            int currentHome = cluster.Units.Select(id => Home(positions[id])).DefaultIfEmpty(Home(cluster.Anchor)).GroupBy(id => id)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
            if (obsolete || currentHome != cluster.Home || !supporting.SequenceEqual(cluster.SupportingTasks ?? []))
                Replace(cluster with { Home = currentHome, Task = obsolete ? supporting.FirstOrDefault() ?? "" : cluster.Task,
                    SupportingTasks = obsolete ? supporting.Skip(1).ToArray() : supporting,
                    Reason = obsolete ? "previous objective ended; available for reassignment" : "home closure changed" });
        }
        // A guard is local even after airborne deployment, a land closure split
        // or a newly captured island. Active expedition commands may span homes.
        foreach (var original in list.Where(c => c.Role == AiForceRole.Garrison).ToArray())
        {
            var guard = list.First(c => c.Id == original.Id);
            int anchor = board.Areas[guard.Anchor].Owner == board.Country ? guard.Anchor
                : guard.Units.Select(id => positions[id]).Order().FirstOrDefault(guard.Anchor);
            int district = guardRegions.At(anchor);
            guard = guard with { GuardAnchor = district, Home = Home(district), Anchor = anchor, Target = anchor };
            Replace(guard);
            var detached = guard.Units.Where(id => !LocalMerge(guard, positions[id])).ToArray();
            if (detached.Length == 0) continue;
            Replace(guard with { Units = guard.Units.Except(detached).ToArray() });
            foreach (var section in detached.GroupBy(id => positions[id]))
            {
                var local = Garrison(positions[section.First()]);
                Replace(local with { Units = local.Units.Concat(section).Order().ToArray() });
            }
        }
        foreach (var original in list.Where(c => c.Role == AiForceRole.Garrison && c.Task.Length == 0).OrderBy(c => c.Id).ToArray())
        {
            var guard = list.FirstOrDefault(c => c.Id == original.Id);
            if (guard == null) continue;
            var compatible = list.Where(c => c.Id > guard.Id && c.Role == AiForceRole.Garrison && c.Task.Length == 0
                && LocalMerge(guard, c.Anchor) && c.Units.All(id => LocalMerge(guard, positions[id]))).ToArray();
            Replace(guard with { Units = guard.Units.Concat(compatible.SelectMany(c => c.Units)).Distinct().Order().ToArray() });
            var merged = compatible.Select(c => c.Id).ToHashSet();
            list.RemoveAll(c => merged.Contains(c.Id));
        }
        // A wounded unit remains with its command for the turn in which the
        // command submits the rearward move. On the next organization pass,
        // detach it only after it has reached a rear recovery tile and the
        // cluster is not in immediate land contact. This preserves the
        // production/budget owner while the retreat is being executed.
        foreach (var original in list.Where(c => c.Task.Length > 0
            && c.Role is AiForceRole.Attack or AiForceRole.Defense or AiForceRole.Landing).ToArray())
        {
            var wounded = original.Units.Where(id => positions.TryGetValue(id, out int areaId)
                && board.Areas[areaId].Recovery > 0
                && !TacticalFrontline.Contact(board, board.Areas[areaId])
                && liveUnits.TryGetValue(id, out var unit)
                && unit.Hp <= unit.MaxHp * .25).ToArray();
            if (wounded.Length == 0) continue;
            double total = original.Units.Where(liveUnits.ContainsKey)
                .Sum(id => TacticalUnitStrength.EvaluatePower(liveUnits[id]));
            double leaving = wounded.Sum(id => TacticalUnitStrength.EvaluatePower(liveUnits[id]));
            if (total <= 0 || leaving >= total * .2) continue;
            Replace(original with { Units = original.Units.Except(wounded).ToArray(),
                Reason = "detached recovered wounded from an active command" });
            foreach (var section in wounded.GroupBy(id => positions[id]))
            {
                var existing = list.FirstOrDefault(c => c.Role == AiForceRole.Recovery
                    && c.Task.Length == 0 && c.Anchor == section.Key);
                var local = existing ?? Create(AiForceRole.Recovery, section.Key);
                Replace(local with { Role = AiForceRole.Recovery, Task = "", Anchor = section.Key,
                    Target = section.Key, Units = local.Units.Concat(section).Distinct().Order().ToArray(),
                    SupportingTasks = [], PlanKeys = [],
                    Reason = "recovery cluster seeking the nearest safe supply area" });
            }
        }
        // Recovery commands are fed by passive healing first. Once a unit is
        // healthy enough, return it to the nearest active non-garrison plan.
        foreach (var recovery in list.Where(c => c.Role == AiForceRole.Recovery).ToArray())
        {
            var ready = recovery.Units.Where(id => liveUnits.TryGetValue(id, out var unit)
                && positions.TryGetValue(id, out int area)
                && unit.Hp >= unit.MaxHp * (TacticalFrontline.Contact(board, board.Areas[area]) ? .5 : .8)).ToArray();
            if (ready.Length == 0) continue;
            var recipient = list.Where(c => c.Id != recovery.Id && c.Task.Length > 0
                    && c.Role is not (AiForceRole.Garrison or AiForceRole.Recovery))
                .OrderBy(c => c.Units.Select(id => positions.GetValueOrDefault(id, c.Anchor))
                    .DefaultIfEmpty(c.Anchor).Min(p => Math.Abs(p - recovery.Anchor))).ThenBy(c => c.Id)
                .FirstOrDefault();
            if (recipient == null) continue;
            Replace(recovery with { Units = recovery.Units.Except(ready).ToArray(),
                Reason = "healthy recovery units released to an active plan" });
            Replace(recipient with { Units = recipient.Units.Concat(ready).Distinct().Order().ToArray(),
                Reason = "received recovered units from the supply cluster" });
        }
        // Geography can change while a streaming voyage remains alive. Retain
        // its offshore wave, but return newly ineligible land armies to locality.
        foreach (var original in list.Where(c => tasks.TryGetValue(c.Task, out var task)
            && task.Role == AiForceRole.Landing).ToArray())
        {
            var invalid = original.Units.GroupBy(id => positions[id])
                .Where(g => !Fits(tasks[original.Task], new(g.Key, g.Select(id => liveUnits[id]).ToArray())))
                .SelectMany(g => g).ToArray();
            if (invalid.Length == 0) continue;
            Replace(original with { Units = original.Units.Except(invalid).ToArray() });
            foreach (var section in invalid.GroupBy(id => positions[id]))
            {
                var local = Garrison(section.Key);
                Replace(local with { Units = local.Units.Concat(section).Distinct().Order().ToArray() });
            }
        }
        bool review = reformLarge || previous.ReviewedTurn != board.Turn || previous.TaskSignature != taskSignature
            || liveUnits.Keys.Any(id => !assigned.Contains(id));
        // Plan assignment is a unified per-turn pass. A cluster having an
        // existing task must not suppress a newly created plan. Existing
        // serving commands are selected first, so the pass remains stable
        // when the request set has not changed.
        if (review || tasks.Count > 0)
        {
            foreach (var request in requests)
            {
                token.ThrowIfCancellationRequested();
                var serving = list.Where(c => c.Units.Length > 0
                    && c.Task == request.Key)
                    .OrderBy(c => TaskDistance(request, c.Anchor)).ThenBy(c => c.Id).ToArray();
                var recipient = serving.FirstOrDefault();
                // Elimination is a local pursuit of the target country's
                // remaining critical land. Do not preserve a stale nationwide
                // command merely because its task key survived the review.
                if (request.Intent is AiOperation { Elimination: not null }
                    && recipient != null && TaskDistance(request, recipient.Anchor)
                        > board.Policy.ForceReinforcementRadius)
                {
                    Replace(recipient with { Task = "", Role = AiForceRole.Garrison, Target = recipient.Anchor,
                        Anchor = recipient.Anchor, SupportingTasks = [], PlanKeys = [], Priority = 0,
                        Reason = "elimination objective moved beyond local command radius" });
                    recipient = null;
                }
                if (request.Intent is TacticalStrategicOperation { Goal: StrategicGoal.Capture or StrategicGoal.ExpandAdvantage }
                    && recipient != null && TaskDistance(request, recipient.Anchor)
                        > board.Policy.ForceReinforcementRadius)
                {
                    Replace(recipient with { Task = "", Role = AiForceRole.Garrison, Target = recipient.Anchor,
                        Anchor = recipient.Anchor, SupportingTasks = [], PlanKeys = [], Priority = 0,
                        Reason = "regional attack objective moved beyond local command radius" });
                    recipient = null;
                }
                if (recipient == null)
                {
                    // A non-empty active command belongs to its one primary
                    // plan. It may cooperate through fire proposals, but it
                    // is not reused as a second plan executor.
                    // Reuse a suitable released group as a whole. A promotion
                    // keeps its ID; splitting creates only the new child's ID.
                    recipient ??= list.Where(c => c.Role is not (AiForceRole.Garrison or AiForceRole.Recovery) && c.Task.Length == 0
                            && c.Units.Length > 0 && c.Units.GroupBy(id => positions[id]).All(g =>
                                Fits(request, new(g.Key, g.Select(id => liveUnits[id]).ToArray()))))
                        .OrderBy(c => TaskDistance(request, c.Anchor))
                        .ThenBy(c => c.Id).FirstOrDefault();
                    recipient ??= list.Where(c => c.Role == AiForceRole.Garrison && c.Task.Length == 0
                            && c.Units.Length > 0 && c.Units.GroupBy(id => positions[id]).All(g =>
                            PreferredTask(new(g.Key, g.Select(id => liveUnits[id]).ToArray()))?.Key == request.Key
                            || request.Role is AiForceRole.Attack or AiForceRole.Defense
                            && TaskDistance(request, g.Key) <= board.Policy.ForceReinforcementRadius))
                        .OrderBy(c => TaskDistance(request, c.Anchor)).ThenBy(c => c.Id).FirstOrDefault();
                    // A suitable donor may not exist yet. Keep the plan alive
                    // as an empty production command so its local recruitment
                    // budget and future recruits have an explicit owner.
                    recipient ??= Create(request.Role, request.Anchor, request.Key, request.Target);
                }
                // Priority chooses funding and reinforcement pressure; it does
                // not silently replace an unfinished primary task. Conversion
                // happens only after the old task is completed/invalidated.
                bool replacePrimary = recipient.Task.Length == 0 || !tasks.ContainsKey(recipient.Task);
                recipient = recipient with { Role = request.Role,
                    Anchor = request.Anchor,
                    Target = request.Target, Task = request.Key,
                    SupportingTasks = [],
                    Priority = request.Priority,
                    ChangedTurn = recipient.Task == request.Key ? recipient.ChangedTurn : board.Turn,
                    Reason = recipient.Role == AiForceRole.Garrison ? "standing garrison promoted to an active task"
                        : recipient.Task.Length == 0 ? "existing command reused for a new task" : "reassigned to one primary task" };
                Replace(recipient);
                double committed = Power(recipient);
                double need = Required(recipient);
                bool bootstrap = recipient.Units.Length == 0;
                var available = bundles.Where(b => b.Units.Any(u => !recipient.Units.Contains(u.Key)) && Fits(request, b))
                    .Select(b => (Bundle: b, Donors: list.Where(c => c.Units.Intersect(b.Units.Select(u => u.Key)).Any()).ToArray()))
                    .Where(p => p.Donors.All(d => d.Id == recipient.Id
                        || bootstrap && d.Role == AiForceRole.Garrison
                        || CanRelease(d, p.Bundle, request, list)))
                    .Where(p => p.Donors.Any(d => d.Task.Length > 0)
                        || PreferredTask(p.Bundle)?.Key == request.Key
                        // A newly created executor must be able to draft a
                        // fitting local guard even when that guard's previous
                        // preference was unrelated to the new plan.
                        || recipient.Units.Length == 0 && p.Donors.All(d => d.Role == AiForceRole.Garrison))
                    .Where(p => p.Donors.Any(d => d.Task.Length > 0)
                        || ClosestServing(request.Key, p.Bundle.Area, list)?.Id == recipient.Id)
                    .OrderBy(p => TransferCost(p.Bundle, p.Donors, request)).ThenBy(p => p.Bundle.Area).ToArray();
                foreach (var candidate in available)
                {
                    if (bootstrap && committed > 0) break;
                    if (committed >= need && candidate.Donors.Any(d => d.Task.Length > 0)) continue;
                    var ids = candidate.Bundle.Units.Select(u => u.Key).ToHashSet();
                    var donors = list.Where(c => c.Id != recipient.Id && c.Units.Any(ids.Contains)).ToArray();
                    if (donors.Any(d => !bootstrap && !CanRelease(d, candidate.Bundle, request, list))) continue;
                    foreach (var donor in donors)
                        Replace(donor with { Units = donor.Units.Where(id => !ids.Contains(id)).ToArray(),
                            Reason = "released a coherent stack after reserve and cohesion checks" });
                    recipient = recipient with { Units = recipient.Units.Concat(ids).Distinct().Order().ToArray(),
                        Reason = donors.Any(d => d.Role != AiForceRole.Garrison)
                            ? "reinforced by a justified split of an existing command" : "reinforced from local garrison" };
                    Replace(recipient);
                    committed = recipient.Units.Sum(id => TacticalUnitStrength.EvaluatePower(liveUnits[id]));
                }
                if (bootstrap && recipient.Units.Length == 0)
                {
                    // A new executor must not remain an empty shell. If the
                    // ordinary reserve check found no donor, force-transfer
                    // the nearest fitting garrison bundle as the initial
                    // cadre. Future production can then bind to this cluster.
                    var cadre = bundles
                        .Where(b => Fits(request, b))
                        .Select(b => (Bundle: b, Donors: list.Where(c => c.Role == AiForceRole.Garrison
                            && c.Units.Any(id => b.Units.Any(u => u.Key == id))).ToArray()))
                        .Where(p => p.Donors.Length > 0)
                        .OrderBy(p => TaskDistance(request, p.Bundle.Area)).ThenBy(p => p.Bundle.Area)
                        .FirstOrDefault();
                    if (cadre.Donors is { Length: > 0 })
                    {
                        var ids = cadre.Bundle.Units.Select(u => u.Key).ToHashSet();
                        foreach (var donor in cadre.Donors)
                            Replace(donor with { Units = donor.Units.Where(id => !ids.Contains(id)).ToArray(),
                                Reason = "one local cadre transferred to seed a new plan executor" });
                        recipient = recipient with { Units = ids.Order().ToArray(),
                            Reason = "new plan executor seeded from the nearest guard cadre" };
                        Replace(recipient);
                    }
                }
            }
            // A shared mission can have several separated commands. The main
            // request loop must not funnel fresh local armies into its first ID.
            foreach (var bundle in bundles)
            {
                var ids = bundle.Units.Select(u => u.Key).ToHashSet();
                var donors = list.Where(c => c.Units.Any(ids.Contains)).ToArray();
                if (donors.Length == 0 || donors.Any(c => c.Task.Length > 0)) continue;
                var preferred = PreferredTask(bundle);
                if (preferred == null || donors.Any(c => !CanRelease(c, bundle, preferred, list))) continue;
                var receiver = ClosestServing(preferred.Key, bundle.Area, list);
                if (receiver == null) continue;
                foreach (var donor in donors) Replace(donor with { Units = donor.Units.Where(id => !ids.Contains(id)).ToArray() });
                Replace(receiver with { Units = receiver.Units.Concat(ids).Distinct().Order().ToArray(),
                    Reason = "local army reinforced the nearest command serving its selected mission" });
            }
        }
        // Finished commands return their survivors to guard duty if no new task
        // reused them. Safe empty regions still retain a standing command.
        foreach (var released in list.Where(c => c.Role != AiForceRole.Garrison
            && c.Role != AiForceRole.Recovery && c.Task.Length == 0).ToArray())
        {
            foreach (var stack in released.Units.GroupBy(id => positions[id]))
            {
                var guard = Garrison(stack.Key);
                Replace(guard with { Units = guard.Units.Concat(stack).Distinct().Order().ToArray() });
            }
            list.RemoveAll(c => c.Id == released.Id);
        }
        foreach (int region in guardRegions.Centers) Garrison(region);
        // Remove empty obsolete guards, but never remove active understrength
        // commands: their production sites still request reinforcements.
        if (review) SplitDistantCommands(list, ref nextId);
        list.RemoveAll(c => c.Role == AiForceRole.Garrison && c.Units.Length == 0
            && !guardRegions.Centers.Contains(District(c)));
        var standingAreas = StandingAreas(list);
        list = list.Select(c => c with
        {
            // These legacy fields describe the current primary duty, never a
            // permanent command type or an old operation's rally location.
            Role = tasks.TryGetValue(c.Task, out var primaryDuty) ? primaryDuty.Role : c.Role,
            Anchor = tasks.TryGetValue(c.Task, out primaryDuty) ? primaryDuty.Anchor : c.Anchor,
            Target = tasks.TryGetValue(c.Task, out primaryDuty) ? primaryDuty.Target : c.Target,
            SupportingTasks = [],
            PlanKeys = Duties(c).Where(t => t.Intent != null)
                .Select(t => t.Intent.PlanKey).Distinct(StringComparer.Ordinal).Take(1).ToArray(),
            GuardAnchor = c.Task.Length == 0 ? District(c) : tasks.TryGetValue(c.Task, out var primary)
                && primary.SourceDistrict >= 0 ? primary.SourceDistrict : c.GuardAnchor,
            ProtectedAreas = Duties(c).Where(t => t.Intent is TacticalStrategicOperation { Goal: StrategicGoal.Protect })
                .SelectMany(t => ((TacticalStrategicOperation)t.Intent).ProtectedAreas).Distinct().Order().ToArray(),
            DepartureCoast = tasks.TryGetValue(c.Task, out var duty) ? duty.DepartureCoast : -1,
            Areas = c.Task.Length == 0 ? standingAreas.GetValueOrDefault(c.Id, [])
                : Duties(c).SelectMany(t => t.Scope).Distinct().Order().ToArray(),
            Priority = Duties(c).Select(t => t.Priority).DefaultIfEmpty(0).Max()
        }).ToList();
        groups = list.ToDictionary(c => c.Id);
        owners = list.SelectMany(c => c.Units.Select(id => (id, c))).ToDictionary(p => p.id, p => p.c);
        State = new() { NextId = nextId, NextArmyId = previous.NextArmyId, Armies = previous.Armies,
            ReviewedTurn = board.Turn, TaskSignature = taskSignature,
            Clusters = list.OrderBy(c => c.Id).ToArray(),
            Cooperation = previous.Cooperation.Where(r => r.ExpiresTurn >= board.Turn
                && list.Any(c => c.Id == r.FromCluster)).ToArray(),
            Theaters = list.GroupBy(c => c.Home).OrderBy(g => g.Key).Select(g => new AiForceTheater(g.Key,
                board.Areas.Where(a => a.Owner == board.Country && !a.Sea && Home(a.Id) == g.Key).Select(a => a.Id).ToArray(),
                g.Select(c => c.Id).Order().ToArray())).ToArray() };
        Signature = string.Join(';', State.Clusters.Select(c => $"{c.Id}:{c.Task}:{string.Join(',', c.SupportingTasks ?? [])}:{c.Target}:{string.Join(',', c.Units)}"));
    }

    private static string InputSignature(TacticalSnapshot snapshot)
    {
        var units = snapshot.Areas.Where(a => a.Enabled && !a.Spectator && a.Owner == snapshot.Country)
            .SelectMany(a => a.Units.Where(u => u.Hp > 0).Select(u => $"{u.Key}@{a.Id}"))
            .Order(StringComparer.Ordinal);
        var plans = (snapshot.CampaignState?.Plans ?? [])
            .Select(p => $"{p.PlanKey}/{p.Target}/{p.Activity}").Order(StringComparer.Ordinal);
        return $"{snapshot.Country}/{snapshot.Turn}/{string.Join(';', units)}/{string.Join(';', plans)}/"
            + (snapshot.LandingRegion?.Signature ?? "");
    }

}
