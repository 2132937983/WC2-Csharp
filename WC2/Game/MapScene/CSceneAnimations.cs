namespace WC2;

public sealed partial class CScene
{
    private readonly SortedSet<int> animatingAreas = new();
    private List<CArea> animationAreaList;
    private CArea animationFirstArea;
    private int animationAreaCount = -1;
    private bool indexedAnimationMode;
    internal int LastAnimationScanCount { get; private set; }

    private static bool HasAreaAnimation(CArea area) => area != null
        && (area.armyDrafting != null || area.armyMovingIn != null || area.armyMovingToFront != null);

    /// <summary>Fixed-screen automatic ground actions need no intermediate
    /// drawing. Commit their original callbacks once, in the same area order
    /// as the next skip tick; do not advance bombing, timers or execute actions.</summary>
    internal void SettleAutomaticGroundAction(int source, int target)
    {
        if (!g_GameManager.SkipMode || !g_GameManager.localHost) return;
        if (source > target) (source, target) = (target, source);
        void Settle(int id)
        {
            if (id >= 0 && id < areaList.Count && HasAreaAnimation(areaList[id])) areaList[id].Update(1f);
        }
        Settle(source);
        if (target != source) Settle(target);
    }

    internal void TrackAreaAnimation(CArea area)
    {
        if (!indexedAnimationMode) return;
        if (area.id >= 0 && area.id < areaList.Count && ReferenceEquals(areaList[area.id], area))
            animatingAreas.Add(area.id);
    }

    private void ResetAreaAnimations()
    {
        animatingAreas.Clear();
        animationAreaList = null;
        animationFirstArea = null;
        animationAreaCount = -1;
        indexedAnimationMode = false;
    }

    /// <summary>Skip mode visits running animations instead of scanning the map
    /// for each logic step. Time, completion callbacks and ascending area order
    /// stay unchanged, including a later area started by an earlier callback.</summary>
    private void UpdateAreaAnimations(float time)
    {
        int count = Math.Min(areaCount, areaList.Count);
        LastAnimationScanCount = 0;
        if (!g_GameManager.SkipMode)
        {
            indexedAnimationMode = false;
            for (int id = 0; id < count; id++)
            {
                LastAnimationScanCount++;
                if (HasAreaAnimation(areaList[id])) areaList[id].Update(time);
            }
            return;
        }
        var first = count > 0 ? areaList[0] : null;
        if (!indexedAnimationMode || animationAreaCount != count || !ReferenceEquals(animationAreaList, areaList)
            || !ReferenceEquals(animationFirstArea, first))
        {
            animatingAreas.Clear();
            for (int id = 0; id < count; id++)
            {
                LastAnimationScanCount++;
                if (HasAreaAnimation(areaList[id])) animatingAreas.Add(id);
            }
            animationAreaList = areaList;
            animationFirstArea = first;
            animationAreaCount = count;
            indexedAnimationMode = true;
        }
        int next = 0;
        while (next < count && animatingAreas.Count > 0)
        {
            var pending = animatingAreas.GetViewBetween(next, count - 1);
            if (pending.Count == 0) break;
            int id = pending.Min;
            next = id + 1;
            LastAnimationScanCount++;
            var area = areaList[id];
            if (HasAreaAnimation(area)) area.Update(time);
            if (!HasAreaAnimation(area)) animatingAreas.Remove(id);
        }
    }
}
