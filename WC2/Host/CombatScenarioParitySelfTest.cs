using System.Text.Json;
using WC2.ScenarioEditor;

namespace WC2;

internal static partial class CombatPipelineSelfTest
{
    /// <summary>Use the shipped Europe 1955 terrain, links, armies and commanders.
    /// Replay isolated frontline engagements from identical complete scenario states;
    /// this is not a replacement AI or a full conquest simulation.</summary>
    internal static void AuditConquest()
    {
        ecGame.ConfigurePaths(null, null);
        CObjectDef.Instance().LoadArmyDef();
        CObjectDef.Instance().LoadCommanderDef();
        LoadConquestFixture();
        var pairs = g_Scene.areaList.Where(a => a.info.enable && !a.info.sea && a.GetArmy(0) != null)
            .SelectMany(a => Enumerable.Range(0, g_Scene.GetNumAdjacentAreas(a.id))
                .Select(i => (Source: a, Target: g_Scene.GetAdjacentArea(a.id, i))))
            .Where(p => p.Target?.GetArmy(0) != null && !p.Target.info.sea
                && p.Source.country != null && p.Target.country != null
                && p.Source.country.alliance != p.Target.country.alliance
                && p.Target.country.alliance != (int)NEUTRAL
                && p.Source.GetArmy(0).basicAbilities.combat.attack.mode != COMBAT_ATTACK_AIRSTRIKE
                // Commander death opens a live GUI dialogue; keep this data-only
                // replay scoped to non-commander top units, without changing production.
                && !p.Source.GetArmy(0).HasCard(COMMANDER) && !p.Target.GetArmy(0).HasCard(COMMANDER))
            .Select(p => (Source: p.Source.id, Target: p.Target.id)).ToArray();
        if (pairs.Length == 0) throw new InvalidOperationException("Europe 1955 has no frontline engagements");
        Console.WriteLine($"Europe 1955: replaying {pairs.Length} non-commander land-frontline pairs.");
        var output = Console.Out;
        int count = 0, differences = 0, damageDifferences = 0;
        try
        {
            Console.SetOut(TextWriter.Null);
            foreach (var pair in pairs)
            foreach (int attackerHealth in new[] { 100, 25 })
            foreach (int health in new[] { 100, 20 })
            for (int seed = 0; seed < 4; seed++)
            {
                var old = ReplayConquest(pair.Source, pair.Target, attackerHealth, health, seed, true);
                var newer = ReplayConquest(pair.Source, pair.Target, attackerHealth, health, seed, false);
                count++;
                if (old.Damage != newer.Damage) damageDifferences++;
                if (old != newer)
                {
                    differences++;
                    if (differences <= 8)
                    {
                        output.WriteLine($"DIFF {pair.Source}->{pair.Target}, attackerHP={attackerHealth}%, defenderHP={health}%, seed={seed}, "
                            + $"damageEqual={old.Damage == newer.Damage}, stateEqual={old.State == newer.State}, "
                            + $"combatRngEqual={old.NextCombatRandom == newer.NextCombatRandom}, aiRngEqual={old.NextAiRandom == newer.NextAiRandom}");
                        if (old.State != newer.State)
                        {
                            Directory.CreateDirectory("tmp/combat-conquest-audit");
                            File.WriteAllText($"tmp/combat-conquest-audit/{differences}-old.json", old.State);
                            File.WriteAllText($"tmp/combat-conquest-audit/{differences}-new.json", newer.State);
                        }
                    }
                }
            }
        }
        finally { Console.SetOut(output); }
        Console.WriteLine($"Europe 1955: {pairs.Length} actual land-frontline pairs, {count} paired battles, "
            + $"{damageDifferences} initial damage differences, {differences} settlement/RNG differences.");
        if (damageDifferences != 0 || differences != 0)
            throw new InvalidOperationException("Europe 1955 combat parity failed; inspect the first differing engagements.");
    }

    private static void LoadConquestFixture()
    {
        g_Scene.LoadAreaData(1);
        g_Scene.LoadAdjoin(1);
        g_Scene.InitAreas(1, "conquest_7.bin");
        var runtime = ScenarioDocument.Load("conquest_7.xml", g_Scene.areaCount).Runtime;
        g_GameManager.allCountry.Clear();
        g_GameManager.belligerentCountry.Clear();
        g_GameManager.dialogueList.Clear();
        g_GameManager.gameMode = CGameManager.CONQUEST;
        g_GameManager.conquestPlayerCountryId = "gb";
        g_GameManager.result = false;
        g_GameManager.AIAction = true; // Hosting does not turn the player's country.ai flag on.
        g_GameManager.randomRewardMedal = 0;
        foreach (var country in runtime.Countries)
        {
            country.ai = country.id != "gb";
            g_GameManager.allCountry.Add(country);
            if (country.alliance != (int)NEUTRAL) g_GameManager.belligerentCountry.Add(country);
        }
        foreach (var data in runtime.Areas)
        {
            var area = g_Scene.GetArea(data.Id);
            area.country = data.Country;
            area.SetConstruction((int)data.Construction, data.ConstructionLevel);
            area.installationType = data.Installation;
            foreach (var army in data.Armies) area.AddArmy(army, true);
        }
        g_Scene.AllAreasEncirclement();
    }

    private sealed record ScenarioParitySnapshot(string Damage, string State, int NextCombatRandom, int NextAiRandom);

    private static ScenarioParitySnapshot ReplayConquest(int sourceId, int targetId,
        int attackerHealth, int health, int seed, bool legacy)
    {
        LoadConquestFixture();
        var source = g_Scene.GetArea(sourceId);
        var target = g_Scene.GetArea(targetId);
        source.GetArmy(0).hp = Math.Max(1, source.GetArmy(0).hp * attackerHealth / 100);
        target.GetArmy(0).hp = Math.Max(1, target.GetArmy(0).hp * health / 100);
        g_GameManager.currentCountryIndex = g_GameManager.allCountry.IndexOf(source.country);
        SetRandSeed(seed);
        SetAIRandSeed(seed + 10000);
        string damage;
        if (legacy)
        {
            var fight = new Depr.LegacyFight();
            fight.FirstAttack(sourceId, targetId);
            damage = $"{fight.startArmyReceiveDamage}/{fight.targetArmyReceiveDamage}/{fight.canCounter}";
            fight.ApplyResult();
            if (fight.startArmySecondAttack || fight.targetArmySecondAttack)
            {
                fight.SecondAttack();
                fight.ApplyResult();
            }
        }
        else
        {
            var fight = new CFight();
            fight.FirstAttack(sourceId, targetId);
            damage = $"{fight.startArmyReceiveDamage}/{fight.targetArmyReceiveDamage}/{fight.canCounter}";
            fight.ApplyResult();
        }
        object Unit(CArmy a) => a == null ? null : new
        {
            Type = a.basicAbilities.name, a.hp, a.maxHp, a.exp, a.level, a.movement,
            a.cards, a.morale, a.moraleUpTurn, Country = a.country?.id
        };
        string state = JsonSerializer.Serialize(new
        {
            Countries = g_GameManager.allCountry.Select(c => new
            {
                c.id, c.commanderAlive, c.commanderTurn, Areas = c.areaIdList.ToArray()
            }).ToArray(),
            Areas = g_Scene.areaList.Select(a => new
            {
                a.id, Owner = a.country?.id, a.info.constructionLevel, a.installationType,
                Units = a.army.Take(a.armyCount).Select(Unit).ToArray(), Moving = Unit(a.armyMovingIn)
            }).ToArray()
        });
        g_FightTextMgr.existingText.Clear();
        g_Scene.medalList.Clear();
        ecEffectManager.Instance().RemoveAll();
        return new(damage, state, GetRand(), GetAIRand());
    }
}
