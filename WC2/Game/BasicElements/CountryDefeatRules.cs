namespace WC2;

/// <summary>Shared defeat conditions for the live game and detached planners.
/// Disabled territory still belongs to its country, just as in areaIdList.</summary>
public static class CountryDefeatRules
{
    public static bool IsConquered(DEFEAT_TYPE mode, bool hasLand, bool hasCore, bool hasArmy) => mode switch
    {
        DEFEAT_TYPE.CORE => !hasCore,
        DEFEAT_TYPE.ARMY => !hasLand && !hasArmy,
        _ => !hasLand
    };

    public static bool IsCritical(DEFEAT_TYPE mode, bool sea, AREA_TYPE type, bool hasArmy) => mode switch
    {
        DEFEAT_TYPE.CORE => !sea && type != AREA_TYPE.NORMAL,
        DEFEAT_TYPE.ARMY => !sea || hasArmy,
        _ => !sea
    };
}
