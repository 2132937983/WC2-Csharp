namespace WC2.AI;

/// <summary>An AI landing preference, not a game capacity rule. Keep a local
/// recruit slot while a verified affordable production package can use it.
/// There is no per-turn landing lock: fresh occupancy is examined every batch.</summary>
internal static class TacticalLandingBatches
{
    internal static int ReservedSlots(TacticalSnapshot board, TacticalArea target)
    {
        if (!board.AdaptivePlanning || target.Sea || board.Policy.LandingRecruitmentSlots == 0)
            return 0;
        bool Affordable(int money, int industry) => money <= board.Money && industry <= board.Industry;
        if (board.Cards.Concat(board.CoverRecruits ?? []).Any(c => c.Area == target.Id && c.Recruit != null
            && c.Deployment == null && !c.Recruit.Definition.IsNavy() && Affordable(c.Money, c.Industry)))
            return board.Policy.LandingRecruitmentSlots;
        var options = board.Expeditions?.Ground?.GetValueOrDefault(target.Id)
            ?? board.LocalProductionSites?.GetValueOrDefault(target.Id);
        if (options?.Options.Any(o => o.Site == target.Id && o.Recruits != null && o.Recruits.Choices.Any(c =>
                c.Recruit != null && !c.Recruit.Definition.IsNavy()
                && Affordable(o.Builds.Sum(b => b.Money) + c.Money, o.Builds.Sum(b => b.Industry) + c.Industry))) == true)
            return board.Policy.LandingRecruitmentSlots;
        return 0;
    }

    internal static bool HasRoom(TacticalSnapshot board, TacticalArea target) => !board.AdaptivePlanning
        || target.Units.Length < AREA_RENDER_ARMY_LIMIT - ReservedSlots(board, target);

    internal static bool CanLeaveSea(TacticalSnapshot board, TacticalArea source, long key)
    {
        if (!board.AdaptivePlanning || !source.Sea)
            return true;
        var actor = source.Units.FirstOrDefault(u => u.Key == key);
        if (actor == null || TacticalCoverGuard.NeedsScreen(actor, board.Policy))
            return true;
        var remaining = source.Units.Where(u => u.Key != key && u.Hp > 0).ToArray();
        return !remaining.Any(u => TacticalCoverGuard.NeedsScreen(u, board.Policy))
            || remaining.Any(u => !TacticalCoverGuard.NeedsScreen(u, board.Policy));
    }

    internal static bool Allows(TacticalSnapshot board, IReadOnlyList<TacticalCommand> commands)
    {
        if (!board.AdaptivePlanning || !commands.Any(c => c.Action == AiAction.Move && c.Destination >= 0
            && board.Areas[c.Source].Sea && !board.Areas[c.Destination].Sea))
            return true;
        var waves = new Dictionary<int, int>();
        var counts = new Dictionary<int, int>();
        var owned = new HashSet<int>();
        var actors = new Dictionary<long, bool>();
        int Count(int id) => counts.GetValueOrDefault(id, board.Areas[id].Units.Length);
        var remaining = board;
        foreach (var command in commands)
        {
            if (command.Card is { } card)
            {
                remaining = remaining with
                {
                    Money = remaining.Money - card.Money,
                    Industry = remaining.Industry - card.Industry
                };
                if (card.Recruit != null)
                {
                    counts[command.Target] = Count(command.Target) + 1;
                    if (command.ProducesUnitKey < -1)
                        actors[command.ProducesUnitKey] = card.Recruit.Definition.IsNavy();
                }
            }
            if (command.Action != AiAction.Move || command.Destination < 0)
                continue;
            bool navy;
            if (!actors.TryGetValue(command.UnitKey, out navy))
            {
                var unit = board.Areas[command.Source].Units.FirstOrDefault(u => u.Key == command.UnitKey);
                if (unit == null)
                    continue;
                navy = unit.Definition.IsNavy();
            }
            int target = command.Destination;
            if (!navy && board.Areas[command.Source].Sea && !board.Areas[target].Sea)
            {
                int count = waves.GetValueOrDefault(target) + 1;
                if (count > board.Policy.LandingBatchSize)
                    return false;
                if (board.Areas[target].Owner != board.Country && !owned.Contains(target))
                {
                    counts[target] = 0;
                    owned.Add(target);
                }
                if (Count(target) >= AREA_RENDER_ARMY_LIMIT - ReservedSlots(remaining, board.Areas[target]))
                    return false;
                waves[target] = count;
            }
            counts[command.Source] = Count(command.Source) - 1;
            counts[target] = Count(target) + 1;
        }
        return true;
    }
}
