using WC2.AI;

namespace WC2;

internal static class AllAiModeSelfTest
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("All AI mode: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var manager = g_GameManager;
        var savedCountries = manager.allCountry.ToArray();
        int mode = g_GameSettings.allAiMode;
        string documents = DocumentFilePath;
        string folder = Path.GetFullPath("tmp/all-ai-mode-settings");
        Directory.CreateDirectory(folder);
        var human = new CCountry { id = "human", alliance = 1, ai = false,
            Ai = new("tactical-v1", new() { CombatDepth = 0 }) };
        var ally = new CCountry { id = "ally", alliance = 1, ai = true };
        var enemy = new CCountry { id = "enemy", alliance = 2, ai = true,
            Ai = new("tactical-v1", new() { CombatDepth = 0, ReserveFraction = .4 }) };
        var observer = new CCountry { id = "observer", alliance = 3, ai = true, IsSpectator = true };
        try
        {
            manager.allCountry.Clear(); manager.allCountry.AddRange([human, ally, enemy, observer]);
            var humanPolicy = human.Ai;
            var budget = enemy.AiBudget;
            enemy.money = 137; enemy.industry = 59; enemy.taxRate = 1.15f;
            g_GameSettings.allAiMode = -1;
            manager.ApplyAllAiMode();
            Check(ally.Ai.Engine == "legacy" && enemy.Ai.Engine == "tactical-v1",
                "older settings preserve authored country AI until a global choice is committed");
            g_GameSettings.allAiMode = 1;
            manager.ApplyAllAiMode();
            Check(ally.Ai.Engine == "tactical-v6" && enemy.Ai.Engine == "tactical-v6"
                && enemy.Ai.Policy.CombatDepth > 0 && enemy.Ai.Policy.ReserveFraction == .4,
                "advanced selection enables v6 for both allied and hostile computer countries with authored policy knobs");
            Check(human.Ai == humanPolicy && observer.Ai.Engine == "legacy",
                "global AI selection leaves human hosting policy and spectator role untouched");
            Check(enemy.money == 137 && enemy.industry == 59 && enemy.taxRate == 1.15f
                && ReferenceEquals(enemy.AiBudget, budget),
                "changing algorithm does not alter money industry tax rate or reset turn spending");
            g_GameSettings.allAiMode = 0;
            manager.ApplyAllAiMode();
            Check(ally.Ai.Engine == "legacy" && enemy.Ai.Engine == "legacy" && human.Ai == humanPolicy,
                "unchecking advanced AI returns all computer countries to ordinary AI");
            g_GameSettings.allAiMode = -1;
            manager.ApplyAllAiMode();
            Check(ally.Ai.Engine == "legacy" && enemy.Ai.Engine == "tactical-v1"
                && enemy.Ai.Policy.CombatDepth == 0 && enemy.Ai.Policy.ReserveFraction == .4,
                "scenario configuration restores each original engine and policy after global overrides");
            g_GameSettings.allAiMode = 0;
            manager.ApplyAllAiMode();
            string savePath = Path.Combine(folder, "authored-policy.bin");
            using (var file = new ecFile()) { file.Open(savePath, "wb"); AiPersistence.Write(file, manager); }
            enemy.ScenarioAi = AiSelection.Legacy;
            using (var file = new ecFile())
            {
                file.Open(savePath, "rb"); AiPersistence.Restore(AiPersistence.Read(file), manager);
            }
            Check(enemy.Ai.Engine == "legacy" && enemy.ScenarioAi.Engine == "tactical-v1",
                "a save made under ordinary override retains the authored AI for later restoration");
            g_GameSettings.allAiMode = -1;
            manager.ApplyAllAiMode();
            Check(enemy.Ai.Engine == "tactical-v1", "scenario choice restores authored policy after actual save/load");
            g_GameSettings.allAiMode = 1;
            manager.ApplyAllAiMode();
            using (var file = new ecFile()) { file.Open(savePath, "wb"); AiPersistence.Write(file, manager); }
            enemy.Ai = AiSelection.Legacy;
            using (var file = new ecFile())
            {
                file.Open(savePath, "rb"); AiPersistence.Restore(AiPersistence.Read(file), manager);
            }
            Check(enemy.Ai.Engine == "tactical-v6" && enemy.ScenarioAi.Engine == "tactical-v1",
                "v6 effective selection and the authored older engine both survive save/load");
            SetDocumentPath(folder);
            foreach (int selected in new[] { -1, 0, 1 })
            {
                var saved = new CGameSettings { allAiMode = selected };
                saved.SaveSettings();
                var loaded = new CGameSettings(); loaded.LoadSettings();
                Check(loaded.allAiMode == selected, "global AI setting round-trips mode " + selected);
            }
            byte[] bytes = File.ReadAllBytes(GetDocumentPath("settings.cfg"));
            var debugSettings = new CGameSettings { aiForceDebug = true };
            debugSettings.SaveSettings();
            var debugReload = new CGameSettings(); debugReload.LoadSettings();
            Check(debugReload.aiForceDebug, "cluster debug preference persists without requiring environment variables");
            File.WriteAllBytes(GetDocumentPath("settings.cfg"), bytes.Take(48).ToArray());
            var oldDebug = new CGameSettings(); oldDebug.LoadSettings();
            Check(!oldDebug.aiForceDebug, "existing profiles without a debug extension keep the overlay disabled");
            File.WriteAllBytes(GetDocumentPath("settings.cfg"), bytes.Take(44).ToArray());
            var old = new CGameSettings(); old.LoadSettings();
            Check(old.allAiMode == -1, "previous settings without the new field preserve scenario-specific AI");
        }
        finally
        {
            SetDocumentPath(documents);
            g_GameSettings.allAiMode = mode;
            manager.allCountry.Clear(); manager.allCountry.AddRange(savedCountries);
        }
        return checks;
    }
}
