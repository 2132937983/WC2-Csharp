using System.Text.Json;
using WC2.AI;

namespace WC2;

internal static class TacticalForceFormationSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Local army formation: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var definition = TacticalDefinitions.Copy(template.Areas[0].Units[0].Definition);
        TacticalUnit Unit(long id, int slot = 0) => template.Areas[0].Units[0] with { Key = id, Slot = slot, Definition = definition };
        var areas = Enumerable.Range(0, 15).Select(id => template.Areas[0] with
        {
            Id = id, Owner = id < 13 ? 0 : 1, Alliance = id < 13 ? 1 : 2, Sea = false,
            X = id * 100, Y = 0, StrategicValue = id is 0 or 12 ? 500 : 20,
            Neighbors = id == 13 ? [0] : id == 14 ? [12]
                : id == 0 ? [1,13] : id == 12 ? [11,14] : [id-1,id+1],
            Units = id == 0 ? [Unit(101), Unit(102, 1)] : id == 12 ? [Unit(103)] : []
        }).ToArray();
        var board = template with { Areas = areas, CampaignState = new(), ForceFoundation = null, LandingRegion = null,
            Topology = null, Organization = null, LandingAccess = null, Turn = 0 };
        var foundation = TacticalForceArmies.Form(board, CancellationToken.None);
        Check(foundation.Armies.Length == 2 && foundation.Armies.Single(a => a.Anchor == 0).Units.SequenceEqual([101L,102L])
            && foundation.Clusters.Length == 0,
            "formation creates one local army per occupied cell without consulting or generating missions");
        var prepared = TacticalLongTermPlanning.Prepare(board, CancellationToken.None);
        Check(prepared.ForceFoundation.Clusters.Length > 0 && prepared.ForceFoundation.Clusters.All(c => c.Task.Length == 0)
            && prepared.ForceFoundation.Clusters.SelectMany(c => c.Units).Order().SequenceEqual([101L,102L,103L]),
            "the real planning entry establishes local command seeds before generating maritime or land plans");
        var repeated = TacticalForceArmies.Form(board with { CampaignState = new() { Forces = foundation } }, CancellationToken.None);
        Check(repeated.NextArmyId == foundation.NextArmyId && repeated.Armies.Select(a => a.Id).SequenceEqual(foundation.Armies.Select(a => a.Id)),
            "local army identities survive repeated observation without allocating new IDs");
        var moved = board with { Areas = areas.Select(a => a.Id == 0 ? a with { Units = [Unit(101)] }
                : a.Id == 1 ? a with { Units = [Unit(102)] } : a).ToArray(), CampaignState = new() { Forces = foundation } };
        var divided = TacticalForceArmies.Form(moved, CancellationToken.None);
        Check(divided.Armies.Length == 3 && divided.Armies.Single(a => a.Units.Contains(101)).Id == foundation.Armies[0].Id
            && divided.Armies.Single(a => a.Units.Contains(102)).Id != foundation.Armies[0].Id,
            "a physical split retains one army identity and creates a child instead of binding distant members together");
        var copied = foundation.Copy(); copied.Armies[0].Units[0] = 999;
        Check(foundation.Armies[0].Units[0] == 101, "local army membership arrays are detached for planning and persistence");
        var relocated = new TacticalForceOrganization(board with { Areas = areas.Select(a => a.Id == 0
            ? a with { Owner = 1, Alliance = 2, Units = [] } : a.Id == 1 ? a with { Units = [Unit(101)] }
                : a with { Units = [] }).ToArray(),
            CampaignState = new() { Forces = new() { NextId = 2, Clusters = [new(1, AiForceRole.Garrison,
                0, 0, 0, "", 0, 0, [101], "lost old local anchor")] } } }, CancellationToken.None);
        Check(relocated.Owner(101).Anchor == 1 && relocated.Owner(101).Target == 1,
            "a standing command relocates to its actual surviving army when its old anchor is lost");

        TacticalStrategicOperation Mission(int anchor, int target, int[] members) =>
            new(anchor, anchor, target, StrategicGoal.Capture, StrategicApproach.Advance,
                0, 0, 200, 1, 0, 500, members, [anchor], [0], "formation regression");
        var left = Mission(0, 13, [0,1]); var right = Mission(12, 14, [11,12]);
        var distantState = foundation with { NextId = 2, Clusters = [new(1, AiForceRole.Attack,
            0, 0, 13, left.PlanKey, 0, 0, [101,102,103], "old dispersed command", SupportingTasks: [right.PlanKey])] };
        var distant = board with { Policy = board.Policy with { ForceReinforcementRadius = 20 },
            CampaignState = new() { Forces = distantState, Plans = [left,right] } };
        var separated = new TacticalForceOrganization(distant, CancellationToken.None);
        Check(separated.Owner(101).Id == 1 && separated.Owner(103).Id != 1
            && separated.Owner(101).Task == left.PlanKey && separated.Owner(103).Task == right.PlanKey
            && separated.Owner(101).SupportingTasks?.Contains(right.PlanKey) != true,
            "physically distant commands separate by local duties regardless of the plans' shared operation type");
        var wide = left with { Members = Enumerable.Range(0, 13).ToArray() };
        var single = distant with { CampaignState = new() { Forces = distantState with
            { Clusters = [distantState.Clusters[0] with { SupportingTasks = [] }] }, Plans = [wide] } };
        var parallel = new TacticalForceOrganization(single, CancellationToken.None);
        Check(parallel.Owner(101).Id != parallel.Owner(103).Id && parallel.Owner(101).Task == parallel.Owner(103).Task,
            "even a single mission can be shared by separate commands when its formations cannot support each other in time");
        var next = new TacticalForceOrganization(single with { Turn = 1,
            CampaignState = single.CampaignState with { Forces = parallel.State } }, CancellationToken.None);
        Check(next.Owner(101).Id == parallel.Owner(101).Id && next.Owner(103).Id == parallel.Owner(103).Id,
            "a shared task does not remerge physically separated commands on the next turn");
        var recruit = new TacticalCard(992601, 12, -1, -1, AiSpend.Reinforcement, 10, 0, definition.id, 10, -1, 0,
            NO_CONSTRUCTION, NO_INSTALLATION, Recruit: Unit(-99));
        var production = parallel.Authorize(new(AiAction.Card, 12, 12, -1, -1, 100, "local shared-plan reinforcement", recruit));
        Check(production.Sequence.Commands[0].ClusterId == parallel.Owner(103).Id,
            "production joins the nearby command when several separated commands share the same plan");
        var reinforced = new TacticalForceOrganization(single with { CampaignState = single.CampaignState with { Forces = parallel.State },
            Areas = single.Areas.Select(a => a.Id == 12 ? a with { Units = [Unit(103), Unit(104, 1)] } : a).ToArray() }, CancellationToken.None);
        Check(reinforced.Owner(104).Id == parallel.Owner(103).Id && reinforced.Owner(101).Id == parallel.Owner(101).Id,
            "new local armies reinforce the nearest shared-plan command without being pulled into its distant first command");
        var fork = areas.Select(a => a.Id == 0 ? a with { Neighbors = [1,7,13], Units = [Unit(101)] }
            : a.Id == 6 ? a with { Neighbors = [5], Units = [Unit(102)] }
            : a.Id == 7 ? a with { Neighbors = [0,8] }
            : a.Id == 12 ? a with { Neighbors = [11,14], Units = [Unit(103)] } : a).ToArray();
        var forked = new TacticalForceOrganization(single with { Areas = fork }, CancellationToken.None);
        Check(forked.Owner(102).Id != forked.Owner(103).Id,
            "two distant wings cannot stay in one command merely because both can reach an intermediate hub");
        var seaAreas = areas.Select(a => a.Id is 0 or 1 or 2 ? a with
            {
                Sea = true, Owner = a.Id == 1 ? -1 : 0, Alliance = a.Id == 1 ? -1 : 1,
                Neighbors = a.Id == 0 ? [1] : a.Id == 1 ? [0,2] : [1,13],
                Units = a.Id == 0 ? [Unit(101) with { Cards = 1 << (int)CARRIER }]
                    : a.Id == 2 ? [Unit(103) with { Cards = 1 << (int)CARRIER }] : []
            } : a with { Enabled = a.Id == 13, Neighbors = a.Id == 13 ? [2] : [], Units = [] }).ToArray();
        var depth = Enumerable.Repeat(TacticalLandingClusters.Far, areas.Length).ToArray();
        depth[0] = 3; depth[1] = 2; depth[2] = 1; depth[13] = 0;
        var seaGroup = distantState.Clusters[0] with { Role = AiForceRole.Landing, Task = "voyage/0",
            GuardAnchor = 0, Target = 13, Units = [101,103], SupportingTasks = [] };
        var sea = new TacticalForceOrganization(board with { Areas = seaAreas,
            CampaignState = new() { Forces = new() { NextId = 2, Clusters = [seaGroup] } },
            LandingRegion = new([13], [], Clusters: [new([0,2], [], [0,2], depth, [13], depth)]) }, CancellationToken.None);
        Check(sea.Owner(101).Id == sea.Owner(103).Id,
            "a short empty unowned sea corridor does not falsely split mutually reachable transport formations");
        var remoteAreas = areas.Select(a => a.Id == 6 ? a with { Units = [Unit(105)] }
            : a.Id == 12 ? a with { Neighbors = a.Neighbors.Append(15).ToArray(), Units = [] }
                : a with { Units = [] }).Concat(Enumerable.Range(15, 5).Select(id => areas[0] with
                {
                    Id = id, Owner = id == 19 ? 1 : -1, Alliance = id == 19 ? 2 : -1, Sea = id != 19,
                    Neighbors = id == 15 ? [12,16] : id == 19 ? [18] : [id-1,id+1], Units = []
                })).ToArray();
        var remoteDepth = Enumerable.Repeat(TacticalLandingClusters.Far, remoteAreas.Length).ToArray();
        var remoteSteps = Enumerable.Repeat(-1, remoteAreas.Length).ToArray();
        for (int id = 15; id <= 19; id++) { remoteDepth[id] = 19 - id; if (id < 19) remoteSteps[id] = id + 1; }
        var remoteRegion = new TacticalLandingRegion([19], [], Clusters:
            [new([15], Enumerable.Range(0,13).ToArray(), [15], remoteDepth, [19], remoteDepth, nextSteps: remoteSteps)]);
        var remoteBoard = board with { Areas = remoteAreas, LandingRegion = remoteRegion };
        Check(new TacticalForceOrganization(remoteBoard, CancellationToken.None).Owner(105).Role == AiForceRole.Garrison,
            "a rear army rejects a long coast-and-sea expedition when its reachable land front is substantially quicker");
        var unified = remoteBoard with { Areas = remoteAreas.Select(a => a.Id is 13 or 14
            ? a with { Owner = 0, Alliance = 1 } : a).ToArray() };
        Check(new TacticalForceOrganization(unified, CancellationToken.None).Owner(105) is
            { Role: AiForceRole.Landing, DepartureCoast: 12 },
            "the same inland army may mobilize toward the real departure coast after its continent is secured");
        var restored = JsonSerializer.Deserialize<AiCampaignState>(JsonSerializer.Serialize(
            distant.CampaignState with { Forces = separated.State }));
        restored.Validate(areas.Length);
        Check(restored.Forces.Armies.Select(a => a.Id).SequenceEqual(separated.State.Armies.Select(a => a.Id))
            && new TacticalForceOrganization(distant with { CampaignState = restored }, CancellationToken.None).Signature == separated.Signature,
            "save/load preserves both local armies and the separated commands' mission bindings");
        return checks;
    }
}
