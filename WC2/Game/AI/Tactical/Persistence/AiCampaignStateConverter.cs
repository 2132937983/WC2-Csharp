using System.Text.Json;
using System.Text.Json.Serialization;

namespace WC2.AI;

/// <summary>Read both old independent arrays and the common registry. Write one
/// tagged collection only, so a plan cannot acquire two conflicting save copies.
/// The enclosing optional AI save block retains its existing framing.</summary>
internal sealed class AiCampaignStateConverter : JsonConverter<AiCampaignState>
{
    public override AiCampaignState Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("Invalid campaign object");
        int loss = ReadInt(root, "LandingLossTurn", -1);
        JsonElement value;
        var transitions = root.TryGetProperty("Transitions", out value)
            ? value.Deserialize<AiPlanTransition[]>(options) ?? throw new JsonException("Missing plan transitions") : [];
        var forces = root.TryGetProperty("Forces", out value)
            ? value.Deserialize<AiForceState>(options) ?? throw new JsonException("Missing force organization") : new();
        if (root.TryGetProperty("Plans", out var plans))
        {
            if (ReadInt(root, "Format", -1) != 2
                || root.TryGetProperty("Operations", out _) || root.TryGetProperty("StrategicOperations", out _))
                throw new JsonException("Mixed or unsupported long-term plan format");
            return new()
            {
                Plans = plans.Deserialize<AiLongTermPlan[]>(options)
                ?? throw new JsonException("Missing plans"),
                LandingLossTurn = loss,
                Transitions = transitions,
                Forces = forces
            };
        }
        if (root.TryGetProperty("Format", out _))
            throw new JsonException("Plan format without registry");
        return new()
        {
            Operations = root.TryGetProperty("Operations", out value)
                ? value.Deserialize<AiOperation[]>(options) ?? throw new JsonException("Missing objectives") : [],
            StrategicOperations = root.TryGetProperty("StrategicOperations", out value)
                ? value.Deserialize<TacticalStrategicOperation[]>(options) ?? throw new JsonException("Missing regional plans") : [],
            LandingLossTurn = loss,
            Transitions = transitions,
            Forces = forces
        };
    }

    private static int ReadInt(JsonElement root, string name, int fallback)
    {
        if (!root.TryGetProperty(name, out var value))
            return fallback;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int result))
            throw new JsonException($"Invalid long-term plan field {name}");
        return result;
    }

    public override void Write(Utf8JsonWriter writer, AiCampaignState value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("Format", 2);
        writer.WritePropertyName("Plans");
        JsonSerializer.Serialize(writer, value.Plans, options);
        writer.WriteNumber("LandingLossTurn", value.LandingLossTurn);
        writer.WritePropertyName("Transitions");
        JsonSerializer.Serialize(writer, value.Transitions, options);
        writer.WritePropertyName("Forces");
        JsonSerializer.Serialize(writer, value.Forces, options);
        writer.WriteEndObject();
    }
}
