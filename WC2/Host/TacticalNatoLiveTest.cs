namespace WC2;

/// <summary>Opt-in hosted campaign reproduction. Only acknowledges presentation
/// and presses the ordinary hosting button; actions still use the live engine.</summary>
internal static class TacticalNatoLiveTest
{
    private static string previous;
    private static bool finished;
    private static Dictionary<int, string> owners = new();

    internal static void Run(string command)
    {
        var manager = g_GameManager;
        var game = (CGameState)CStateManager.Instance().currentState;
        if (command.StartsWith("nato-start"))
        {
            if (manager.FindCountry("am")?.ai != false) throw new InvalidOperationException("NATO probe requires the authored American player");
            g_GameSettings.allAiMode = command == "nato-start-all" ? 1 : -1;
            manager.ApplyAllAiMode();
            if (command == "nato-start-legacy") manager.FindCountry("am").Ai = AI.AiSelection.Legacy;
            g_GameSettings.aiHosting = true;
            manager.gameMode = CGameManager.CAMPAIGN;
            manager.victoryTurn = 25;
            manager.greatVictoryTurn = 16;
            SetRandSeed(921); SetAIRandSeed(104729);
            previous = null; finished = false;
            owners = g_Scene.areaList.ToDictionary(a => a.id, a => a.country?.id ?? "-");
            Log($"NATO START mode={g_GameSettings.allAiMode} player={manager.GetPlayerCountry()?.id} seed=921 ai-seed=104729");
        }
        if (finished) return;
        if (manager.result)
        {
            Summary("result");
            Log($"NATO RESULT win={manager.resultWin} turn={manager.currentTurnNumMinusOne + 1} actions={manager.TacticalAiActions}");
            if (manager.GetCurCountry().IsActionFinish() && !g_Scene.areaList.Any(UnitMovementRange.IsBusy)) manager.SaveGame("nato-final.sav");
            finished = true;
            OnExitRequested?.Invoke();
            return;
        }
        // Dismiss messages through the same handlers as actual user input.
        if (game.guiBegin.IsShown) game.guiBegin.OnEvent(Event.Button(game.guiBegin.buttonOk));
        if (game.guiDefeated.IsShown) game.guiDefeatedCheck(Event.Button(game.guiDefeated.buttonOk));
        if (game.guiDialogue.IsShown) game.guiDialogue.OnEvent(Event.Touch(Event.Info.TouchInfo.END, 0, 0, 99));
        if (manager.result) return;
        var actor = manager.GetCurCountry();
        if (!actor.ai && !manager.AIAction && actor.IsActionFinish() && !game.guiDialogue.IsShown)
            game.mainGameButtonRoundCheck(Event.Button(game.gameButtonRound));
        manager.SkipMode = true;
        string state = $"{manager.currentTurnNumMinusOne}:{actor.id}";
        if (state != previous)
        {
            previous = state;
            Summary("turn");
            if (actor.id == "am" && actor.IsActionFinish() && !g_Scene.areaList.Any(UnitMovementRange.IsBusy))
                manager.SaveGame($"nato-turn-{manager.currentTurnNumMinusOne + 1}.sav");
        }
    }

    private static void Summary(string phase)
    {
        var manager = g_GameManager;
        Log($"NATO STATE phase={phase} turn={manager.currentTurnNumMinusOne + 1} current={manager.GetCurCountry().id} actions={manager.TacticalAiActions}");
        var calculator = new CFight();
        foreach (var country in manager.allCountry)
        {
            var sites = g_Scene.areaList.Where(a => a.country == country).ToArray();
            var units = sites.SelectMany(a => Enumerable.Range(0,a.armyCount).Select(i => (Area:a, Unit:a.GetArmy(i)))).ToArray();
            double power = units.Sum(p => CombatDiceRules.Count(p.Unit.hp, p.Unit.GetMaxStrength())
                * ((p.Unit.basicAbilities.minAttack + p.Unit.basicAbilities.maxAttack) * .5
                    + calculator.GetArmyExtraAttackDefence(p.Area,p.Unit).Item1));
            var heal = CObjectDef.Instance().GetCardDef(SUPPLY_LINE_CARD);
            Log($"NATO COUNTRY {country.id} ai={country.ai} engine={country.Ai.Engine} defeated={country.defeated} commander={country.GetCommanderName()} level={country.GetCommanderLevel()} land={sites.Count(a=>!a.info.sea)} units={units.Length} hp={units.Sum(p=>p.Unit.hp)} maxhp={units.Sum(p=>p.Unit.GetMaxStrength())} power={power:0.0} money={country.money} industry={country.industry} tax={country.GetTaxes()} production={country.GetIndustrys()} supply-cd={country.GetCardRound((int)SUPPLY_LINE_CARD)} supply-available={country.CanBuyCard(heal)}");
        }
        foreach(var area in g_Scene.areaList)
        {
            string owner = area.country?.id ?? "-";
            if(owners.GetValueOrDefault(area.id,"-")!=owner)
                Log($"NATO CHANGE area={area.id} from={owners.GetValueOrDefault(area.id,"-")} to={owner} city={area.GetCityLevel()} industry={area.GetIndustryLevel()}");
            owners[area.id]=owner;
        }
        if (manager.GetCurCountry().id=="am" && !manager.result)
        {
            using var capture = new AI.TacticalCapture(manager,g_Scene,manager.GetCurCountry());
            while(!capture.Step()) { }
            var recovery = AI.TacticalRecoveryReserve.Resolve(capture.Snapshot);
            if(recovery?.Option!=null)
                Log($"NATO RECOVERY card={recovery.Option.Card.Id} site={recovery.Option.Card.Area} ready={recovery.Option.ReadyIn} reserve-money={recovery.Money} reserve-industry={recovery.Industry} value={recovery.Benefit:0.0}");
        }
    }
}
