namespace WC2;

/// <summary>Bomber forwarding (CSceneBomber.cpp).</summary>
public sealed partial class CScene
{
    public void CardAirMission(CCountry sourceCountry, CardDef card, int targetAreaId)
    {
        bomber?.CardMission(sourceCountry, card, targetAreaId);
    }

    /// <summary>Forwards an airborne command to the bomber.</summary>
    public void Airborne(int targetAreaId)
    {
        if (bomber != null)
            bomber.Airborne(targetAreaId);
    }

    /// <summary>Forwards an aircraft carrier strike to the bomber.</summary>
    public void AircraftCarrierBomb(int startAreaId, int targetAreaId)
    {
        AircraftCarrierBomb(startAreaId, targetAreaId,
            (int)COMBAT_AIRSTRIKE_PAYLOAD_AIRSTRIKE, (int)AIRSTRIKE_ARMY);
    }

    /// <summary>Forwards an air strike launched by a map unit to the bomber.</summary>
    /// <param name="startAreaId">Area of the unit launching the strike.</param>
    /// <param name="targetAreaId">Target area.</param>
    /// <param name="payloadType">Air strike payload type.</param>
    public void AircraftCarrierBomb(
        int startAreaId, int targetAreaId, int payloadType, int payloadArmyId)
    {
        // 使用payloadtype来决定具体使用的是谁家的战斗机/轰炸机/核弹
        if (bomber != null)
            bomber.AircraftCarrierBomb(startAreaId, targetAreaId, payloadType, payloadArmyId);
    }

    /// <summary>Forwards an area bombing command to the bomber.</summary>
    /// <param name="targetAreaId">Target area.</param>
    /// <param name="actionType">Bombing action type used by CBomber to pick the flow.</param>
    public void BombArea(int targetAreaId, int actionType)
    {
        if (bomber != null)
            bomber.BombArea(targetAreaId, actionType);
    }

    /// <summary>True while the bomber is executing a mission.</summary>
    public bool IsBombing()
    {
        return bomber != null && bomber.IsBombing();
    }
}
