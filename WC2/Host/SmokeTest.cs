using System.Globalization;

namespace WC2;

/// <summary>
/// Minimal scripted input driver for unattended testing. Script lines (one command per line):
///   wait SECONDS            - pause before the next command
///   click X Y               - tap at logical coordinates
///   press X Y               - finger down
///   move X Y                - finger move
///   release X Y             - finger up
///   drag X1 Y1 X2 Y2 [SEC]  - press, move in steps, release
///   tap PX PY               - touch screen tap at window pixels (through the touch router, like Android)
///   swipe PX1 PY1 PX2 PY2 [SEC] - touch screen drag at window pixels (edge swipes mean back)
///   touch down|move|up|cancel ID PX PY - one raw touch event at window pixels
///   insets L T R B          - display cutout of the window in pixels (as the Android activity reports it)
///   back                    - back key
///   expectback N            - the game has had N back actions so far (key, gesture, script)
///   layout LABEL            - logical screen centred, clear of the cutout, same transform for touches
///   bars LABEL              - after the next frame, nothing is drawn outside the logical screen
///   hittest LABEL           - off-screen and hidden buttons must not react to touches
///   ghost on|off            - white test buttons straddling the screen edges (for bars / hittest)
///   mark                    - start collecting log lines for expectlog / expectnolog
///   expectlog TEXT          - some log line since the mark contains TEXT
///   expectnolog TEXT        - no log line since the mark contains TEXT
///   camera mark|moved|still - remember the map camera / check that it moved or stayed
///   wheel DELTA             - mouse wheel
///   shot NAME               - save a screenshot next to --screenshot
///   log TEXT                - write to the log
///   exit                    - quit
/// Lines starting with # are comments ("#! ARGS" on the first line gives the runner extra command line options).
/// Checks log "... failed" lines, which fail the script in tests/run-tests.ps1.
/// </summary>
public static class SmokeTest
{
    private sealed class Command
    {
        public string name;
        public string[] args;
    }

    private static readonly List<Command> s_commands = new();
    private static int s_index;
    private static double s_waitUntil;
    private static bool s_loaded;
    public static bool IsRunning => s_loaded && s_index < s_commands.Count;
    private static double s_startDelay = 0.5;

    // drag state (logical coordinates, or window pixels through the touch router for swipe)
    private static bool s_dragging;
    private static bool s_dragTouch;
    private static double s_dragStart, s_dragDuration;
    private static float s_dragX1, s_dragY1, s_dragX2, s_dragY2;
    private const int ScriptPointer = 1;

    // log lines since the last "mark"
    private static readonly List<string> s_marked = new();
    private static bool s_marking;
    private static float s_cameraX, s_cameraY, s_cameraScale;
    private static string s_editorDocument;
    private static readonly Dictionary<string,int> s_editorAreas=new();

    private static void OnLog(string line)
    {
        if (!s_marking || line.StartsWith("Smoke:", StringComparison.Ordinal)) return;
        lock (s_marked) s_marked.Add(line);
    }

    private static bool Marked(string text)
    {
        lock (s_marked) return s_marked.Any(l => l.Contains(text, StringComparison.Ordinal));
    }

    public static void LoadScript(string path)
    {
        Globals.LogListener += OnLog;
        try
        {
            foreach (var raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                s_commands.Add(new Command { name = parts[0].ToLowerInvariant(), args = parts.Skip(1).ToArray() });
            }
            s_loaded = s_commands.Count > 0;
            Log("Smoke script loaded: " + s_commands.Count + " commands");
        }
        catch (Exception ex)
        {
            Log("Smoke script failed to load: " + ex.Message);
        }
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    public static void Step(double elapsed, float dt)
    {
        if (!s_loaded) return;
        if (elapsed < s_startDelay) return;

        if (s_dragging)
        {
            double t = Math.Min(1.0, (elapsed - s_dragStart) / Math.Max(0.01, s_dragDuration));
            float x = s_dragX1 + (s_dragX2 - s_dragX1) * (float)t;
            float y = s_dragY1 + (s_dragY2 - s_dragY1) * (float)t;
            if (s_dragTouch) TouchRouter.Instance().Move(ScriptPointer, x, y);
            else ecGame.ecTouchMove(x, y, 1);
            if (t >= 1.0)
            {
                if (s_dragTouch) TouchRouter.Instance().End(ScriptPointer, s_dragX2, s_dragY2);
                else ecGame.ecTouchEnd(s_dragX2, s_dragY2, 1);
                s_dragging = false;
            }
            return;
        }

        if (elapsed < s_waitUntil) return;
        while (s_index < s_commands.Count && elapsed >= s_waitUntil && !s_dragging)
        {
            var c = s_commands[s_index++];
            try { Execute(c, elapsed); }
            catch (Exception ex) { Log("Smoke command failed (" + c.name + "): " + ex.Message); }
        }
    }

    private static void Execute(Command c, double elapsed)
    {
        switch (c.name)
        {
#if !ANDROID
            case "player-movement":
                PlayerMovementSelfTest.Live(c.args[0]);
                break;
            case "attack-box-ui-check":
                AttackBoxUiSelfTest.Run();
                break;
            case "tactical-ai":
                TacticalAiLiveTest.Run(c.args[0]);
                break;
#endif
            case "menu-panels-check":
                MenuPanelsSelfTest.Run(c.args[0]); break;
            case "menu-panel-click":
            {
                var point = MenuPanelsSelfTest.Center(c.args[0], c.args[1]);
                ecGame.ecTouchBegin(point.X, point.Y, 1); ecGame.ecTouchEnd(point.X, point.Y, 1);
                s_waitUntil = elapsed + .2; break;
            }
            case "save-ui-check":
                SaveUiSelfTest.Run();break;
            case "options-ui-check":
                OptionsUiSelfTest.Run();break;
            case "options-click":
            {
                var point = OptionsUiSelfTest.Center(c.args[0]);
                ecGame.ecTouchBegin(point.X, point.Y, 1); ecGame.ecTouchEnd(point.X, point.Y, 1);
                s_waitUntil = elapsed + .2; break;
            }
            case "campaign-ui-check":
                CampaignUiSelfTest.Run();break;
            case "save-name-check":
                CampaignUiSelfTest.SaveNames();break;
            case "campaign-click":
            {
                var point = CampaignUiSelfTest.Center(c.args[0]);
                ecGame.ecTouchBegin(point.X, point.Y, 1); ecGame.ecTouchEnd(point.X, point.Y, 1);
                s_waitUntil = elapsed + .2; break;
            }
            case "conquest-list-check":
                ConquestListSelfTest.Run();break;
            case "conquest-list-click":
            {
                var point = ConquestListSelfTest.Center(c.args[0]);
                ecGame.ecTouchBegin(point.X, point.Y, 1); ecGame.ecTouchEnd(point.X, point.Y, 1);
                s_waitUntil = elapsed + .2; break;
            }
            case "main-menu-check":
                MainMenuSelfTest.Run();break;
            case "native-container-tests":
                NativeContainerSelfTest.Run();break;
            case "legacy-xml-demo":
                LegacyXmlSelfTest.ShowDemo(c.args[0] == "show");break;
            case "editor-widget":
            {
                // Desktop smoke runs can still be in the menu when the first
                // editor command arrives, even though --scenario-editor set
                // the startup flag before game initialization. Make the
                // scripted precondition explicit so Playground AI probes do
                // not fail before reaching the editor.
                if (CStateManager.Instance().currentState is not CEditState)
                {
                    CEditState.PendingFile = "conquest_7.xml";
                    CStateManager.Instance().SetCurState(EDIT);
                    s_waitUntil = elapsed + .5;
                    break;
                }
                var editor=(CEditState)CStateManager.Instance().currentState;
                var p=editor.UI.ControlCenter(c.args[0]);
                string gesture=c.args.Length>1?c.args[1]:"click";
                if(gesture!="up")ecGame.ecTouchBegin(p.X,p.Y,1);
                if(gesture!="down")ecGame.ecTouchEnd(p.X,p.Y,1);
                Log($"Smoke: editor widget {c.args[0]} at {p.X},{p.Y}");s_waitUntil=elapsed+.15;break;
            }
            case "editor-input":
                ((CEditState)CStateManager.Instance().currentState).UI.InputText(c.args[0],string.Join(" ",c.args.Skip(1)));s_waitUntil=elapsed+.10;break;
            case "editor-type":
                foreach(char ch in string.Join(" ",c.args))((CEditState)CStateManager.Instance().currentState).UI.TextEntered(ch);
                s_waitUntil=elapsed+.10;break;
            case "editor-key":
                ((CEditState)CStateManager.Instance().currentState).UI.KeyDown((int)Enum.Parse<Microsoft.Xna.Framework.Input.Keys>(c.args[0]));
                s_waitUntil=elapsed+.10;break;
            case "editor-status":
                ((CEditState)CStateManager.Instance().currentState).UI.ShowStatus(string.Join(" ",c.args));s_waitUntil=elapsed+.10;break;
            case "editor-document":
            {
                var doc=((CEditState)CStateManager.Instance().currentState).Document;
                string snapshot=doc.Xml+"\n"+string.Join("",doc.Enabled.Select(v=>v?'1':'0'));
                if(c.args[0]=="mark")s_editorDocument=snapshot;
                else if(snapshot==s_editorDocument)Log("PASS editor document unchanged");
                else {
                    int difference=Enumerable.Range(0,Math.Min(snapshot.Length,s_editorDocument.Length)).FirstOrDefault(i=>snapshot[i]!=s_editorDocument[i]);
                    Log($"editor document check failed: unexpected mutation at {difference}, lengths {s_editorDocument.Length}/{snapshot.Length}; before {s_editorDocument.Substring(difference,Math.Min(90,s_editorDocument.Length-difference)).Replace("\r","\\r").Replace("\n","\\n")}; after {snapshot.Substring(difference,Math.Min(90,snapshot.Length-difference)).Replace("\r","\\r").Replace("\n","\\n")}");
                }
                break;
            }
            case "editor-target":
            {
                var editor=(CEditState)CStateManager.Instance().currentState;var graphics=ecGraphics.Instance();
                int sourceId=editor.SelectedAreaId;
                int id=c.args.Contains("land")||c.args.Contains("remote")?-1:sourceId;
                if(id<0)id=g_Scene.areaList.Where(a=>a.armyCount==0&&(!c.args.Contains("land")||!a.info.sea)&&
                    (!c.args.Contains("remote")||a.id!=sourceId&&!g_Scene.CheckAdjacent(sourceId,a.id))).Select(a=>{
                    var world=g_Scene.DocumentMap?.Anchor(a.id)??new Microsoft.Xna.Framework.Vector2(a.info.armyPos[0],a.info.armyPos[1]);
                    float x=(world.X-g_Scene.camera.centerPos[0])*g_Scene.camera.scale+graphics.screenW/2;
                    float y=(world.Y-g_Scene.camera.centerPos[1])*g_Scene.camera.scale+graphics.screenH/2;
                    return (a.id,x,y,d:MathF.Abs(x-graphics.screenW/2)+MathF.Abs(y-graphics.screenH/2));
                }).Where(p=>!editor.UI.IsOverUI(p.x,p.y)).MinBy(p=>p.d).id;
                var target=g_Scene.DocumentMap?.Anchor(id)??new Microsoft.Xna.Framework.Vector2(g_Scene.GetArea(id).info.armyPos[0],g_Scene.GetArea(id).info.armyPos[1]);
                float sx=(target.X-g_Scene.camera.centerPos[0])*g_Scene.camera.scale+graphics.screenW/2,sy=(target.Y-g_Scene.camera.centerPos[1])*g_Scene.camera.scale+graphics.screenH/2;
                if(c.args.Contains("move"))ecGame.ecTouchMove(sx,sy,1);
                else {if(!c.args.Contains("up"))ecGame.ecTouchBegin(sx,sy,1);if(!c.args.Contains("down"))ecGame.ecTouchEnd(sx,sy,1);}
                s_waitUntil=elapsed+.15;break;
            }
            case "editor-mark-area":
                s_editorAreas[c.args[0]]=((CEditState)CStateManager.Instance().currentState).SelectedAreaId;break;
            case "editor-tray-drag":
            {
                var editor=(CEditState)CStateManager.Instance().currentState;var before=editor.UI.ControlCenter("depTrayDrag");
                ecGame.ecTouchBegin(before.X,before.Y,1);ecGame.ecTouchMove(before.X+F(c.args[0]),before.Y+F(c.args[1]),1);ecGame.ecTouchEnd(before.X+F(c.args[0]),before.Y+F(c.args[1]),1);
                var after=editor.UI.ControlCenter("depTrayDrag");Log(Microsoft.Xna.Framework.Vector2.Distance(before,after)>5?"PASS editor tray moved":"editor tray movement check failed");s_waitUntil=elapsed+.2;break;
            }
            case "editor-ui-performance":
            {
                var editor=(CEditState)CStateManager.Instance().currentState;editor.UI.Update();
                int layouts=editor.UI.LayoutPasses;long allocated=GC.GetAllocatedBytesForCurrentThread();
                var watch=System.Diagnostics.Stopwatch.StartNew();
                for(int i=0;i<120;i++)editor.UI.Update();
                watch.Stop();allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
                int passes=editor.UI.LayoutPasses-layouts;
                Log($"Editor UI benchmark: 120 idle updates, {passes} layouts, {watch.Elapsed.TotalMilliseconds:F2} ms, {allocated/1024.0:F1} KiB allocated");
                if(c.args.Contains("steady")&&passes>0)throw new InvalidOperationException("idle editor keeps rebuilding layout");
                break;
            }
            case "editor-brush-performance":
            {
                var editor=(CEditState)CStateManager.Instance().currentState;var graphics=ecGraphics.Instance();
                editor.BrushEnabled=true;editor.UseTool(EditorTool.Disable);
                string before=editor.Document.Xml.ToString()+string.Join("",editor.Document.Enabled);
                int layouts=editor.UI.LayoutPasses;var timer=System.Diagnostics.Stopwatch.StartNew();
                float x=graphics.screenW*.3f,y=graphics.screenH*.5f;editor.TouchBegin(x,y,81);
                for(int i=0;i<200;i++)editor.TouchMove(x+(i%40)*2,y+(i/40)*2,81);
                int during=editor.UI.LayoutPasses-layouts;
                editor.TouchEnd(x+78,y+8,81);timer.Stop();
                if(during>2)throw new InvalidOperationException("brush re-laid out UI during movement: "+during);
                if(editor.Document.Xml.ToString()+string.Join("",editor.Document.Enabled)==before)throw new InvalidOperationException("brush benchmark did not hit any region");
                editor.Document.Undo();editor.SyncPreview();editor.UI.Refresh();
                if(editor.Document.Xml.ToString()+string.Join("",editor.Document.Enabled)!=before)throw new InvalidOperationException("brush undo did not restore the full stroke");
                Log($"PASS brush: 200 moves, {during} layout passes, {timer.ElapsedMilliseconds} ms; one undo restores all hits");
                break;
            }
            case "editor-hotseat-fixture":
            {
                var editor = (CEditState)CStateManager.Instance().currentState;
                editor.Change(() => editor.Document.EditRuntime(() =>
                {
                    foreach (var country in editor.Document.Runtime.Countries) country.ai = false;
                }), "全部势力玩家控制回归测试");
                break;
            }
            case "editor-select-faction":
                ((CEditState)CStateManager.Instance().currentState).SelectFaction(c.args[0]);
                break;
            case "playground-hotseat":
            {
                var manager = g_GameManager;
                if (!manager.IsPlayground) throw new InvalidOperationException("Hotseat check needs Playground");
                var game = (CGameState)CStateManager.Instance().currentState;
                if (manager.allCountry.Any(country => country.ai) || manager.GetCurCountry().ai || manager.AIAction)
                    throw new InvalidOperationException("Playground lost player ownership: " + string.Join(",", manager.allCountry.Select(country => country.id + ":" + country.ai)) + "; automatic=" + manager.AIAction);
                Log($"PASS Playground hotseat turn={manager.currentTurnNumMinusOne + 1} player={manager.GetCurCountry().id}");
                if (c.args.Contains("cycle-all"))
                {
                    g_GameSettings.aiHosting = false;
                    int until = manager.currentTurnNumMinusOne + 2, steps = 0;
                    while (manager.currentTurnNumMinusOne < until)
                    {
                        manager.GetCurCountry().FinishAction();
                        game.guiBegin.OnEvent(Event.Button(game.guiBegin.buttonOk));
                        int previous = manager.currentCountryIndex;
                        game.mainGameButtonRoundCheck(Event.Button(game.gameButtonRound));
                        if (manager.currentCountryIndex == previous || manager.AIAction || manager.allCountry.Any(country => country.ai)
                            || ++steps > manager.allCountry.Count * 3)
                            throw new InvalidOperationException("All-player control changed during actual end-turn flow");
                    }
                    Log($"PASS all {manager.allCountry.Count} authored countries stay human over {steps} country turns and two full rounds");
                }
                if (c.args.Contains("end"))
                {
                    game.guiBegin.OnEvent(Event.Button(game.guiBegin.buttonOk));
                    g_GameSettings.aiHosting = false;
                    game.mainGameButtonRoundCheck(Event.Button(game.gameButtonRound));
                }
                if (c.args.Contains("reload"))
                {
                    manager.SaveGame("playground/hotseat.sav");
                    manager.LoadGame("playground/hotseat.sav");
                    manager.RealLoadGame("playground/hotseat.sav");
                }
                if (c.args.Contains("retry-conquest"))
                {
                    manager.gameMode = CGameManager.CONQUEST;
                    manager.RetryGame();
                    manager.InitBattle();
                    manager.TurnBegin();
                    if (manager.allCountry.Any(country => country.ai))
                        throw new InvalidOperationException("Conquest-mode Playground retry replaced authored player ownership");
                    Log("PASS conquest-mode Playground retry retains every authored human country");
                }
                break;
            }
            case "playground-check":
            {
                var manager=g_GameManager;
                if(CStateManager.Instance().currentState.stateId!=GAME||!manager.IsPlayground)throw new InvalidOperationException("Playground did not enter GAME");
                if(!File.Exists(GetDocumentPath("playground/game6.sav")))throw new InvalidOperationException("missing Playground autosave");
                if(File.Exists(GetDocumentPath("game6.sav")))throw new InvalidOperationException("Playground overwrote normal autosave");
                manager.currentTurnNumMinusOne=7;manager.SaveGame("game0.sav");
                manager.currentTurnNumMinusOne=99;manager.LoadGame("playground/game0.sav");manager.RealLoadGame("playground/game0.sav");
                if(!manager.IsPlayground||manager.currentTurnNumMinusOne!=7||(g_Scene.DocumentMap==null)!=(c.args.Contains("legacy")))throw new InvalidOperationException("Playground save roundtrip failed");
                if(c.args.Contains("imported") && c.args.Contains("legacy") && g_Scene.LegacyResources == null)
                    throw new InvalidOperationException("Playground lost the imported legacy map descriptor");
                int medal=g_Commander.medal,stars=g_Commander.GetNumBattleStars(0,0);manager.resultWin=true;manager.BattleVictory();
                if(g_Commander.medal!=medal||g_Commander.GetNumBattleStars(0,0)!=stars)throw new InvalidOperationException("Playground modified profile rewards");
                ((CGameState)CStateManager.Instance().currentState).afterFailureOrVictory();
                if(((CGameState)CStateManager.Instance().currentState).guiResult.buttonNext.IsShown)throw new InvalidOperationException("Playground exposes campaign progression");
                Log("PASS Playground enters battle, autosaves independently, restores manual save, and grants no medals or stars");
                break;
            }
            case "playground-return":
                var playgroundState=(CGameState)CStateManager.Instance().currentState;
                playgroundState.OnEvent(Event.Button(playgroundState.guiResult.buttonBack));s_waitUntil=elapsed+6;break;
            case "editor-sidebar-drag":
            {
                var editor=(CEditState)CStateManager.Instance().currentState;
                var from=editor.UI.ControlCenter("sideUnit"+c.args[0]);var to=editor.UI.ControlCenter("sideUnit"+c.args[1]);
                ecGame.ecTouchBegin(from.X,from.Y,1);ecGame.ecTouchMove(to.X,to.Y,1);ecGame.ecTouchEnd(to.X,to.Y,1);
                s_waitUntil=elapsed+.2;break;
            }
            case "editor-map-switch-fixture":
            {
                var editor=(CEditState)CStateManager.Instance().currentState;
                var entry=new WC2.ScenarioEditor.EditorMapCatalog().Entries.Single(e=>e.Id=="d-day");
                string mask=GetDocumentPath("map-default-test.bin");
                var expected=Enumerable.Range(0,entry.Regions).Select(id=>id%13!=0).ToArray();AreaEnableFile.Write(mask,expected);
                editor.OpenMap(entry with{Switches=mask});
                Log(editor.Document.Enabled.SequenceEqual(expected)&&g_Scene.areaList.Select(a=>a.info.enable).SequenceEqual(expected)?"PASS map default switches inherited":"editor map switches failed");
                editor.NewScenario();Log(editor.Document.Enabled.SequenceEqual(expected)?"PASS blank scenario retains switches":"editor blank scenario switches failed");
                s_waitUntil=elapsed+.2;break;
            }
            case "editor-external-map-fixture":
            {
                var editor = (CEditState)CStateManager.Instance().currentState;
                bool legacy = c.args.Contains("legacy");
                var entry = new WC2.ScenarioEditor.EditorMapCatalog().Entries
                    .First(e => e.Id.StartsWith("external-") && e.Legacy == legacy);
                string mask = GetDocumentPath("external-render-mask.bin");
                AreaEnableFile.Write(mask, Enumerable.Range(0, entry.Regions).Select(id => id > 1).ToArray());
                editor.OpenMap(entry with { Switches = mask });
                if (!legacy)
                {
                    // The miniature geometry fixture has sea domains only; exercise
                    // both display materials without changing its polygon topology.
                    g_Scene.areaList[0].info.sea = false;
                }
                if (g_Scene.areaList.Take(2).Any(a => a.info.enable))
                    throw new InvalidOperationException("External map did not inherit the render mask");
                Log("PASS external " + (legacy ? "legacy" : "new") + " map loads in the editor with disabled land and sea");
                s_waitUntil = elapsed + 2;
                break;
            }
            case "editor-import-map-path":
                ((CEditState)CStateManager.Instance().currentState).UI.ImportMapPath(c.args[0]);
                s_waitUntil = elapsed + 3;
                break;
#if !ANDROID
            case "editor-map-txt-choices":
            {
                var files = MapImportSelfTest.LegacyFixture().Where(f => f.Name != "entrance.json")
                    .Append(new WC2.ScenarioEditor.ScenarioInputFile("a-unused.txt", Encoding.UTF8.GetBytes("kind=legacy\nid=unused\nname=Unused")))
                    .Append(new WC2.ScenarioEditor.ScenarioInputFile("b-selected.txt", Encoding.UTF8.GetBytes("""
                        [map]
                        kind=legacy
                        id=chosen
                        name=Selected TXT map
                        [legacy]
                        areaData=area.bin
                        areaMark=mark.raw
                        adjacency=adj.bin
                        areaTax=tax.xml
                        backgroundTile=tile1.png
                        zoneAtlas=atlas.xml
                        """))).ToArray();
                if (c.args.Contains("zip"))
                {
                    using var bytes = new MemoryStream();
                    using (var zip = new System.IO.Compression.ZipArchive(bytes, System.IO.Compression.ZipArchiveMode.Create, true))
                        foreach (var file in files)
                        {
                            using var output = zip.CreateEntry(file.Name).Open();
                            output.Write(file.Bytes);
                        }
                    files = [new("maps.zip", bytes.ToArray())];
                }
                else
                    files = files.Select(file => new WC2.ScenarioEditor.ScenarioInputFile(file.Name, null)
                    {
                        OpenSource = () => new MemoryStream(file.Bytes, false)
                    }).ToArray();
                ((CEditState)CStateManager.Instance().currentState).UI.ChooseMapEntrance(files);
                s_waitUntil = elapsed + 3;
                break;
            }
            case "editor-map-spool-clean":
                if (Directory.Exists(GetDocumentPath("map-import-temp")) && Directory.EnumerateFiles(GetDocumentPath("map-import-temp")).Any())
                    throw new InvalidOperationException("Map archive temporary files were not released");
                Log("PASS map archive temporary files released");
                break;
#endif
            case "editor-start-imported-playground":
            {
                var editor = (CEditState)CStateManager.Instance().currentState;
                var document = editor.Document;
                for (int id = 0; id < document.Enabled.Length; id++)
                    document.SetEnabled(id, true);
                var factions = new WC2.ScenarioEditor.FactionCatalog();
                document.PutFaction(null, new WC2.ScenarioEditor.FactionSettings("de", "de", "", false, "army", 1, 300, 100, 1, 'a', Microsoft.Xna.Framework.Color.Gray), factions);
                document.PutFaction(null, new WC2.ScenarioEditor.FactionSettings("am", "am", "", true, "army", 1, 300, 100, 1, 'b', Microsoft.Xna.Framework.Color.Green), factions);
                string unit = CObjectDef.Instance().armyDefsById.Values.First().name;
                document.AddArmy(0, "de", unit);
                document.AddArmy(1, "am", unit);
                editor.SyncPreview();
                editor.StartPlayground();
                s_waitUntil = elapsed + 10;
                break;
            }
            case "editor-start-current-playground":
            {
                if (CStateManager.Instance().currentState is not CEditState editor)
                    throw new InvalidOperationException("Current state is not the scenario editor");
                // Keep live repro artifacts inside the workspace when the host
                // profile directory is unavailable in a sandboxed test run.
                string reproDocuments = Environment.GetEnvironmentVariable("WC2_REPRO_DOCUMENTS");
                if (!string.IsNullOrWhiteSpace(reproDocuments)) SetDocumentPath(Path.GetFullPath(reproDocuments));
                editor.StartPlayground();
                s_waitUntil = elapsed + 10;
                Log("Smoke: started Playground from current editor document");
                break;
            }
            case "editor-expect":
            {
                var editor=(CEditState)CStateManager.Instance().currentState;var doc=editor.Document;int id=editor.SelectedAreaId;
                string actual=c.args[0] switch {
                    "owner"=>(string)doc.Area(id)?.Attribute("country"),"enabled"=>doc.Enabled[id].ToString().ToLowerInvariant(),
                    "unowned"=>string.IsNullOrEmpty((string)doc.Area(id)?.Attribute("country")).ToString().ToLowerInvariant(),
                    "armies"=>(doc.Area(id)?.Elements("army").Count()??0).ToString(),"tool"=>editor.ActiveTool.ToString(),
                    "countries"=>doc.Countries.Count().ToString(),"regions"=>doc.Enabled.Length.ToString(),
                    "selected-faction"=>editor.SelectedCountry,
                    "faction-order"=>string.Join(",",doc.Countries.Select(c=>(string)c.Attribute("id"))),
                    "commander-portraits"=>new[]{"bradley","eisenhower","kluge","rundstedt","simonds"}
                        .All(n=>GUIElement.s_TextureRes.HasImage("general_"+n+".png")&&GUIElement.s_TextureRes.HasImage("match_general_"+n+".png")).ToString().ToLowerInvariant(),
                    "faction-mode"=>editor.UI.FactionMode,
                    "faction-options"=>editor.UI.FactionOptions.ToString(),
                    "deployment-mode"=>editor.UI.DeploymentMode,
                    "deployment-options"=>editor.UI.DeploymentOptions.ToString(),
                    "placement-paused"=>editor.UnitPlacementPaused.ToString().ToLowerInvariant(),
                    "brush"=>editor.BrushEnabled.ToString().ToLowerInvariant(),
                    "placement-level"=>editor.PlacementLevel.ToString(),
                    "placement-buffs"=>editor.PlacementBuffs.ToString(),
                    "slot"=>(editor.TargetArmySlot+1).ToString(),
                    "sidebar"=>editor.UI.ArmySidebarVisible.ToString().ToLowerInvariant(),
                    "unit-dock-full-width"=>editor.UI.UnitDockFullWidth.ToString().ToLowerInvariant(),
                    "sidebar-vertical"=>editor.UI.ArmySlotsVertical.ToString().ToLowerInvariant(),
                    "palette-first"=>editor.UI.FirstPaletteUnit,
                    "status-plate-aligned"=>editor.UI.StatusPlateAligned.ToString().ToLowerInvariant(),
                    "roster-open"=>editor.UI.RosterOpen.ToString().ToLowerInvariant(),
                    "roster-selection"=>editor.UI.RosterSelection,
                    "roster-filter"=>editor.UI.RosterFilter,
                    "order-visible"=>editor.UI.OrderVisibleCount.ToString(),
                    "order-list-labelled"=>editor.UI.OrderListLabelled.ToString().ToLowerInvariant(),
                    "tray-folded"=>editor.UI.TrayFolded.ToString().ToLowerInvariant(),
                    "free-move"=>editor.FreeMoveEnabled.ToString().ToLowerInvariant(),
                    "move-pending"=>editor.UnitMovePending.ToString().ToLowerInvariant(),
                    "runtime-bound"=>g_Scene.areaList.All(a=>a.country==doc.Runtime.Areas[a.id].Country&&Enumerable.Range(0,a.armyCount).All(i=>ReferenceEquals(a.army[i],doc.Runtime.Areas[a.id].Armies[i]))).ToString().ToLowerInvariant(),
                    "unit-name"=>doc.Runtime.Area(id)?.Armies.ElementAtOrDefault(editor.TargetArmySlot)?.basicAbilities.name,
                    "front-unit"=>doc.Runtime.Area(id)?.Armies.FirstOrDefault()?.basicAbilities.name,
                    "remembered-armies"=>doc.Runtime.Areas[s_editorAreas[c.args[1]]].Armies.Count.ToString(),
                    "unit-level"=>(string)doc.Area(id)?.Elements("army").ElementAtOrDefault(editor.TargetArmySlot)?.Attribute("level"),
                    "unit-buffs"=>(string)doc.Area(id)?.Elements("army").ElementAtOrDefault(editor.TargetArmySlot)?.Attribute("cards"),
                    "construction"=>(string)doc.Area(id)?.Attribute("construction"),
                    "construction-level"=>(string)doc.Area(id)?.Attribute("level"),
                    "installation"=>(string)doc.Area(id)?.Attribute("installation"),
                    "faction-field"=>editor.UI.FactionField(c.args[1]),
                    "faction-value"=>(string)doc.Country(editor.SelectedCountry)?.Attribute(c.args[1]),
                    "workspace"=>editor.UI.Workspace.ToString(),"selected"=>(id>=0).ToString().ToLowerInvariant(),
                    "configuration-clear"=>editor.UI.ConfigurationClear.ToString().ToLowerInvariant(),
                    "configuration"=>editor.UI.ConfigurationOpen.ToString().ToLowerInvariant(),
                    "confirming"=>editor.UI.Confirming.ToString().ToLowerInvariant(),
                    "saving"=>editor.UI.Saving.ToString().ToLowerInvariant(),
                    "library"=>editor.UI.LoadingLibrary.ToString().ToLowerInvariant(),
                    "library-count"=>editor.UI.LibraryCount.ToString(),
                    "sidebar-buff-options"=>editor.UI.SidebarBuffCount.ToString(),
                    "saved-roundtrip"=>WC2.ScenarioEditor.ScenarioDocument.Load(GetDocumentPath(c.args[1]+".xml"),doc.Enabled.Length).ExportXml().Root.Elements("list").SelectMany(e=>e.Elements()).Select(e=>e.ToString()).SequenceEqual(doc.ExportXml().Root.Elements("list").SelectMany(e=>e.Elements()).Select(e=>e.ToString()))?c.args[1]:"mismatch",
                    "map-results"=>editor.UI.FilteredMapCount.ToString(),"map"=>doc.MapDefinition,"render"=>doc.RenderMode.ToString(),
                    "map-visible"=>editor.UI.VisibleMapCount.ToString(),
                    "map-part"=>editor.UI.BrowsingPart,"dirty"=>doc.Dirty.ToString().ToLowerInvariant(),
                    "economy"=>(g_Scene.DocumentMap?.Attributes.HasEconomy == true).ToString().ToLowerInvariant(),
                    "loading"=>editor.UI.IsLoading.ToString().ToLowerInvariant(),
                    "loading-shown"=>editor.UI.LoadingWasPresented.ToString().ToLowerInvariant(),
                    _=>throw new InvalidOperationException("unknown editor expectation")};
                string expected=c.args[c.args[0] is "faction-field" or "faction-value" or "remembered-armies"?2:1];
                Log(actual==expected?"PASS editor "+c.args[0]+"="+actual:"editor check failed: "+c.args[0]+" expected "+expected+" got "+actual);break;
            }
            case "conquest":
            {
                int conquest = int.Parse(c.args[0], CultureInfo.InvariantCulture);
                var menu = CStateManager.Instance().GetStatePtr(MENU) as CMenuState;
                if (menu == null || conquest < 1) { Log("Smoke: conquest failed: menu unavailable"); break; }
                menu.selectedConquest = conquest - 1;
                var loading = new GUILoading();
                var graphics = ecGraphics.Instance();
                loading.Init(new GUIRect(0, 0, graphics.screenW, graphics.screenH));
                GUIManager.Instance().FadeOut(4, loading);
                break;
            }
            case "wait":
                s_waitUntil = elapsed + F(c.args[0]);
                break;
            case "click":
            {
                float x = F(c.args[0]), y = F(c.args[1]);
                Log($"Smoke: click {x},{y}");
                ecGame.ecTouchBegin(x, y, 1);
                ecGame.ecTouchEnd(x, y, 1);
                break;
            }
            case "press":
                ecGame.ecTouchBegin(F(c.args[0]), F(c.args[1]), 1);
                break;
            case "move":
                ecGame.ecTouchMove(F(c.args[0]), F(c.args[1]), 1);
                break;
            case "release":
                ecGame.ecTouchEnd(F(c.args[0]), F(c.args[1]), 1);
                break;
            case "drag":
            case "swipe":
                s_dragX1 = F(c.args[0]); s_dragY1 = F(c.args[1]); s_dragX2 = F(c.args[2]); s_dragY2 = F(c.args[3]);
                s_dragDuration = c.args.Length > 4 ? F(c.args[4]) : (c.name == "swipe" ? 0.25 : 0.5);
                s_dragStart = elapsed;
                s_dragging = true;
                s_dragTouch = c.name == "swipe";
                Log($"Smoke: {c.name} {s_dragX1},{s_dragY1} -> {s_dragX2},{s_dragY2}");
                if (s_dragTouch) TouchRouter.Instance().Begin(ScriptPointer, s_dragX1, s_dragY1);
                else ecGame.ecTouchBegin(s_dragX1, s_dragY1, 1);
                break;
            case "tap":
            {
                float px = F(c.args[0]), py = F(c.args[1]);
                Log($"Smoke: tap at window pixel {px},{py}");
                TouchRouter.Instance().Begin(ScriptPointer, px, py);
                TouchRouter.Instance().End(ScriptPointer, px, py);
                break;
            }
            case "touch":
            {
                string kind = c.args[0].ToLowerInvariant();
                int id = int.Parse(c.args[1], CultureInfo.InvariantCulture);
                float px = c.args.Length > 2 ? F(c.args[2]) : 0f, py = c.args.Length > 3 ? F(c.args[3]) : 0f;
                var router = TouchRouter.Instance();
                switch (kind)
                {
                    case "down": router.Begin(id, px, py); break;
                    case "move": router.Move(id, px, py); break;
                    case "up": router.End(id, px, py); break;
                    case "cancel": router.Cancel(id); break;
                    default: Log("Smoke: unknown touch event " + kind); break;
                }
                break;
            }
            case "insets":
                WC2Game.HostSafeInsets = new[] { (int)F(c.args[0]), (int)F(c.args[1]), (int)F(c.args[2]), (int)F(c.args[3]) };
                Log($"Smoke: cutout insets {string.Join(',', c.args)}");
                // applied at the start of the next frame
                s_waitUntil = elapsed + 0.1;
                break;
            case "back":
                Log("Smoke: back");
                ecGame.CallNativeExit();
                break;
            case "expectback":
            {
                int expected = int.Parse(c.args[0], CultureInfo.InvariantCulture);
                if (ecGame.BackCount != expected) Log($"expectback failed: {expected} back actions expected, {ecGame.BackCount} happened");
                else Log($"Smoke: {expected} back actions as expected");
                break;
            }
            case "layout":
                LayoutProbe.Run(c.args.Length > 0 ? c.args[0] : "layout");
                break;
            case "bars":
                LayoutProbe.RequestBarsCheck(c.args.Length > 0 ? c.args[0] : "bars");
                s_waitUntil = elapsed + 0.15;
                break;
            case "hittest":
                HitTestProbe.Run(c.args.Length > 0 ? c.args[0] : "hittest");
                break;
            case "ghost":
                LayoutProbe.Ghost(c.args.Length == 0 || c.args[0] != "off");
                break;
            case "mark":
                lock (s_marked) s_marked.Clear();
                s_marking = true;
                break;
            case "expectlog":
            case "expectnolog":
            {
                string text = string.Join(' ', c.args);
                bool found = Marked(text);
                if (found != (c.name == "expectlog")) Log($"{c.name} failed: \"{text}\" {(found ? "was logged" : "was not logged")} since the mark");
                else Log($"Smoke: {c.name} \"{text}\" ok");
                break;
            }
            case "camera":
            {
                var cam = g_Scene.camera;
                float x = cam.centerPos[0], y = cam.centerPos[1], scale = cam.scale;
                string what = c.args.Length > 0 ? c.args[0] : "mark";
                bool moved = MathF.Abs(x - s_cameraX) > 0.5f || MathF.Abs(y - s_cameraY) > 0.5f || MathF.Abs(scale - s_cameraScale) > 0.001f;
                if (what == "moved" && !moved) Log($"camera failed: the map did not move ({x:0.#},{y:0.#} x{scale:0.###})");
                else if (what == "still" && moved) Log($"camera failed: the map moved from {s_cameraX:0.#},{s_cameraY:0.#} to {x:0.#},{y:0.#}");
                else Log($"Smoke: camera {what} at {x:0.#},{y:0.#} x{scale:0.###}");
                s_cameraX = x; s_cameraY = y; s_cameraScale = scale;
                break;
            }
            case "map-detail-test":
            {
                var map = g_Scene.DocumentMap ?? throw new InvalidOperationException("Document map required");
                int focus = Array.IndexOf(map.Attributes.Names, c.args[0]);
                if (focus < 0) throw new InvalidOperationException("Missing fixture label: " + c.args[0]);
                foreach (var area in g_Scene.areaList) area.targetType = 0;
                var point = map.Anchor(focus);
                var nearby = Enumerable.Range(0, g_Scene.areaCount).OrderBy(id =>
                    Microsoft.Xna.Framework.Vector2.DistanceSquared(map.Anchor(id), point)).Take(8).ToArray();
                for (int i = 0; i < nearby.Length; i++) g_Scene.GetArea(nearby[i]).targetType = i % 2 + 1;
                g_Scene.camera.SetPosAndScale(point.X, point.Y, c.args.Length > 1 ? F(c.args[1]) : 2.4f);
                Log($"Map detail fixture: {c.args[0]}, {nearby.Length} recruitment arrows, zoom {g_Scene.camera.scale}");
                break;
            }
            case "presentation-test":
            {
                var map=g_Scene.DocumentMap;if(map==null)throw new InvalidOperationException("Document map required");
                var positions=new List<Microsoft.Xna.Framework.Vector2>();int count=0;
                foreach(string name in new[]{"Rennes","Nantes"}){
                    int id=Array.IndexOf(map.Attributes.Names,name);if(id<0)throw new InvalidOperationException("Missing fixture city: "+name);
                    var area=g_Scene.GetArea(id);if(area.country==null)throw new InvalidOperationException("Fixture city has no owner");
                    if(area.armyCount==0){var entry=new TiXmlElement("army");entry.SetAttribute("type",count==0?"gb-panzer":"gb-heavytank");entry.SetAttribute("level",2);entry.SetAttribute("cards",7);
                        var army=CGameManager.InitArmyFromXml(entry,area.country);if(army==null)throw new InvalidOperationException("Missing fixture army");area.AddArmy(army,false);}
                    area.info.constructionType=count==0?INDUSTRY:CITY;area.info.constructionLevel=2;
                    positions.Add(map.Anchor(id));count++;
                }
                float x=positions.Average(p=>p.X),y=positions.Average(p=>p.Y);
                g_Scene.camera.SetPosAndScale(x,y,c.args.Length>0?F(c.args[0]):1);
                Log($"Map presentation fixture {count} cities, scaled armor, city/industry buildings, zoom {g_Scene.camera.scale}");
                break;
            }
            case "presentation-sea-test":
            {
                var map=g_Scene.DocumentMap;if(map==null)throw new InvalidOperationException("Document map required");
                int city=Array.IndexOf(map.Attributes.Names,"Nantes");var near=map.Anchor(city<0?0:city);
                var ids=Enumerable.Range(0,g_Scene.areaCount).Where(id=>g_Scene.GetArea(id).info.sea&&g_Scene.GetArea(id).country!=null)
                    .OrderBy(id=>Microsoft.Xna.Framework.Vector2.DistanceSquared(map.Anchor(id),near)).Take(2).ToArray();
                if(ids.Length!=2)throw new InvalidOperationException("Two sea areas required");
                for(int i=0;i<ids.Length;i++){
                    var area=g_Scene.GetArea(ids[i]);if(area.armyCount>0)continue;
                    var entry=new TiXmlElement("army");entry.SetAttribute("type",i==0?"gb-panzer":"cruiser");entry.SetAttribute("cards",7);entry.SetAttribute("level",2);
                    var army=CGameManager.InitArmyFromXml(entry,area.country);if(army==null)throw new InvalidOperationException("Missing naval fixture army");area.AddArmy(army,false);
                }
                // Verify the badge cannot move either the ship or its base: actual
                // submitted sprite quads must equal the original pre-badge placement.
                var ship=g_GameRes.imageCarrier;var baseImage=g_GameRes.imageUnitbaseGrey[0];
                ship.RenderEx(100,190,0,-1,1);var expectedX=ship.quad.x.ToArray();var expectedY=ship.quad.y.ToArray();
                baseImage.Render(100,200);var baseX=baseImage.quad.x.ToArray();var baseY=baseImage.quad.y.ToArray();
                g_GameRes.RenderArmyWithNavy(1,1,100,200,armydef_internal.ResolveArmyTypeId("de-infantry"),0xffffffff,true,false,-1,true);
                if(!ship.quad.x.SequenceEqual(expectedX)||!ship.quad.y.SequenceEqual(expectedY)||!baseImage.quad.x.SequenceEqual(baseX)||!baseImage.quad.y.SequenceEqual(baseY))
                    throw new InvalidOperationException("transport badge displaced the original ship or base");
                Log("PASS transport badge preserves original ship and base quads");
                var center=(map.Anchor(ids[0])+map.Anchor(ids[1]))/2;g_Scene.camera.SetPosAndScale(center.X,center.Y,.8f);
                Log("Map sea presentation fixture: original navy sizes, proportional transport badge and grouped HUD");
                break;
            }
            case "wheel":
                ecGame.ecScrollWheel(0f, F(c.args[0]), 0f);
                break;
            case "shot":
                RequestScreenshot(c.args.Length > 0 ? c.args[0] : "shot");
                // the screenshot is taken by the next Draw: give it a frame before continuing
                s_waitUntil = elapsed + 0.15;
                break;
            case "log":
                Log("Smoke: " + string.Join(' ', c.args));
                break;
            case "exit":
                OnExitRequested?.Invoke();
                break;
            default:
                Log("Smoke: unknown command " + c.name);
                break;
        }
    }

    /// <summary>Set by the host; takes a file name without directory.</summary>
    public static Action<string> ScreenshotRequest;

    private static void RequestScreenshot(string name) => ScreenshotRequest?.Invoke(name);
}
