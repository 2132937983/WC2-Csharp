using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Xna.Framework;

namespace WC2.ScenarioEditor;

public sealed record FactionCommander(string Name, string Country, string Portrait);
public sealed class FactionCatalog
{
    public string[] Flags
    {
        get;
    }
    public FactionCommander[] Commanders
    {
        get;
    }

    public FactionCatalog(IEnumerable<string> loadedFlags = null)
    {
        var atlas = XElement.Parse("<atlas>" + File.ReadAllText(GetPath("army_hd.xml")) + "</atlas>");
        Flags = (loadedFlags ?? atlas.Descendants("Image")
            .Select(e => (string)e.Attribute("name"))
            .Where(n => n.StartsWith("flag_", StringComparison.Ordinal) && n.EndsWith(".png", StringComparison.Ordinal))
            .Select(n => n[5..^4]))
            .Where(n => n != "shadow").Distinct().Order()
            .ToArray();
        var photos = ScenarioDocument.Read("generalphotos.xml").Root.Elements("general")
            .ToDictionary(e => (string)e.Attribute("name"), e => (string)e.Attribute("filename"));
        Commanders = ScenarioDocument.Read("commanderdef.xml").Root.Elements("commander")
            .Select(e => new FactionCommander(
                (string)e.Attribute("name"),
                (string)e.Attribute("country") ?? "",
                photos.GetValueOrDefault((string)e.Attribute("name")) ?? ""
            ))
            .ToArray();
    }
}

public sealed record FactionSettings(
    string Id,
    string Name,
    string Commander,
    bool AI,
    string Defeated,
    float TaxFactor,
    int Money,
    int Industry,
    int TechLevel,
    char Alliance,
    Color Color
)
{
    public const int MinTech = 1, MaxTech = 5;
    public void Validate(FactionCatalog catalog)
    {
        if (!Regex.IsMatch(Id ?? "", "^[A-Za-z0-9_-]{1,20}$"))
            throw new InvalidDataException("势力 ID 使用 1–20 个字母、数字、横线或下划线");
        if (!catalog.Flags.Contains(Name))
            throw new InvalidDataException("请选择有旗帜资源的派系名称");
        if (Commander != "" && !catalog.Commanders.Any(c => c.Name == Commander))
            throw new InvalidDataException("将领不在 commanderdef.xml 中");
        if (Defeated is not ("army" or "core" or "land"))
            throw new InvalidDataException("失败条件请选择 army、core 或 land");
        if (!float.IsFinite(TaxFactor) || TaxFactor < 0)
            throw new InvalidDataException("税收倍率必须为非负数");
        if (Money < 0 || Industry < 0)
            throw new InvalidDataException("经济和工业必须为非负整数");
        if (TechLevel < MinTech || TechLevel > MaxTech)
            throw new InvalidDataException("科技等级范围为 1–5");
        if (Alliance < 'a' || Alliance > 'z')
            throw new InvalidDataException("阵营使用 a–z");
    }

    public static FactionSettings Parse(IReadOnlyDictionary<string, string> fields)
    {
        int Number(string key, string label) => int.TryParse(fields[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : throw new InvalidDataException(label + "请输入整数");
        if (!float.TryParse(fields["taxfactor"], NumberStyles.Float, CultureInfo.InvariantCulture, out float tax))
            throw new InvalidDataException("税收倍率格式不正确");
        byte Channel(string key)
        {
            int n = Number(key, key);
            return n is >= 0 and <= 255 ? (byte)n : throw new InvalidDataException("RGBA 范围为 0–255");
        }

        string alliance = fields["alliance"].Trim();
        if (fields["ai"] is not ("0" or "1"))
            throw new InvalidDataException("控制方式请选择 AI 或玩家");
        if (alliance.Length != 1)
            throw new InvalidDataException("阵营使用一个 a–z 字母");
        return new(
            fields["id"].Trim(),
            fields["name"],
            fields["commander"],
            fields["ai"] == "1",
            fields["defeated"],
            tax,
            Number("money", "经济"),
            Number("industry", "工业"),
            Number("techlevel", "科技等级"),
            alliance[0],
            new Color(Channel("r"), Channel("g"), Channel("b"), Channel("a"))
        );
    }

    public void WriteTo(XElement country)
    {
        country.SetAttributeValue("id", Id);
        country.SetAttributeValue("name", Name);
        country.SetAttributeValue("commander", Commander);
        country.SetAttributeValue("ai", AI ? 1 : 0);
        country.SetAttributeValue("defeated", Defeated);
        country.SetAttributeValue("taxfactor", TaxFactor.ToString("0.000000", CultureInfo.InvariantCulture));
        country.SetAttributeValue("money", Money);
        country.SetAttributeValue("industry", Industry);
        country.SetAttributeValue("techlevel", TechLevel);
        country.SetAttributeValue("alliance", Alliance);
        country.SetAttributeValue("r", Color.R);
        country.SetAttributeValue("g", Color.G);
        country.SetAttributeValue("b", Color.B);
        country.SetAttributeValue("a", Color.A);
    }
}

public static class FactionColor
{
    public static Color FromHsv(float hue, float saturation, float value, byte alpha = 255)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);
        float c = value * saturation, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = value - c;
        var (r, g, b) = hue switch
        {
            < 60 => (c, x, 0f),
            < 120 => (x, c, 0f),
            < 180 => (0f, c, x),
            < 240 => (0f, x, c),
            < 300 => (x, 0f, c),
            _ => (c, 0f, x)
        };
        return new((byte)MathF.Round((r + m) * 255), (byte)MathF.Round((g + m) * 255), (byte)MathF.Round((b + m) * 255), alpha);
    }

    public static (float H, float S, float V) ToHsv(Color color)
    {
        float r = color.R / 255f, g = color.G / 255f, b = color.B / 255f, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        float h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return ((h + 360) % 360, max == 0 ? 0 : d / max, max);
    }

    public static string Hex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}";
    public static Color ParseHex(string text, byte existingAlpha)
    {
        text = text.Trim().TrimStart('#');
        if (text.Length is not (6 or 8) || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint n))
            throw new InvalidDataException("HEX 使用 RRGGBB 或 RRGGBBAA");
        return text.Length == 6
            ? new Color((byte)(n >> 16), (byte)(n >> 8), (byte)n, existingAlpha)
            : new Color((byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n);
    }
}
