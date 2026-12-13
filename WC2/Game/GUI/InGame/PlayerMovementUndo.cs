namespace WC2;

/// <summary>One in-memory checkpoint per player movement order, never a general undo stack.
/// Keep original object identities: conquest can transfer whole countries and remove garrisons,
/// while encirclement can change units outside the actual route.</summary>
public sealed partial class PlayerMovementUndo
{
    private sealed record CountryState(CCountry Country, int[] Areas, int[] Capitals, bool Defeated, bool CommanderAlive);
    private sealed partial class AreaState
    {
        public readonly CArea Area;
        public readonly CCountry Owner;
        public readonly CArmy[] Armies;
        public readonly int Count;
        public readonly CArmy Drafting, MovingIn, MovingFront;
        private readonly float draftOffset, frontAngle;
        private readonly float[] offset, speed;
        private readonly bool occupy, complain;
        private readonly string commander;

        public AreaState(CArea area)
        {
            Area = area;
            Owner = area.country;
            Armies = (CArmy[])area.army.Clone();
            Count = area.armyCount;
            Drafting = area.armyDrafting;
            MovingIn = area.armyMovingIn;
            MovingFront = area.armyMovingToFront;
            draftOffset = area.draftingArmyOffset;
            frontAngle = area.movingArmyToFrontAngle;
            offset = (float[])area.movingInArmyOffset.Clone();
            speed = (float[])area.movingInArmySpeed.Clone();
            occupy = area.movingInArmyOccupy;
            complain = area.movingInArmyComplain;
            commander = area.complainCommanderName;
        }

        public void Restore()
        {
            Area.country = Owner;
            Armies.CopyTo(Area.army, 0);
            Area.armyCount = Count;
            Area.armyDrafting = Drafting;
            Area.armyMovingIn = MovingIn;
            Area.armyMovingToFront = MovingFront;
            Area.draftingArmyOffset = draftOffset;
            Area.movingArmyToFrontAngle = frontAngle;
            offset.CopyTo(Area.movingInArmyOffset, 0);
            speed.CopyTo(Area.movingInArmySpeed, 0);
            Area.movingInArmyOccupy = occupy;
            Area.movingInArmyComplain = complain;
            Area.complainCommanderName = commander;
        }
    }

    private readonly CScene scene;
    private readonly CCountry player;
    private readonly int turn;
    private readonly AreaState[] areas;
    private readonly CountryState[] countries;
    private readonly Dictionary<CArmy, (SaveArmyInfo Data, CCountry Owner)> units = new();
    private long revision;
    public int Source { get; }

    public PlayerMovementUndo(CScene scene, CGameManager manager, CCountry player, int source)
    {
        this.scene = scene;
        this.player = player;
        Source = source;
        turn = manager.currentTurnNumMinusOne;
        revision = manager.ActionRevision;
        areas = scene.areaList.Select(a => new AreaState(a)).ToArray();
        countries = manager.allCountry.Select(c => new CountryState(c, c.areaIdList.ToArray(),
            c.capitalIdList.ToArray(), c.defeated, c.commanderAlive)).ToArray();
        foreach (var area in areas)
            foreach (var unit in area.Armies.Concat(new[] { area.Drafting, area.MovingIn, area.MovingFront }))
                if (unit != null && !units.ContainsKey(unit))
                {
                    var data = new SaveArmyInfo();
                    unit.SaveArmy(data);
                    units.Add(unit, (data, unit.country));
                }
    }

    /// <summary>Only the route's own MOVE submissions may advance this checkpoint's revision.</summary>
    public void AcceptMove(long currentRevision) => revision = currentRevision;

    public bool IsValid(CScene currentScene, CGameManager manager) => ReferenceEquals(scene, currentScene)
        && manager.ActionRevision == revision && manager.currentTurnNumMinusOne == turn
        && manager.GetNumCountries() > 0 && manager.GetCurCountry() == player && !player.ai
        && !manager.AIAction && !manager.result;

    public bool Restore(CScene currentScene, CGameManager manager)
    {
        if (!IsValid(currentScene, manager) || !player.IsActionFinish()
            || scene.areaList.Any(UnitMovementRange.IsBusy))
            return false;
        foreach (var state in countries)
        {
            state.Country.areaIdList.Clear();
            state.Country.areaIdList.AddRange(state.Areas);
            state.Country.capitalIdList.Clear();
            state.Country.capitalIdList.AddRange(state.Capitals);
            state.Country.defeated = state.Defeated;
            state.Country.commanderAlive = state.CommanderAlive;
        }
        foreach (var area in areas)
            area.Restore();
        foreach (var (unit, saved) in units)
        {
            unit.country = saved.Owner;
            unit.LoadArmy(saved.Data);
            // Save loading recomputes commander HP. Undo restores exact HP instead.
            unit.hp = saved.Data.hp;
            unit.maxHp = saved.Data.maxHp;
        }
        // Do not recompute encirclement: its exact previous morale/timers were restored above.
        manager.DisplayAreaChange = true;
        manager.ActionRevision++;
        return true;
    }
}
