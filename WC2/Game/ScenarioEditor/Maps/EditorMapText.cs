using System.Globalization;
using System.Text.Json;

namespace WC2.ScenarioEditor;

/// <summary>Phone-friendly map entrance: one key=value per line, no JSON quoting
/// or arrays. Normalizes into the existing manifest model for shared validation.</summary>
internal static class EditorMapText
{
    internal static JsonDocument Parse(string text)
    {
        var map = new Dictionary<string, object> { ["format"] = "wc2-editor-map", ["version"] = 1 };
        var legacy = new Dictionary<string, object>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var atlases = new List<string>();
        var tiles = new List<string>();
        string section = "map";
        int lineNumber = 0;
        foreach (string raw in text.Split('\n'))
        {
            lineNumber++;
            string line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
                continue;
            InvalidDataException Error(string message) => new($"TXT 第 {lineNumber} 行：{message}");
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim().ToLowerInvariant();
                if (section is not ("map" or "legacy"))
                    throw Error("只支持 [map] 和 [legacy] 分组");
                continue;
            }
            int separator = line.IndexOf('=');
            if (separator <= 0)
                throw Error("请使用 key=value，每项单独一行");
            string key = line[..separator].Trim().ToLowerInvariant();
            string value = line[(separator + 1)..].Trim();
            if (section == "legacy" && key is "zoneatlas" or "backgroundtile")
            {
                if (value.Length == 0)
                    throw Error("文件名不能为空");
                (key == "zoneatlas" ? atlases : tiles).Add(value);
                continue;
            }
            if (!seen.Add(section + ":" + key))
                throw Error("重复设置：" + key);
            if (section == "map")
            {
                switch (key)
                {
                    case "format": map["format"] = value; break;
                    case "version":
                        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int version))
                            throw Error("version 必须为整数");
                        map["version"] = version;
                        break;
                    case "id": case "name": case "document": map[key] = value; break;
                    case "kind": map[key] = value.ToLowerInvariant(); break;
                    case "areasenable": map["areasEnable"] = value.Length == 0 ? null : value; break;
                    case "scenescale":
                        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float scale)
                            || !float.IsFinite(scale) || scale <= 0 || scale > 10000)
                            throw Error("sceneScale 必须大于 0 且不超过 10000，使用小数点");
                        map["sceneScale"] = scale;
                        break;
                    default: throw Error("未知字段：" + key);
                }
            }
            else
            {
                string canonical = key switch
                {
                    "areadata" => "areaData", "areamark" => "areaMark", "adjacency" => "adjacency",
                    "areatax" => "areaTax", "backgroundpattern" => "backgroundPattern",
                    _ => throw Error("未知旧版字段：" + key)
                };
                legacy[canonical] = value;
            }
        }
        if (atlases.Count > 0)
            legacy["zoneAtlases"] = atlases;
        if (tiles.Count > 0)
        {
            if (legacy.ContainsKey("backgroundPattern"))
                throw new InvalidDataException("TXT 的 backgroundPattern 与 backgroundTile 只能选择一种");
            legacy["backgroundTiles"] = tiles;
        }
        if (legacy.Count > 0)
            map["legacy"] = legacy;
        return JsonSerializer.SerializeToDocument(map);
    }
}
