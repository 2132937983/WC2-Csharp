using System.Runtime.CompilerServices;

namespace WC2;

/// <summary>Turn start (CGameManager part of GameTurnBegin.cpp).</summary>
public sealed partial class CGameManager
{
    private int _lastTurnBeginTurn = -1;
    private int _lastTurnBeginCountry = -1;
    private bool _loggedCountryTable;
    /// <summary>
    /// Turn begin; player and AI turns are handled differently.
    /// </summary>
    public void TurnBegin()
    {
        CCountry pCountry = GetCurCountry();

        if (pCountry == null)
        {
            return;
        }
        if (!_loggedCountryTable)
        {
            _loggedCountryTable = true;
            Globals.Log("COUNTRY TABLE " + string.Join(" | ", allCountry.Select((c, i) => $"{i}:{c.id}:{c.name}:ref={RuntimeHelpers.GetHashCode(c)}:money={c.money}:industry={c.industry}")));
        }
        if (_lastTurnBeginTurn == currentTurnNumMinusOne && _lastTurnBeginCountry == currentCountryIndex)
            Globals.Log($"TURN BEGIN DUPLICATE country={pCountry.id} turn={currentTurnNumMinusOne}\n{Environment.StackTrace}");
        _lastTurnBeginTurn = currentTurnNumMinusOne;
        _lastTurnBeginCountry = currentCountryIndex;
        // the country exists: run its turn begin
        pCountry.TurnBegin();
        // Sample after tax and industry collection. This is the actual
        // resource state available to the AI for the current turn.
#if !ANDROID
        TacticalAiLiveTest.TurnBoundarySample(this, true);
#endif
        AIAction = false;
        CGameState game = CStateManager.Instance().GetStatePtr(GAME) as CGameState;
        if (pCountry.ai)
        {
            // show the AI progress bar
            game.guiaiProgress.Show();
        }
        else
        {
            // player turn: hide the AI progress bar
            game.HideAIProgress();
            if (gameMode != CGameManager.TUTORIAL)
            {
                game.PlayerCountryBegin();
            }
            SkipMode = false;
            // focus the camera on the highest value area
            int areaId = pCountry.GetHighestValueArea();
            if (areaId >= 0)
            {
                var action = new CountryAction(CountryAction.CAMERA_ACTION, NO_CARD, 0, areaId, 0);
                pCountry.Action(action);
            }
        }
    }
}
