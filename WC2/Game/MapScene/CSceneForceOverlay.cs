using Microsoft.Xna.Framework;
using WC2.AI;

namespace WC2;

/// <summary>Display-only v6 command overlay. It is opt-in and cached by the
/// campaign signature, so normal rendering never scans force membership.</summary>
public sealed partial class CScene
{
    private readonly List<(Vector2 Start, Vector2 End, uint Color, float Width)> forceOverlayLines = [];
    private AiForceCluster forceOverlayCluster;
    private CCountry forceSelectionCountry;
    private AiForceState forceSelectionState;
    private AiForceCluster forceSelectionCluster;
    private long forceSelectionUnit;
    private AiForceCluster forceInfoCluster;
    private IReadOnlyList<string> forceInfoRows;
    private long forceInfoRevision = -1;
    private AiCampaignState forceInfoCampaign;
    private string forceInfoSignature;
    private AiCampaignState forceOverlayCampaign;
    private long forceOverlayRevision = -1;
    private int forceOverlayTurn = -1;
    private bool forceOverlayEnabled;

    /// <summary>Stable text rows for the future army-info panel and external
    /// debug tools. Building the rows is explicit; the renderer never calls it
    /// while the overlay is disabled.</summary>
    public IReadOnlyList<string> ForceOverlayInfo()
    {
        var cluster = SelectedForce();
        if (cluster == null) return [];
        var country = areaSelected.country;
        string signature = $"{cluster.Id}/{cluster.Task}/{string.Join(',', cluster.SupportingTasks ?? [])}/{string.Join(',', cluster.PlanKeys ?? [])}/{cluster.Target}/{cluster.DepartureCoast}";
        if (ReferenceEquals(forceInfoCluster, cluster) && forceInfoRevision == g_GameManager.ActionRevision
            && ReferenceEquals(forceInfoCampaign, country.AiCampaign) && forceInfoSignature == signature) return forceInfoRows;
        forceInfoCluster = cluster; forceInfoCampaign = country.AiCampaign; forceInfoSignature = signature; forceInfoRevision = g_GameManager.ActionRevision;
        // Build the same resolved goals that the arrow renderer uses. Text
        // must describe these records instead of independently guessing from
        // the raw task key.
        var goals = ForceGoals(country, cluster).ToArray();
        string TaskText(string key)
        {
            if (string.IsNullOrEmpty(key)) return "常态地区驻防";
            var goal = goals.FirstOrDefault(g => g.Task == key);
            var plan = country.AiCampaign.Plans.FirstOrDefault(p => p.PlanKey == key);
            if (plan == null)
            {
                if (goal.Task == key)
                    return goal.Kind switch
                    {
                        ForceGoalKind.Attack => "Attack [RegionalCapture]",
                        ForceGoalKind.Defense => "Defense [RegionalDefense]",
                        ForceGoalKind.Landing => "Landing",
                        ForceGoalKind.Elimination => "Elimination",
                        _ => key
                    };
                if (!key.StartsWith("voyage/", StringComparison.Ordinal)) return key;
                var members = cluster.Units.ToHashSet();
                bool embarked = areaList.Any(a => a.country == country && a.info.sea
                    && Enumerable.Range(0, a.armyCount).Any(slot => a.GetArmy(slot) is { } army
                        && members.Contains(army.instanceId) && !army.basicAbilities.IsNavy()));
                return cluster.DepartureCoast >= 0 && !embarked ? "登陆动员" : "建立陆战入口";
            }
            if (plan is AiOperation { Elimination: { } elimination }) return $"灭国 {elimination.Country}";
            string name = plan.PlanKind switch
            {
                AiLongTermKind.RegionalDefense => "区域防守", AiLongTermKind.RegionalCapture => "区域进攻",
                AiLongTermKind.Landing => "登陆", AiLongTermKind.SeaControl => "海权",
                AiLongTermKind.BridgeheadExpansion => "登陆场扩张", AiLongTermKind.AdvantageExpansion => "扩大优势",
                AiLongTermKind.Elimination => "灭国",
                _ => plan.PlanKind.ToString()
            };
            // Keep the enum as a stable fallback. Arrows use ForceGoals while
            // this panel resolves text through the plan list, so a transient
            // label lookup must not leave the task row without a readable
            // plan type.
            return $"{name} [{plan.PlanKind}]";
        }
        string Objective(string key)
        {
            var selected = goals.Where(g => g.Task == key).ToArray();
            var plan = country.AiCampaign.Plans.FirstOrDefault(p => p.PlanKey == key);
            if (plan is AiOperation { Elimination: { } elimination })
                return $"灭国 {elimination.Country}：" + (selected.Length == 0 ? "已无战败关键地块"
                    : string.Join("、", selected.Select(g => ForceAreaName(g.Area)).Distinct()));
            var defense = selected.Where(g => g.Kind == ForceGoalKind.Defense).ToArray();
            if (defense.Length > 0) return "防守：" + string.Join("、", defense.Select(g => ForceAreaName(g.Area)).Distinct());
            return selected.Length > 0 ? string.Join("、", selected.Select(g => ForceAreaName(g.Area)).Distinct())
                : key == cluster.Task ? ForceAreaName(cluster.Target) : "未指定地区";
        }
        var rows = new List<string> { $"{country.id} · 集群 {cluster.Id} · {cluster.Units.Length} 单位",
            $"主任务：{TaskText(cluster.Task)}", $"主目标：{Objective(cluster.Task)}" };
        if (cluster.DepartureCoast >= 0) rows.Add($"出发海岸：{ForceAreaName(cluster.DepartureCoast)}");
        // The raw key remains readable even when a localized label is absent
        // on a platform font or the plan snapshot is one revision behind.
        rows.Add($"Plan: {cluster.Task}");
        var supporting = (cluster.SupportingTasks ?? [])
            .Concat((cluster.PlanKeys ?? []).Where(key => key != cluster.Task))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (supporting.Length == 0) rows.Add("协同目标：无");
        for (int i = 0; i < supporting.Length; i++)
            rows.Add($"协同目标 {i + 1}：{TaskText(supporting[i])} → {Objective(supporting[i])}");
        rows.Add("主目标实线 · 协同目标虚线");
        rows.Add($"优先级 {cluster.Priority:0.0} · 来源 {ForceAreaName(cluster.GuardAnchor)}");
        return forceInfoRows = rows;
    }

    private enum ForceGoalKind { Attack, Defense, Landing, Elimination }
    private readonly record struct ForceGoal(int Area, ForceGoalKind Kind, string Task, bool Primary, string Country = null);
    private string ForceAreaName(int id)
    {
        var names = DocumentMap?.Attributes.Names;
        return id >= 0 && names != null && id < names.Length && !string.IsNullOrWhiteSpace(names[id])
            ? names[id] : $"地区 {id}";
    }
    private IEnumerable<ForceGoal> ForceGoals(CCountry country, AiForceCluster cluster)
    {
        var result = new List<ForceGoal>();
        foreach (string key in new[] { cluster.Task }.Concat(cluster.SupportingTasks ?? [])
            .Concat(cluster.PlanKeys ?? []).Where(k => !string.IsNullOrEmpty(k)).Distinct())
        {
            bool primary = key == cluster.Task;
            var plan = country.AiCampaign.Plans.FirstOrDefault(p => p.PlanKey == key);
            if (key.StartsWith("voyage/", StringComparison.Ordinal))
            { result.Add(new(cluster.Target, ForceGoalKind.Landing, key, primary)); continue; }
            if (plan is TacticalStrategicOperation { Goal: StrategicGoal.Protect } defense)
            {
                result.AddRange(defense.ProtectedAreas.Select(id => new ForceGoal(id, ForceGoalKind.Defense, key, primary)));
            }
            else if (plan is AiOperation { Elimination: { } goal })
            {
                var enemy = g_GameManager.FindCountry(goal.Country);
                if (enemy != null)
                    result.AddRange(areaList.Where(a => a.country == enemy && a.info.enable
                        && CountryDefeatRules.IsCritical(enemy.defeatType, a.info.sea, a.info.areaType, a.armyCount > 0))
                        .Select(a => new ForceGoal(a.id, ForceGoalKind.Elimination, key, primary, enemy.id)));
            }
            else if (plan != null)
                result.Add(new(plan.Target, plan.PlanKind == AiLongTermKind.Landing ? ForceGoalKind.Landing : ForceGoalKind.Attack, key, primary));
            else if (primary && key.Length == 0 && cluster.GuardAnchor >= 0)
                result.Add(new(cluster.GuardAnchor, ForceGoalKind.Defense, key, true));
        }
        // A force can briefly retain a valid regional task while the campaign
        // registry is being published. Keep the cluster's concrete target
        // visible during that transition instead of rendering an arrow with no
        // objective. The target is still validated against the live map.
        if (result.Count == 0 && cluster.Role == AiForceRole.Attack
            && cluster.Target >= 0 && cluster.Target < areaList.Count
            && areaList[cluster.Target]?.info.enable == true)
            result.Add(new(cluster.Target, ForceGoalKind.Attack, cluster.Task, true));
        return result.Where(g => g.Area >= 0 && g.Area < areaList.Count && areaList[g.Area].info.enable).Distinct();
    }

    private AiForceCluster SelectedForce()
    {
        var area = areaSelected;
        if (area?.country == null || SelectedArmyIndex < 0 || SelectedArmyIndex >= area.armyCount) return null;
        long id = area.GetArmy(SelectedArmyIndex)?.instanceId ?? 0;
        var state = area.country.AiCampaign?.Forces;
        if (id <= 0 || state == null) return null;
        if (forceSelectionUnit == id && forceSelectionCountry == area.country && ReferenceEquals(forceSelectionState, state))
            return forceSelectionCluster;
        forceSelectionUnit = id; forceSelectionCountry = area.country; forceSelectionState = state;
        return forceSelectionCluster = state.Clusters.FirstOrDefault(c => c.Units.Contains(id));
    }

    private static uint ForceColor(AiForceRole role) => role switch
    {
        AiForceRole.Garrison => 0xA0D0D0D0u,
        AiForceRole.Defense => 0xD0F0B040u,
        AiForceRole.Attack => 0xE0F05050u,
        AiForceRole.Landing => 0xE050C8F0u,
        AiForceRole.SeaControl => 0xE050A0F0u,
        _ => 0xA0FFFFFFu
    };

    private Vector2 ForcePoint(int areaId)
    {
        if (areaId < 0 || areaId >= areaList.Count || areaList[areaId] == null)
            return Vector2.Zero;
        if (DocumentMap != null)
            return DocumentMap.Anchor(areaId);
        return new(areaList[areaId].info.armyPos[0], areaList[areaId].info.armyPos[1]);
    }

    private void RebuildForceOverlay()
    {
        forceOverlayLines.Clear();
        var cluster = SelectedForce();
        if (cluster == null) return;
        var country = areaSelected.country;
        {
            var locations = new Dictionary<long, int>();
            for (int id = 0; id < areaList.Count; id++)
            {
                var area = areaList[id];
                if (area?.country != country) continue;
                for (int slot = 0; slot < area.armyCount; slot++)
                    if (area.GetArmy(slot) is { } army && army.instanceId > 0)
                        locations[army.instanceId] = id;
            }
            {
                var members = cluster.Units.Where(locations.ContainsKey).Select(id => locations[id]).Distinct().ToArray();
                if (members.Length == 0) return;
                Vector2 first = ForcePoint(members[0]);
                Vector2 Nearby(Vector2 point)
                {
                    if (mapWrapX && size[0] > 0)
                    {
                        float width = size[0];
                        point.X = first.X + (point.X - first.X - MathF.Round((point.X - first.X) / width) * width);
                    }
                    return point;
                }
                Vector2 mean = members.Select(id => Nearby(ForcePoint(id))).Aggregate(Vector2.Zero, (sum, p) => sum + p) / members.Length;
                Vector2 center = members.Select(id => Nearby(ForcePoint(id))).OrderBy(p => Vector2.DistanceSquared(p, mean)).First();
                uint color = ForceColor(cluster.Role);
                foreach (int member in members)
                {
                    Vector2 point = Nearby(ForcePoint(member));
                    if (Vector2.DistanceSquared(center, point) < 1) continue;
                    forceOverlayLines.Add((center, point, color, cluster.Role == AiForceRole.Garrison ? 1.5f : 3f));
                }
                // A short double segment marks the command anchor without
                // adding labels or allocating sprites every frame.
                forceOverlayLines.Add((center + new Vector2(-8, -8), center + new Vector2(8, 8), color, 2f));
                forceOverlayLines.Add((center + new Vector2(-8, 8), center + new Vector2(8, -8), color, 2f));
                float pixel = 1 / Math.Max(.001f, camera.scale);
                foreach (var goal in ForceGoals(country, cluster))
                {
                    Vector2 point = Nearby(ForcePoint(goal.Area));
                    float width = goal.Primary ? 3f : 1.5f;
                    void GoalLine(Vector2 start, Vector2 end, uint lineColor)
                    {
                        if (goal.Primary) { forceOverlayLines.Add((start, end, lineColor, width)); return; }
                        float distance = Vector2.Distance(start, end);
                        int count = Math.Clamp((int)(distance / (10 * pixel)), 1, 48);
                        for (int dash = 0; dash < count; dash++)
                            forceOverlayLines.Add((Vector2.Lerp(start, end, dash / (float)count),
                                Vector2.Lerp(start, end, (dash + .55f) / count), lineColor, width));
                    }
                    if (goal.Kind == ForceGoalKind.Defense)
                    {
                        // A closed shield marks the protected location, not
                        // a move/attack instruction toward it.
                        var a = point + new Vector2(-10, -10) * pixel;
                        var b = point + new Vector2(10, -10) * pixel;
                        var c = point + new Vector2(0, 14) * pixel;
                        GoalLine(a, b, 0xE0FFD060u);
                        GoalLine(b, c, 0xE0FFD060u);
                        GoalLine(c, a, 0xE0FFD060u);
                        continue;
                    }
                    Vector2 delta = point - center;
                    float length = delta.Length();
                    if (length < 2 * pixel) continue;
                    Vector2 direction = delta / length;
                    Vector2 end = point - direction * Math.Min(length * .15f, 10 * pixel);
                    Vector2 normal = new(-direction.Y, direction.X);
                    uint arrowColor = goal.Kind == ForceGoalKind.Elimination ? 0xE0E090FFu
                        : goal.Kind == ForceGoalKind.Landing ? 0xE060D0FFu : 0xE0FF6850u;
                    Vector2 start = center;
                    if (!goal.Primary) { start += normal * 5 * pixel; end += normal * 5 * pixel; }
                    GoalLine(start, end, arrowColor);
                    float head = Math.Min(length * .2f, 12 * pixel);
                    forceOverlayLines.Add((end, end - direction * head + normal * head * .5f, arrowColor, width));
                    forceOverlayLines.Add((end, end - direction * head - normal * head * .5f, arrowColor, width));
                }
            }
        }
    }

    private void RenderForceOverlay()
    {
        bool enabled = g_GameSettings.AiForceDebugEnabled;
        var selected = enabled ? SelectedForce() : null;
        if (!enabled || selected == null)
        {
            forceOverlayEnabled = false;
            forceOverlayLines.Clear();
            return;
        }
        if (!forceOverlayEnabled || forceOverlayRevision != g_GameManager.ActionRevision
            || forceOverlayTurn != g_GameManager.currentTurnNumMinusOne || !ReferenceEquals(forceOverlayCluster, selected)
            || !ReferenceEquals(forceOverlayCampaign, areaSelected.country.AiCampaign))
        {
            forceOverlayEnabled = true;
            forceOverlayRevision = g_GameManager.ActionRevision;
            forceOverlayTurn = g_GameManager.currentTurnNumMinusOne;
            forceOverlayCluster = selected;
            forceOverlayCampaign = areaSelected.country.AiCampaign;
            RebuildForceOverlay();
        }
        var graphics = ecGraphics.Instance();
        float pixel = 1 / Math.Max(.001f, camera.scale);
        // Highlight only this command's standing district, never every faction.
        if (selected.Task.Length == 0 && selected.Areas is { Length: > 0 })
            foreach (int id in selected.Areas)
            {
                if (id < 0 || id >= areaCount || !areaList[id].info.enable) continue;
                var point = ForcePoint(id);
                RenderCombatRange(point.X, point.Y, 4 * pixel, 6 * pixel, 0x80D0D0D0u);
            }
        foreach (var line in forceOverlayLines)
            graphics.RenderLine(line.Start.X, line.Start.Y, line.End.X, line.End.Y,
                line.Color, line.Width * pixel);
    }
}
