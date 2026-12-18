using System.Xml.Linq;
using WC2.ScenarioEditor;
using WC2.MapRuntime;

namespace WC2;

internal static class PlaygroundSelfTest
{
    internal static void Run(string root,Action<bool,string> check)
    {
        int count=new MapGeometry(MapDocument.Load(GetPath("maps/d-day-detailed.xml"))).Regions.Length;
        var document=ScenarioDocument.Load("conquest_11.xml",count);
        string before=document.Xml.ToString();bool dirty=document.Dirty;
        document.SetEnabled(0,false);
        string uri=PlaygroundSession.Create(document);
        var input=ScenarioDocument.Read(uri);
        check(document.Dirty&&!document.Enabled[0]&&uri.Length<32,"Playground snapshots preserve the dirty editor draft and fit legacy save headers");
        string descriptor=GetPath((string)input.Root.Attribute("map-definition"));
        var wrapper=XDocument.Load(descriptor);
        var map=MapDocument.Load(Path.Combine(Path.GetDirectoryName(descriptor)!, (string)wrapper.Root.Attribute("document")));
        check(new MapGeometry(map).Regions.Length==count&&File.Exists(map.Resolve(map.Links.Uri)),"Playground snapshot rebases board-package geometry and authored links");
        var snapshot=ScenarioDocument.Load(uri,count);
        check(!snapshot.Enabled[0]&&snapshot.Countries.Count()==document.Countries.Count(),"Playground input inherits edited switches and factions");
        var external=PlaygroundSession.Create(GetPath("conquest_11.xml"));
        check(ScenarioDocument.Load(external,count).Enabled.All(v=>v),"built-in Playground input leaves its original switches unchanged");
        var imported=ScenarioStorage.Import([new("export.zip",ScenarioExport.Build(document,"trial"))]);
        var importedUri=PlaygroundSession.Create(imported);
        check(!ScenarioDocument.Load(importedUri,count).Enabled[0],"exported ZIP scenarios can start independent Playground sessions");
        document.Undo();check(document.Xml.ToString()==before&&dirty==false,"snapshot creation never inserts an undo step into the editor draft");

        var manager=new CGameManager();manager.NewPlayground(uri);
        manager.gameMode = CGameManager.CONQUEST;
        check(!manager.UsesConquestPlayerOverride, "conquest-mode Playground inputs and retries preserve every authored player instead of selecting only one");
        manager.gameMode = CGameManager.CAMPAIGN;
        int medals=g_Commander.medal,stars=g_Commander.GetNumBattleStars(0,0);
        manager.resultWin=true;manager.BattleVictory();
        check(g_Commander.medal==medals&&g_Commander.GetNumBattleStars(0,0)==stars&&manager.campaignRewardMedal==0,"Playground victories award neither medals nor campaign stars");
        check(manager.SaveSlotPath("game6.sav")=="playground/game6.sav"&&manager.SaveSlotPath("playground/game0.sav")=="playground/game0.sav", "automatic and manual Playground slots use an idempotent separate namespace");
        manager.SaveGame("game0.sav");
        check(File.Exists(GetDocumentPath("playground/game0.sav"))&&!File.Exists(GetDocumentPath("game0.sav")),"Playground saving never creates a normal game slot");
        var header=new SaveHeader();
        check(manager.GetSaveHeader("game0.sav",header)&&header.battleFileName==uri,"Playground save header retains its isolated input URI");
        manager.LeavePlayground();check(!manager.GetSaveHeader("game0.sav",new()),"normal save listings do not expose Playground slots");
        manager.LoadGame("playground/game0.sav");
        check(manager.IsPlayground&&manager.battleFileName==uri&&!manager.isNewGame,"loading a Playground slot restores the sandbox context");
        manager.RetryGame();check(manager.IsPlayground&&manager.isNewGame&&manager.battleFileName==uri,"Playground retry uses its own original snapshot");
        manager.NewGame((int)CGameManager.CONQUEST,0,0,0);
        check(manager.UsesConquestPlayerOverride, "normal conquests retain the original single-player country override");
        check(!manager.IsPlayground&&manager.SaveSlotPath("game0.sav")=="game0.sav","starting a normal game restores ordinary save routing");
    }
}
