namespace WC2.AI;

/// <summary>Compare complete build/draft packages. Extra building levels do not
/// belong to a military purchase when the exact same recruit is already legal
/// through a shorter, no-more-expensive chain. Economy has its own planner.</summary>
internal static class TacticalProductionOptions
{
    internal static IEnumerable<TacticalFootholdOption> MinimalRecruitChains(TacticalFootholdOptions options)
    {
        var choices = options.Options.SelectMany(option => option.Recruits.Choices.Select(recruit =>
            (Option: option, Recruit: recruit, Money: option.Builds.Sum(c => c.Money) + recruit.Money,
                Industry: option.Builds.Sum(c => c.Industry) + recruit.Industry))).ToArray();
        var groups = choices.GroupBy(c => (c.Option.MoveDestination, c.Option.Site, c.Recruit.CardId, c.Recruit.Recruit))
            .ToDictionary(g => g.Key, g => g.ToArray());
        foreach (var option in options.Options)
        {
            var recruits = option.Recruits.Choices.Where(recruit => !groups[
                (option.MoveDestination, option.Site, recruit.CardId, recruit.Recruit)].Any(other =>
                other.Option.Builds.Count <= option.Builds.Count
                && other.Money <= option.Builds.Sum(c => c.Money) + recruit.Money
                && other.Industry <= option.Builds.Sum(c => c.Industry) + recruit.Industry
                && (other.Option.Builds.Count < option.Builds.Count
                    || other.Money < option.Builds.Sum(c => c.Money) + recruit.Money
                    || other.Industry < option.Builds.Sum(c => c.Industry) + recruit.Industry))).ToArray();
            if (recruits.Length == option.Recruits.Choices.Count) yield return option;
            else if (recruits.Length > 0 || option.Builds.Count == 0 || option.AirOperations?.Length > 0)
                yield return option with { Recruits = new(recruits) };
        }
    }
}
