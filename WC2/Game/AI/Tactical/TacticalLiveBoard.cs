namespace WC2.AI;

/// <summary>Main-thread local observation for an executing order. Refresh only the
/// shooter and target stacks; no dice rolls, full-map capture or worker wait.</summary>
internal sealed class TacticalLiveBoard
{
    private readonly CGameManager manager;
    private readonly CScene scene;
    private readonly Dictionary<int, CArmy> bindings;
    private readonly Dictionary<CArmy, int> keys;
    private readonly Dictionary<int, TacticalUnit> templates;
    private readonly CFight calculator = new();
    private TacticalSnapshot board;

    internal TacticalLiveBoard(CGameManager manager, CScene scene, TacticalSnapshot snapshot,
        Dictionary<int, CArmy> bindings)
    {
        this.manager = manager; this.scene = scene; this.bindings = new(bindings);
        keys = bindings.ToDictionary(p => p.Value, p => p.Key);
        templates = snapshot.Areas.SelectMany(a => a.Units).ToDictionary(u => u.Key);
        board = snapshot with { Areas = (TacticalArea[])snapshot.Areas.Clone() };
    }

    internal CArmy Unit(int key) => bindings.GetValueOrDefault(key);

    internal bool BindProduced(int key, CArmy army, TacticalUnit template)
    {
        if (key >= -1 || army == null || template == null || bindings.ContainsKey(key) || keys.ContainsKey(army)
            || army.basicAbilities.id != template.Definition.id) return false;
        bindings.Add(key, army); keys.Add(army, key); templates.Add(key, template with { Key = key });
        return true;
    }

    internal bool Locate(int key, int hint, out int area, out int slot)
    {
        area = slot = -1;
        var unit = Unit(key);
        if (unit == null || unit.hp <= 0) return false;
        if (hint >= 0 && hint < scene.areaCount && scene.GetArea(hint).GetArmyIdx(unit) is int index && index >= 0)
        { area = hint; slot = index; return true; }
        foreach (var candidate in scene.areaList)
            if (candidate.GetArmyIdx(unit) is int found && found >= 0)
            { area = candidate.id; slot = found; return true; }
        return false;
    }

    private bool Refresh(int id)
    {
        var area = scene.GetArea(id);
        var units = new List<TacticalUnit>();
        for (int slot = 0; slot < area.armyCount; slot++)
        {
            var unit = area.GetArmy(slot);
            if (!keys.TryGetValue(unit, out int key) || !templates.TryGetValue(key, out var template)) return false;
            if (template.Definition.id != unit.basicAbilities.id) return false;
            var (attack, defence) = calculator.GetArmyExtraAttackDefence(area, unit);
            defence -= area.installationType is FORT or ENTRENCHMENT || area.info.areaType == CAPITAL ? 1 : 0;
            units.Add(template with { Slot = slot, Hp = unit.hp, MaxHp = unit.maxHp, Movement = unit.movement,
                Active = unit.active, Cards = unit.cards, Level = unit.level, AttackBonus = attack, Defence = defence,
                Morale = unit.morale, MoraleTurns = unit.moraleUpTurn });
        }
        board.Areas[id] = board.Areas[id] with
        {
            Owner = manager.allCountry.IndexOf(area.country), Alliance = area.country?.alliance ?? -1,
            Enabled = area.info.enable, Busy = UnitMovementRange.IsBusy(area), Sea = area.info.sea,
            Type = area.info.areaType, Installation = area.installationType, Units = units.ToArray()
        };
        return true;
    }

    internal bool Forecast(TacticalCommand command, CCountry owner, out int source, out int slot, out CombatForecast forecast)
    {
        forecast = default;
        if (!Locate(command.UnitKey, command.Source, out source, out slot)) return false;
        var unit = Unit(command.UnitKey);
        var target = scene.GetArea(command.Target);
        if (scene.GetArea(source).country != owner || target?.country == null || target.country.IsSpectator
            || target.country.alliance == owner.alliance || target.country.alliance == (int)NEUTRAL
            || !unit.active || !ActionMovementRules.CanAttack(unit, unit.movement)
            || UnitMovementRange.IsBusy(scene.GetArea(source)) || UnitMovementRange.IsBusy(target)
            || !scene.CheckAttackable(source, command.Target, slot) || !Refresh(source) || !Refresh(command.Target)) return false;
        forecast = new TacticalRules(board, CancellationToken.None).Forecast(board.Areas[source], board.Areas[command.Target],
            board.Areas[source].Units[slot], board.Areas[command.Target].Units[0]);
        return true;
    }
}
