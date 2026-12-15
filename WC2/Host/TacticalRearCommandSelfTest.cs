using WC2.AI;

namespace WC2;

internal static class TacticalRearCommandSelfTest
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Rear delegation: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var policy = new AiPolicy();
        var map = Enumerable.Range(0, 14).Select(id => new RearArea(id, id == 0 ? 1 : 0, id == 0 ? 2 : 1,
            true, false, new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 14).ToArray())).ToArray();
        RearCountry[] countries = [new(0, 1, 300, 40), new(2, 1, 0, 60), new(1, 2, 100, 100)];
        var rear = TacticalRearDelegation.Assess(0, 1, policy, countries, map);
        Check(rear.Contains(7) && !rear.Contains(6),
            "dominant coalition delegates units six edges behind its border, including the exact depth threshold");
        Check(TacticalRearDelegation.Assess(0, 1, policy, countries.Select(c => c.Id == 0 ? c with { Economy = 220 } : c).ToArray(), map).Count == 0,
            "economic dominance must strictly exceed the configured multiplier, not merely equal it");
        Check(TacticalRearDelegation.Assess(0, 1, policy, countries.Append(new RearCountry(3, 3, 100, 100)).ToArray(), map).Count == 0,
            "all hostile coalitions are summed instead of selecting one weak opponent");
        Check(TacticalRearDelegation.Assess(0, 1, policy, countries.Select(c => c.Id == 0 ? c with { Units = 39 } : c).ToArray(), map).Count == 0,
            "a country below forty percent of its coalition unit count keeps full tactical control");
        Check(TacticalRearDelegation.Assess(0, 1, policy with { RearCommandMode = 0 }, countries, map).Count == 0,
            "rear delegation can be disabled without changing the AI engine");
        var holds = TacticalRearDelegation.Assess(0, 1, policy with { RearCommandMode = 2 }, countries, map);
        Check(holds.Contains(11) && !holds.Contains(10),
            "rear holding uses the separate deeper ten-edge default threshold");
        Check(TacticalRearDelegation.Assess(0, 1, policy with { RearDominanceRatio = 4 }, countries, map).Count == 0,
            "dominance multiplier is a real configurable preference");
        var alliedBorder = map.Select(a => a.Id <= 6 && a.Owner == 0 ? a with { Owner = 2 } : a).ToArray();
        Check(TacticalRearDelegation.Assess(0, 1, policy, countries, alliedBorder).Contains(7),
            "rear depth follows the coalition frontier through allied territory");
        var whiteBorder = map.Select(a => a.Id == 8 ? a with { Owner = -1, Alliance = -1 } : a).ToArray();
        Check(!TacticalRearDelegation.Assess(0, 1, policy, countries, whiteBorder).Contains(7),
            "an unowned expansion frontier prevents nearby units being mistaken for deep rear");
        Check(TacticalRearDelegation.Assess(0, 1, policy, countries.Append(new RearCountry(3, 3, 100000, 100000, true)).ToArray(), map).Contains(7),
            "observers and defeated countries do not contribute opposition wealth or coalition unit counts");

        var owner = g_GameManager.allCountry[0];
        int money = owner.money, industry = owner.industry;
        var active = g_Scene.areaList.SelectMany(a => Enumerable.Range(0, a.armyCount).Select(a.GetArmy))
            .ToDictionary(u => u, u => u.active);
        var action = CActionAI.Instance().SelectRearUnitAction(owner, new HashSet<int> { 0 });
        Check(action == null || action.startAreaId == 0 && action.cardId == INVALID_CARD
            && action.actionType is ActionNode.MOVE_NODE or ActionNode.ATTACK_NODE,
            "scoped legacy dispatch can only move or attack with units in explicitly delegated source areas");
        Check(owner.money == money && owner.industry == industry && active.All(p => p.Key.active == p.Value),
            "legacy rear selection spends nothing and does not mutate any unit before normal action execution");
        Check(CActionAI.Instance().SelectRearUnitAction(owner, new HashSet<int>()) == null,
            "an empty delegation cannot fall back to ordering a frontline unit or buying cards");
        return checks;
    }
}
