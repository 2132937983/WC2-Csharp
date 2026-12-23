using WC2.AI;

namespace WC2;

internal static class TacticalFormationSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Formation occupation: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int owner)
        {
            var def = new ArmyDef { id = 84000 + checked((int)key), name = "formation-" + key,
                hp = 100, movement = 1, minAttack = 10, maxAttack = 10 };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            def.combat.attack.range.maxRange = 1000; def.combat.counter.range.maxRange = 1000;
            return new(key, checked((int)(key % 4)), def, 100, 100, 1, true, 0, 0, 0, 0, 0, 100, 0, 0);
        }
        int[][] links = [[3], [3, 6], [3, 7], [0, 1, 2, 4, 5, 6, 7], [3, 6], [3, 7], [1, 3, 4], [2, 3, 5]];
        var areas = links.Select((neighbors, id) => new TacticalArea(id, id <= 2 ? 0 : 1,
            id <= 2 ? 1 : 2, true, false, false, id * 100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0,
            neighbors, id <= 2 || id is 4 or 5 ? Enumerable.Range(id * 4, 4).Select(key => Unit(key, id <= 2 ? 0 : 1)).ToArray() : [])).ToArray();
        var board = template with { Country = 0, Alliance = 1, Areas = areas, Cards = [], TransportCards = [],
            PostAttackPlanning = true,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
            Policy = template.Policy with { Workers = 1, CombatDepth = 0, PlanningNodes = 65536 } };
        TacticalProposal Plan(TacticalSnapshot s) => TacticalFormationAdvance.Plan(new(s, CancellationToken.None), [0, 1, 2])
            .FirstOrDefault(p => p.Sequence.Commands.Any(c => c.Destination == 3));
        var push = Plan(board);
        Check(push?.Sequence.Commands.Count == 12
            && push.Sequence.Commands.Select(c => c.Source).Distinct().Count() == 3,
            "three complete friendly stacks can jointly push against two enemy stacks instead of judging every unit alone");
        var projected = (TacticalArea[])areas.Clone();
        foreach (var command in push.Sequence.Commands)
        {
            var source = projected[command.Source];
            var unit = source.Units.Single(u => u.Key == command.UnitKey);
            var rules = new TacticalRules(board with { Areas = projected }, CancellationToken.None);
            Check(rules.Reachable(source, unit).ContainsKey(command.Destination),
                "each coordinated route remains legal after preceding stack moves and capacity changes");
            var target = projected[command.Destination];
            projected[source.Id] = source with { Units = source.Units.Where(u => u.Key != unit.Key).ToArray() };
            projected[target.Id] = target with { Owner = 0, Alliance = 1, Units = target.Units.Append(unit with { Movement = 0 }).ToArray() };
        }
        Check(projected[3].Units.Length == 4 && projected[6].Units.Length == 4 && projected[7].Units.Length == 4,
            "the formation spreads over real support tiles rather than overfilling the captured foothold");
        Check(board.Areas[0].Units.Length == 4 && board.Areas[3].Units.Length == 0,
            "formation planning never modifies the original board");
        var insufficient = board with { Areas = areas.Select(a => a.Id == 2 ? a with { Units = [] } : a).ToArray() };
        Check(Plan(insufficient) == null,
            "two equal friendly stacks cannot claim the configurable three-versus-two superiority");
        var blocked = board with { Areas = areas.Select(a => a.Id is 6 or 7 ? a with { Enabled = false } : a).ToArray() };
        Check(Plan(blocked) == null, "disabled support tiles prevent an impossible coordinated concentration");
        var guards = board with { Areas = areas.Select(a => a.Id <= 2
            ? a with { StrategicValue = 200, Units = [a.Units[0]] } : a).ToArray() };
        Check(Plan(guards) == null, "a coordinated occupation cannot empty mandatory high-value garrisons");
        var allies = board with { Areas = areas.Select(a => a.Id == 2
            ? a with { Owner = 2, Alliance = 1 } : a).ToArray() };
        Check(Plan(allies) == null, "an allied stack that cannot cover the target is not assumed to obey our movement orders");
        Check(Plan(board with { PostAttackPlanning = false }) == null,
            "coordinated occupation remains a v3 feature and leaves v2 behavior unchanged");
        Check(!TacticalFormationAdvance.Plan(new(board, CancellationToken.None, workLimit: 3), [0, 1, 2]).Any(),
            "an incomplete formation search produces no partial unsafe occupation sequence");
        Check(TacticalPlanner.Plan(board, new(), CancellationToken.None).Proposals.Any(p =>
            p.Reason == "coordinated occupation with local formation"),
            "the real planner retains coordinated occupation as an executable multi-unit alternative");

        var nearby = board with { Areas = [areas[0] with { Units = [areas[0].Units[0]], Neighbors = [1] },
            areas[3] with { Id = 1, Neighbors = [0, 2], Units = [] },
            areas[4] with { Id = 2, Neighbors = [1], Units = [areas[4].Units[0], areas[4].Units[1]] }] };
        var recruit = new TacticalCard(84100, 0, 0, -1, AiSpend.Reinforcement, 75, 0,
            areas[0].Units[1].Definition.id, 200, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: areas[0].Units[1]);
        var stalled = new TacticalProcurement(nearby, new double[3], CancellationToken.None);
        var v2 = new TacticalProcurement(nearby with { PostAttackPlanning = false }, new double[3], CancellationToken.None);
        Check(stalled.Mission(nearby.Areas[0]).FrontlineDeficit > 0
            && stalled.RecruitValue(recruit) > v2.RecruitValue(recruit),
            "a stalled front gives recruits value for filling the actual strength deficit before immediate contact");
        var reinforced = nearby with { Areas = nearby.Areas.Select(a => a.Id == 0
            ? a with { Units = areas[0].Units } : a).ToArray() };
        Check(new TacticalProcurement(reinforced, new double[3], CancellationToken.None)
            .Mission(reinforced.Areas[0]).FrontlineDeficit == 0,
            "after reaching local superiority the reinforcement deficit premium disappears");
        int[][] rotationLinks = [[1, 2, 3], [0], [0, 3], [0, 2]];
        var rotationAreas = rotationLinks.Select((neighbors, id) => areas[id] with
        {
            Id = id, Owner = id < 2 ? 0 : 1, Alliance = id < 2 ? 1 : 2,
            Neighbors = neighbors, Units = id == 3 ? [] : areas[id].Units
        }).ToArray();
        // The rear cannot shoot through the front. It must really join the
        // rotation before its strength can justify occupying the extra contact.
        rotationAreas[2] = rotationAreas[2] with { Units = areas[4].Units };
        var rotationBoard = board with { Areas = rotationAreas };
        TacticalProposal Rotate(TacticalSnapshot s) => TacticalFrontlineRotation.Plan(
            new(s, CancellationToken.None), [0, 1]).FirstOrDefault();
        var rotation = Rotate(rotationBoard);
        Check(rotation?.Sequence.Commands.Count == 8,
            "a blocked front rotates its whole stack into an empty hostile contact flank while the rear stack advances");
        var rotated = (TacticalArea[])rotationAreas.Clone();
        foreach (var command in rotation.Sequence.Commands)
        {
            var source = rotated[command.Source];
            var unit = source.Units.Single(u => u.Key == command.UnitKey);
            var rules = new TacticalRules(rotationBoard with { Areas = rotated }, CancellationToken.None);
            Check(rules.Reachable(source, unit).TryGetValue(command.Destination, out var route),
                "every rotating-door move obeys capacity and AP after the preceding vacancy or refill");
            var target = rotated[command.Destination];
            rotated[source.Id] = source with { Units = source.Units.Where(u => u.Key != unit.Key).ToArray() };
            rotated[target.Id] = target with { Owner = 0, Alliance = 1,
                Units = target.Units.Append(unit with { Movement = route.Remaining }).ToArray() };
        }
        Check(rotated[0].Units.Length == 4 && rotated[3].Units.Length == 4 && rotated[1].Units.Length == 0,
            "rotation expands frontage without emptying the existing contact tile or overflowing either stack");
        Check(rotationBoard.Areas[1].Units.Length == 4 && rotationBoard.Areas[3].Owner == 1,
            "rotation planning leaves live ownership and reserves untouched");
        Check(Rotate(rotationBoard with { PostAttackPlanning = false }) == null,
            "v2 keeps its original movement planning without rotating-door batches");
        Check(Rotate(rotationBoard with { Areas = rotationAreas.Select(a => a.Id == 3
            ? a with { Enabled = false } : a).ToArray() }) == null,
            "a disabled contact flank cannot be used for rotation");
        Check(Rotate(rotationBoard with { Areas = rotationAreas.Select(a => a.Id == 3
            ? a with { Owner = 2, Alliance = 1 } : a).ToArray() }) == null,
            "rotation never captures allied land to create space");
        Check(Rotate(rotationBoard with { Areas = rotationAreas.Select(a => a.Id == 1
            ? a with { StrategicValue = 200, Units = [a.Units[0]] } : a).ToArray() }) == null,
            "rotation cannot strip a high-value rear's last guard to fill the front");
        Check(Rotate(rotationBoard with { Areas = rotationAreas.Select(a => a.Id == 0
            ? a with { Units = a.Units.Take(2).ToArray() } : a).ToArray() }) == null,
            "an unsaturated front uses ordinary reinforcement instead of gratuitous rotation");
        Check(Rotate(rotationBoard with { Areas = rotationAreas.Select(a => a.Id == 1
            ? a with { Units = a.Units.Select(u => u with { Movement = 0 }).ToArray() } : a).ToArray() }) == null,
            "an exhausted rear stack cannot justify moving the front aside");
        Check(Rotate(rotationBoard with { Areas = rotationAreas.Select(a => a.Id == 2
            ? a with { Units = a.Units.Select(u => u with { AttackBonus = 1000 }).ToArray() } : a).ToArray() }) == null,
            "extra frontage is rejected when actual enemy strength overwhelms the completed formation");
        Check(!TacticalFrontlineRotation.Plan(new(rotationBoard, CancellationToken.None, workLimit: 2), [0, 1]).Any(),
            "incomplete rotation searches never publish a partial batch");
        Check(TacticalPlanner.Plan(rotationBoard, new(), CancellationToken.None).Proposals.Any(p =>
            p.Reason == "rotate front into contact flank and feed reserve"),
            "normal v3 planning retains the executable rotating-door candidate");
        int[][] pincerLinks = [[3], [3, 7], [], [0, 1, 7], [7, 8], [7, 8], [], [1, 3, 4, 5], [4, 5, 9], [8]];
        var pincerAreas = pincerLinks.Select((neighbors, id) => areas[0] with
        {
            Id = id, Neighbors = neighbors, Enabled = id is not (2 or 6),
            Owner = id is 0 or 1 or 8 or 9 ? 0 : 1, Alliance = id is 0 or 1 or 8 or 9 ? 1 : 2,
            Units = id is 0 or 1 or 4 or 5 ? areas[id].Units : id == 8 ? areas[2].Units : []
        }).ToArray();
        var pincerBoard = board with { Areas = pincerAreas };
        TacticalProposal Pincer(TacticalSnapshot s) => TacticalFormationAdvance.Plan(new(s, CancellationToken.None), [0]).FirstOrDefault();
        var pincer = Pincer(pincerBoard);
        Check(pincer?.Sequence.Commands.Count == 8 && pincer.Sequence.Commands.All(c => c.Source is 0 or 1),
            "two stacks advance when a real opposite-side formation supplies the missing pincer advantage outside the foothold radius");
        Check(Pincer(pincerBoard with { Areas = pincerAreas.Select(a => a.Id == 8 ? a with { Units = [] } : a).ToArray() }) == null,
            "removing the opposite-side formation removes the two-stack pincer advantage");
        var alliedPincer = pincerBoard with { Areas = pincerAreas.Select(a => a.Id == 8
            ? a with { Owner = 2, Alliance = 1, Units = a.Units.Select(u => u with { AttackBonus = 4 }).ToArray() } : a).ToArray() };
        Check(Pincer(alliedPincer)?.Sequence.Commands.All(c => c.Source is 0 or 1) == true,
            "enemy-centered assessment includes discounted allied fire without issuing orders to the allied flank");
        Check(Pincer(pincerBoard with { Areas = pincerAreas.Select(a => a.Id == 8
            ? a with { Neighbors = [] } : a).ToArray() }) == null,
            "an opposite-side unit with no actual firing or movement path cannot supply imaginary pincer support");
        var rearPincer = pincerBoard with { Areas = pincerAreas.Select(a => a.Id == 8 ? a with { Units = [] }
            : a.Id == 9 ? a with { Units = pincerAreas[8].Units.Select(u => u with
                { Movement = 2, Definition = TacticalDefinitions.Copy(u.Definition) }).ToArray() } : a).ToArray() };
        Check(Pincer(rearPincer) != null,
            "the second search includes an opposite rear that can move and still fire into the planned engagement");
        Check(Pincer(rearPincer with { Areas = rearPincer.Areas.Select(a => a.Id == 9 ? a with
            { Units = a.Units.Select(u => u with { Movement = 1 }).ToArray() } : a).ToArray() }) == null,
            "opposite reserves that exhaust AP before reaching firing range do not justify a pincer advance");
        return checks;
    }
}
