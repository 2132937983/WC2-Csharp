namespace WC2;

/// <summary>Area selection, targets and combat range queries (CSceneSelection.cpp).</summary>
public sealed partial class CScene
{
    /// <summary>Computes and stores the target arrow vertices between two areas.</summary>
    /// <param name="startAreaId">Arrow start area.</param>
    /// <param name="targetAreaId">Arrow end area.</param>
    public void CreateArrow(int startAreaId, int targetAreaId)
    {
        float vectorX = 0.0f;
        float vectorY = 0.0f;
        CArea startArea = GetArea(startAreaId);
        CArea targetArea = GetArea(targetAreaId);
        float startX = DocumentMap?.Anchor(startAreaId).X ?? startArea.info.armyPos[0];
        float startY = DocumentMap?.Anchor(startAreaId).Y ?? startArea.info.armyPos[1];
        float endX = DocumentMap?.Anchor(targetAreaId).X ?? targetArea.info.armyPos[0];
        float endY = DocumentMap?.Anchor(targetAreaId).Y ?? targetArea.info.armyPos[1];
        float yDif = endY - startY;
        float xDif = endX - startX;
        float length = MathF.Sqrt(xDif * xDif + yDif * yDif);
        float distance = length > 0 ? 1 / length : 0;
        float halfWidth = DocumentMap == null ? 22 : Math.Min(length * .22f,
            Math.Min(DocumentMap.RecruitIndicatorScale(startAreaId, 1),
                DocumentMap.RecruitIndicatorScale(targetAreaId, 1)) * .3f);
        vectorX = xDif * distance;
        vectorY = yDif * distance;
        // hgeVector::Rotate(1.5708f): rotate the unit direction by 90 degrees.
        {
            const float a = 1.5708f;
            float rx = vectorX * MathF.Cos(a) - vectorY * MathF.Sin(a);
            float ry = vectorX * MathF.Sin(a) + vectorY * MathF.Cos(a);
            vectorX = rx;
            vectorY = ry;
        }

        targetArea.arrowStartOffset[0] = startX + vectorX * halfWidth;
        targetArea.arrowStartOffset[1] = startY + vectorY * halfWidth;
        targetArea.arrowStartOffsetMinus[0] = startX - vectorX * halfWidth;
        targetArea.arrowStartOffsetMinus[1] = startY - vectorY * halfWidth;
        targetArea.arrowEndOffset[0] = endX + vectorX * halfWidth;
        targetArea.arrowEndOffset[1] = endY + vectorY * halfWidth;
        targetArea.arrowEndOffsetMinus[0] = endX - vectorX * halfWidth;
        targetArea.arrowEndOffsetMinus[1] = endY - vectorY * halfWidth;
        arrowTimer = 0.2f;
    }

    /// <summary>Converts the range stored in the army xml to a topological distance (1000 = one cell).</summary>
    private static float GraphRangeToCells(float range)
    {
        // 1000 always means one cell; the old cell-count format is no longer accepted.
        if (!float.IsFinite(range))
            return range;
        return range / 1000.0f;
    }

    /// <summary>Circle ranges are configured as 1000 = map distance 100; the spatial index uses map units.</summary>
    private static float CircleRangeToMapDistance(float range)
    {
        return range / 10.0f;
    }

    /// <summary>
    /// Generates the candidate target areas from the attack mode and range configuration of a unit.
    /// Graph ranges use BFS, circle ranges use the CScene spatial index; only spatial reachability is
    /// computed here, not alliances, unit state or whether the target is garrisoned.
    /// </summary>
    /// <param name="startAreaId">Area of the attacking unit.</param>
    /// <param name="profile">Attack profile of the unit.</param>
    /// <param name="country">Country used to resolve radius-source="country".</param>
    /// <returns>Ids of the areas inside the range.</returns>
    public List<int> GetCombatTargetAreas(int startAreaId, ArmyCombatProfile profile, CCountry country)
    {
        // Invalid start area.
        if (startAreaId < 0 || startAreaId >= areaList.Count || GetArea(startAreaId) == null)
            return new List<int>();

        ArmyCombatRange range = profile.range;

        // Circle radius: use the circle query.
        if (range.shape == COMBAT_RANGE_CIRCLE)
        {
            float maxDistance = range.maxRange;
            if (range.radiusFromCountry && country != null)
                maxDistance = country.AirstrikeRadius();
            float minDistance = CircleRangeToMapDistance(range.minRange);
            if (!range.radiusFromCountry)
                maxDistance = CircleRangeToMapDistance(maxDistance);
            return GetAreasInCircleRange(startAreaId, minDistance, maxDistance, range.maxInclusive);
        }

        // Otherwise topological.
        float minCells = Math.Max(0.0f, GraphRangeToCells(range.minRange));
        float maxCells = GraphRangeToCells(range.maxRange);
        int minDepth = float.IsFinite(minCells)
                       ? (int)MathF.Ceiling(minCells)
                       : Math.Max(0, GetNumAreas()) + 1;
        int maxDepth;
        if (float.IsFinite(maxCells))
        {
            maxDepth = (int)MathF.Ceiling(Math.Max(0.0f, maxCells));
            if (!range.maxInclusive && maxDepth > 0 && maxDepth >= maxCells)
                --maxDepth;
        }
        else
        {
            maxDepth = Math.Max(0, GetNumAreas());
        }

        // BFS: collect every area inside the topological attack range.
        return BFS(startAreaId, maxDepth, (AreaBFSNode<int> node) =>
        {
            if (node.depth == 0 || node.depth < minDepth || node.depth > maxDepth)
                return false;
            return true;
        });
    }

    /// <summary>
    /// Shortest topological distance between two areas (number of adjacency edges); -1 when invalid or unreachable.
    /// BFS reaches the target first with the shortest distance.
    /// </summary>
    public int GetTopologicalDistance(int startAreaId, int targetAreaId)
    {
        int areaCount = GetNumAreas();
        if (startAreaId < 0 || targetAreaId < 0 ||
            startAreaId >= areaCount || targetAreaId >= areaCount ||
            GetArea(startAreaId) == null ||
            GetArea(targetAreaId) == null)
        {
            return -1;
        }
        if (startAreaId == targetAreaId)
            return 0;

        int distance = -1;
        int maxDepth = Math.Max(0, areaCount);
        BFS(startAreaId, maxDepth, (AreaBFSNode<int> node) =>
        {
            if (node.id == targetAreaId && distance < 0)
                distance = node.depth;
            return false;
        });
        return distance;
    }

    public int SelectedArmyIndex { get; private set; }
    public UnitMovementRange SelectedMovementRange { get; private set; }

    /// <summary>Inspect a foreign stack slot without reordering or changing its units.</summary>
    public void InspectSelectedArmy(int index)
    {
        if (areaSelected == null || index < 0 || index >= areaSelected.armyCount)
            return;
        SelectedArmyIndex = index;
        ResetTarget();
    }

    /// <summary>Computes the moveable and attackable targets of the selected area.</summary>
    /// <param name="startArea">Currently selected start area.</param>
    public void SetSelAreaTargets(CArea startArea)
    {
        if (startArea == null || startArea.country == null || g_GameManager.AIAction)
            return;
        CArmy army = startArea.GetArmy(SelectedArmyIndex);
        if (army?.basicAbilities == null)
            return;

        // Off-turn units have zero remaining movement. Inspection shows their next-turn
        // capability without changing the actual unit or granting action authority.
        bool inspection = g_GameManager.GetNumCountries() == 0
            || startArea.country != g_GameManager.GetPlayerCountry() || startArea.country.ai;
        int movement = inspection ? army.basicAbilities.movement : army.active ? army.movement : 0;
        if (inspection && startArea.info.sea)
            movement = Math.Min(movement, 1);
        SelectedMovementRange = UnitMovementRange.Search(this, startArea.id, army, movement,
            adjacentOnly: !g_GameSettings.enhancedMovement);
        foreach (int target in SelectedMovementRange.Destinations)
        {
            GetArea(target).targetType = 3;
            CreateArrow(SelectedMovementRange.Previous[target], target);
        }

        // The attack mode decides the target arrow: direct attacks use type0 (targetType 4);
        // projectile/harassment use type1 and air strikes type2, both targetType 2, so they
        // share the yellow ranged arrow.
        ArmyCombatProfile attack = army.basicAbilities.combat.attack;
        SelectedMovementRange.FindAttackOrigins(this, army, startArea.country,
            includeMovement: g_GameSettings.enhancedMovement);
        foreach (var (target, origin) in SelectedMovementRange.AttackOrigins)
        {
            CArea targetArea = GetArea(target);
            if (attack.mode == COMBAT_ATTACK_DIRECT)
            {
                targetArea.targetType = 4;
                CreateArrow(origin, target);
            }
            else
            {
                targetArea.targetType = 2;
            }
        }
    }

    /// <summary>Checks whether the army can move to the target area.</summary>
    public bool CheckMoveable(int StartAreaID, int TargetAreaID, int ArmyIndex)
    {
        if (!CheckAdjacent(StartAreaID, TargetAreaID))
            return false;
        return CActionAssist.Instance().aiCheckMoveable(StartAreaID, TargetAreaID, ArmyIndex, StartAreaID);
    }

    /// <summary>
    /// Checks whether the army can attack the target area based on the map relation between the
    /// two areas (defined in fights/FightAssist.cpp in the C++).
    /// </summary>
    /// <param name="StartAreaID">Attacking area.</param>
    /// <param name="TargetAreaID">Attacked area.</param>
    /// <param name="ArmyIndex">Index of the unit in the stack.</param>
    public bool CheckAttackable(int StartAreaID, int TargetAreaID, int ArmyIndex)
    {
        if (!CActionAssist.Instance().aiCheckAttackable(StartAreaID, TargetAreaID, ArmyIndex, StartAreaID))
            return false;
        CArea StartArea = g_Scene.GetArea(StartAreaID);
        if (StartArea == null || StartArea.GetArmy(ArmyIndex) == null ||
            StartArea.GetArmy(ArmyIndex).basicAbilities == null ||
            StartArea.country == null)
        {
            return false;
        }
        ArmyCombatProfile attack = StartArea.GetArmy(ArmyIndex).basicAbilities.combat.attack;
        List<int> targets = GetCombatTargetAreas(StartAreaID, attack, StartArea.country);
        return targets.Contains(TargetAreaID);
    }

    /// <summary>Clears the target marks of every area.</summary>
    public void ClearTargets()
    {
        SelectedMovementRange = null;
        int validAreaCount = Math.Min(areaCount, areaList.Count);
        for (int areaId = 0; areaId < validAreaCount; ++areaId)
        {
            CArea area = areaList[areaId];
            if (area != null)
                area.targetType = 0;
        }
    }

    /// <summary>Cancels the current area selection.</summary>
    public void UnselectArea()
    {
        if (areaSelected == null)
            return;

        areaSelected.selected = false;
        areaSelected = null;
        ClearTargets();
    }

    /// <summary>Selects an area and refreshes the target marks.</summary>
    public void SelectArea(CArea area)
    {
        if (area == null)
            return;

        UnselectArea();
        SelectedArmyIndex = 0;
        areaSelected = area;
        area.selected = true;
        SetSelAreaTargets(area);
    }

    /// <summary>Selects an area by id and refreshes the target marks.</summary>
    public void SelectArea(int areaId)
    {
        if (areaId < 0 || areaId >= areaList.Count)
            return;
        SelectArea(GetArea(areaId));
    }

    /// <summary>Recomputes the target marks of the selected area.</summary>
    public void ResetTarget()
    {
        ClearTargets();
        if (areaSelected != null)
            SetSelAreaTargets(areaSelected);
    }

    /// <summary>Currently selected area, or null.</summary>
    public CArea GetSelectedArea()
    {
        return areaSelected;
    }
}
