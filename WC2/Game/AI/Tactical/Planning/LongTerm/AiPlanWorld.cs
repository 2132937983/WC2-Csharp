namespace WC2.AI;

internal readonly record struct AiPlanArea(bool Enabled, bool Sea, bool Spectator, int Owner, int Alliance);

/// <summary>Only facts needed by objective lifecycle checks. Workers use copied
/// data; live ownership notifications use a read-only scene adapter. Neither
/// adapter buys cards, changes units, advances animations, or draws randomness.</summary>
internal interface IAiPlanWorld
{
    int AreaCount
    {
        get;
    }
    int Country
    {
        get;
    }
    int Alliance
    {
        get;
    }
    int Turn
    {
        get;
    }
    bool Adaptive
    {
        get;
    }
    AiPlanArea Area(int id);
    int[] Neighbors(int id);
    string OwnerName(int id);
    bool CountryConquered(string name);
}

internal sealed class TacticalPlanWorld(TacticalSnapshot board) : IAiPlanWorld
{
    public int AreaCount => board.Areas.Length;
    public int Country => board.Country;
    public int Alliance => board.Alliance;
    public int Turn => board.Turn;
    public bool Adaptive => board.AdaptivePlanning;
    public AiPlanArea Area(int id)
    {
        var area = board.Areas[id];
        return new(area.Enabled, area.Sea, area.Spectator, area.Owner, area.Alliance);
    }
    public int[] Neighbors(int id) => board.Areas[id].Neighbors;
    public string OwnerName(int id) => board.Areas[id].Owner is int owner && owner >= 0 && owner < board.Countries.Length
        ? board.Countries[owner].Name : null;
    public bool CountryConquered(string name)
    {
        var country = board.Countries.FirstOrDefault(c => c.Name == name);
        return country == null || TacticalDefeatRules.Conquered(board, board.Areas, country.Id);
    }
}

internal sealed class LivePlanWorld(CGameManager manager, CScene scene, CCountry country, int turn) : IAiPlanWorld
{
    private readonly int countryIndex = manager.allCountry.IndexOf(country);
    public int AreaCount => scene.areaCount;
    public int Country => countryIndex;
    public int Alliance => country.alliance;
    public int Turn => turn;
    public bool Adaptive => country.Ai.AdaptivePlanning;
    public AiPlanArea Area(int id)
    {
        var area = scene.GetArea(id);
        int owner = area.country == null ? -1 : manager.allCountry.IndexOf(area.country);
        // An existing country outside the current list still has an alliance.
        // Do not misclassify it as unowned territory (including minimal fixtures).
        if (area.country != null && owner < 0)
            owner = ReferenceEquals(area.country, country) ? countryIndex : -2;
        return new(area.info.enable, area.info.sea, area.country?.IsSpectator == true,
            owner, area.country?.alliance ?? -1);
    }
    public int[] Neighbors(int id) => Enumerable.Range(0, scene.GetNumAdjacentAreas(id))
        .Select(n => scene.GetAdjacentAreaID(id, n)).ToArray();
    public string OwnerName(int id) => scene.GetArea(id).country?.id;
    public bool CountryConquered(string name) => manager.allCountry.FirstOrDefault(c => c.id == name)?.IsConquested() != false;
}
