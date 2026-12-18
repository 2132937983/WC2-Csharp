using System.Buffers.Binary;
using System.Xml.Linq;
using WC2.AI;
using WC2.ScenarioEditor;

namespace WC2;

internal static class SpectatorSelfTest
{
    internal static int Run(string folder)
    {
        ecGame.ConfigurePaths(null, null);
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Spectator: " + message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        var countries = new List<Belligerent>();
        var xml = XDocument.Load(GetPath("conquest_7.xml"));
        string observerId = (string)xml.Root.Elements("list").Where(e => (string)e.Attribute("name") == "country")
            .Elements("country").Single(e => (string)e.Attribute("spectator") == "1").Attribute("id");
        BattleScenario.GetBattleBelligerentList("conquest_7.xml", countries, true);
        Check(countries.Any(c => c.id == "ru") && countries.Any(c => c.id == "gb")
            && countries.Count(c => c.id == observerId) == 1,
            "Europe 1955 offers its normal countries plus the observer");
        byte[] mask = File.ReadAllBytes(GetPath("conquest_7.bin"));
        byte[] originalMap = File.ReadAllBytes(GetPath("adjion1.bin"));
        int count = BinaryPrimitives.ReadInt32LittleEndian(mask);
        int neighbors = BinaryPrimitives.ReadInt32LittleEndian(originalMap.AsSpan(4 + 1171 * 68));
        Check(mask[4 + 1171] == 1 && Enumerable.Range(0, neighbors).All(i =>
            mask[4 + BinaryPrimitives.ReadInt32LittleEndian(originalMap.AsSpan(8 + 1171 * 68 + i * 4))] == 0),
            "Madrid #1171 is enabled while all its original neighbors stay disabled");
        var runtime = new ScenarioRuntime(xml, count);
        Check(runtime.Country(observerId).IsSpectator && runtime.Area(1171).Country.id == observerId
            && (string)runtime.Export(xml).Root.Elements("list").Single(e => (string)e.Attribute("name") == "country")
                .Elements("country").Single(e => (string)e.Attribute("id") == observerId).Attribute("spectator") == "1",
            "editor scenario import/export retains the observer role and Madrid ownership");
        var pacific = XDocument.Load(GetPath("conquest_2.xml"));
        var pacificRuntime = new ScenarioRuntime(pacific, count);
        var pacificMask = File.ReadAllBytes(GetPath("conquest_2.bin"));
        int pacificNeighbors = BinaryPrimitives.ReadInt32LittleEndian(originalMap.AsSpan(4 + 1773 * 68));
        Check(pacificRuntime.Country("obs").IsSpectator && pacificRuntime.Area(1773).Country.id == "obs"
            && pacificMask[4 + 1773] == 1 && Enumerable.Range(0, pacificNeighbors).All(i =>
                pacificMask[4 + BinaryPrimitives.ReadInt32LittleEndian(originalMap.AsSpan(8 + 1773 * 68 + i * 4))] == 0),
            "Pacific 1942 has an enabled isolated observer land tile at its southeast corner");
        var pacificCountries = new List<Belligerent>();
        BattleScenario.GetBattleBelligerentList("conquest_2.xml", pacificCountries, true);
        Check(pacificCountries.Count(c => c.id == "obs") == 1 && pacificCountries.Any(c => c.id == "gb"),
            "Pacific 1942 offers the observer alongside its original playable factions");
        var america = XDocument.Load(GetPath("conquest_5.xml"));
        var americaRuntime = new ScenarioRuntime(america, count);
        var americaMask = File.ReadAllBytes(GetPath("conquest_5.bin"));
        int mexicoNeighbors = BinaryPrimitives.ReadInt32LittleEndian(originalMap.AsSpan(4 + 1592 * 68));
        var americaCountries = new List<Belligerent>();
        BattleScenario.GetBattleBelligerentList("conquest_5.xml", americaCountries, true);
        Check(americaRuntime.Country("obs").IsSpectator && americaRuntime.Country("obs").name == "es"
            && americaRuntime.Area(1592).Country.id == "obs" && americaMask[4 + 1592] == 1
            && americaCountries.Count(c => c.id == "obs") == 1 && americaCountries.Any(c => c.id == "am")
            && Enumerable.Range(0, mexicoNeighbors).All(i => americaMask[4 + BinaryPrimitives.ReadInt32LittleEndian(
                originalMap.AsSpan(8 + 1592 * 68 + i * 4))] == 0),
            "North America 1945 offers a Spanish observer at isolated Mexico City without opening neighboring land");

        var targetOwner = g_Scene.GetArea(1).country;
        targetOwner.IsSpectator = true;
        try
        {
            var assist = CActionAssist.Instance();
            Check(!assist.getAlliance(0, 1, (int)ENEMY) && !assist.getAlliance(0, 1, (int)NOT_ALLY),
                "legacy AI does not acquire an observer even under a hostile alliance number");
            Check(!assist.aiCheckAttackable(0, 1, 0, 0) && !assist.aiCheckMoveable(0, 1, 0, 0),
                "normal attack and movement validation protect observer territory");
            Check(!g_Scene.GetArea(0).country.CheckCardTargetArea(new CardDef(), 1),
                "card targeting also protects observers");
        }
        finally { targetOwner.IsSpectator = false; }

        var player = new CCountry { id = "player", alliance = 1, ai = false };
        player.areaIdList.Add(0);
        var observer = new CCountry { id = "observer", name = "es", alliance = 2, ai = true, IsSpectator = true };
        observer.areaIdList.Add(1);
        var manager = new CGameManager { victoryTurn = 10000, currentCountryIndex = 0 };
        manager.allCountry.AddRange([player, observer]);
        Check(manager.CheckAndSetResult() && manager.resultWin,
            "a surviving observer never blocks an ordinary player's victory");
        player.ai = true;
        observer.ai = false;
        manager.result = false;
        Check(!manager.CheckAndSetResult() && !manager.result,
            "selecting the observer does not claim victory, defeat or completion");
        string path = Path.Combine(folder, "spectator-extension.bin");
        using (var file = new ecFile()) { file.Open(path, "wb"); AiPersistence.Write(file, manager); }
        observer.IsSpectator = false;
        using (var file = new ecFile()) { file.Open(path, "rb"); AiPersistence.Restore(AiPersistence.Read(file), manager); }
        Check(observer.IsSpectator && observer.Ai.Engine == "legacy",
            "observer role survives save/load even when every country uses legacy AI");
        return checks;
    }
}
