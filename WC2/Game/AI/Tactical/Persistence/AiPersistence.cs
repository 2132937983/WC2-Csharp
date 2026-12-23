using System.Text.Json;
using System.Xml.Linq;

namespace WC2.AI;

/// <summary>Optional trailing save block. Original fixed-width headers and movement
/// undo records remain independent; legacy-only games need no new block.</summary>
internal static class AiPersistence
{
    private const int Magic = 0x31494154;
    private sealed record CountryEntry(string Id, AiSelection Selection, AiBudgetState Budget, bool Spectator = false,
        AiSelection ScenarioSelection = null, AiCampaignState Campaign = null);
    private sealed record SaveData(int Version, CountryEntry[] Countries);

    internal static void Write(ecFile file, CGameManager manager)
    {
        if (!manager.allCountry.Any(c => c.Ai.Tactical || c.ScenarioAi?.Tactical == true || c.IsSpectator)) return;
        var data = new SaveData(1, manager.allCountry.Select(c => new CountryEntry(c.id, c.Ai, c.AiBudget, c.IsSpectator, c.ScenarioAi, c.AiCampaign)).ToArray());
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(data);
        file.WriteInt32(Magic); file.WriteInt32(bytes.Length); file.Write(bytes, (uint)bytes.Length);
    }

    internal static byte[] Read(ecFile file)
    {
        if (file.GetSize() - file.GetCurPos() < 8) return null;
        long start = file.GetCurPos();
        if (file.ReadInt32() != Magic) { file.Seek(start, 0); return null; }
        int length = file.ReadInt32();
        return length > 0 && length <= 4 * 1024 * 1024 && length <= file.GetSize() - file.GetCurPos()
            ? file.ReadBytes(length) : null;
    }

    internal static void Restore(byte[] payload, CGameManager manager)
    {
        if (payload == null) return;
        try
        {
            var data = JsonSerializer.Deserialize<SaveData>(payload);
            if (data?.Version != 1 || data.Countries?.Length != manager.allCountry.Count)
                throw new InvalidDataException("AI save country count/version mismatch");
            for (int i = 0; i < data.Countries.Length; i++)
            {
                var c = data.Countries[i];
                if (c.Id != manager.allCountry[i].id || c.Selection?.Engine is not ("legacy" or "tactical-v1" or "tactical-v2" or "tactical-v3" or "tactical-v4" or "tactical-v5" or "tactical-v6")
                    || c.Selection.Policy == null || c.Budget == null) throw new InvalidDataException("Invalid AI country data");
                c.Selection.Policy.Validate();
                if (c.ScenarioSelection is { } scenario)
                {
                    if (scenario.Engine is not ("legacy" or "tactical-v1" or "tactical-v2" or "tactical-v3" or "tactical-v4" or "tactical-v5" or "tactical-v6") || scenario.Policy == null)
                        throw new InvalidDataException("Invalid authored AI selection");
                    scenario.Policy.Validate();
                }
                c.Campaign?.Validate(g_Scene.areaCount);
                if (c.Budget.MoneySpent?.Length != 5 || c.Budget.IndustrySpent?.Length != 5
                    || c.Budget.Strikes == null || c.Budget.Strikes.Count > g_Scene.areaCount
                    || c.Budget.MoneySpent.Concat(c.Budget.IndustrySpent).Any(v => !double.IsFinite(v) || v < 0)
                    || c.Budget.Strikes.Any(p => p.Key < 0 || p.Key >= g_Scene.areaCount || p.Value < 0))
                    throw new InvalidDataException("Invalid AI budget data");
            }
            for (int i = 0; i < data.Countries.Length; i++)
            {
                manager.allCountry[i].Ai = data.Countries[i].Selection;
                manager.allCountry[i].ScenarioAi = data.Countries[i].ScenarioSelection
                    ?? manager.allCountry[i].ScenarioAi ?? data.Countries[i].Selection;
                if (manager.allCountry[i].Ai.Engine == "tactical-v1")
                    manager.allCountry[i].Ai = manager.allCountry[i].Ai with
                    {
                        Policy = manager.allCountry[i].Ai.Policy with { CombatDepth = 0 }
                    };
                manager.allCountry[i].AiBudget = data.Countries[i].Budget;
                manager.allCountry[i].AiCampaign = data.Countries[i].Campaign ?? new();
                manager.allCountry[i].IsSpectator = data.Countries[i].Spectator;
            }
            manager.belligerentCountry.RemoveAll(c => c.IsSpectator);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
        {
            Log("AI save extension ignored: " + ex.Message);
        }
    }

    internal static void WriteXml(XElement xml, AiSelection selection)
    {
        if (!selection.Tactical) return;
        xml.SetAttributeValue("ai-engine", selection.Engine);
        xml.Attribute("ai-config")?.Remove();
        xml.Element("ai-policy")?.Remove();
        var policy = new XElement("ai-policy");
        foreach (var p in typeof(AiPolicy).GetProperties()) policy.SetAttributeValue(p.Name, p.GetValue(selection.Policy));
        xml.Add(policy);
    }
}
