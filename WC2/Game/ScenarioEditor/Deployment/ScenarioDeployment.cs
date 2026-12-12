using System.Xml.Linq;
using Microsoft.Xna.Framework;

namespace WC2.ScenarioEditor;

/// <summary>Editor-only commands. Never execute gameplay cards, costs, cooldowns or turn effects.</summary>
public static class ScenarioDeployment
{
    public static bool IsPlaceableUnitType(string type) => type is not ("air" or "transport");
    public static string Title(EditorTool tool) => tool switch
    {
        EditorTool.Select => "仅选择",
        EditorTool.ForkGarrison => "复制驻军",
        EditorTool.Enable => "启用地块",
        EditorTool.Disable => "禁用地块",
        EditorTool.Owner => "占领地块",
        EditorTool.Abandon => "弃地",
        EditorTool.Unit => "放置单位",
        EditorTool.RemoveUnit => "删除单位",
        EditorTool.LevelUp => "单位升级",
        EditorTool.LevelDown => "单位降级",
        EditorTool.BuffAdd => "添加 buff",
        EditorTool.BuffRemove => "移除 buff",
        EditorTool.City => "城市",
        EditorTool.Industry => "工业",
        EditorTool.Airport => "机场",
        EditorTool.Fort => "要塞",
        EditorTool.Entrenchment => "战壕",
        EditorTool.Antiaircraft => "防空设施",
        EditorTool.Radar => "雷达",
        EditorTool.ClearConstruction => "清除建筑",
        EditorTool.ClearInstallation => "清除工事",
        _ => tool.ToString()
    };
    public static string BuffTitle(ARMY_CARD buff) => EditorBuffCatalog.Title(buff);
    public static void Apply(
        ScenarioDocument doc,
        int id,
        EditorTool tool,
        string country,
        string unit,
        int slot,
        ARMY_CARD buff,
        int level = 0,
        bool sea = false,
        int placementBuffs = 0
    )
    {
        if (id < 0 || id >= doc.Enabled.Length)
            throw new InvalidDataException("请选择地块");
        if (tool == EditorTool.Select)
            return;
        if (tool is EditorTool.Enable or EditorTool.Disable)
        {
            doc.SetEnabled(id, tool == EditorTool.Enable);
            return;
        }

        if (!doc.Enabled[id])
            throw new InvalidDataException("请先启用这个地块");
        if (tool == EditorTool.Owner)
        {
            doc.SetOwner(id, country);
            return;
        }

        var area = doc.Runtime.Areas[id];
        if (tool == EditorTool.Abandon)
        {
            doc.EditRuntime(() =>
            {
                area.Country = null;
                area.Armies.Clear();
                area.Authored = true;
            });
            return;
        }

        if (tool == EditorTool.Unit)
        {
            if (level < 0 || level > MAX_ARMY_LEVEL)
                throw new InvalidDataException("单位等级范围为 0 - 4");
            string owner = area.Country?.id ?? throw new InvalidDataException("请先给无主地块设置归属");
            // 添加单位
            doc.AddArmy(id, owner, unit, level, placementBuffs);
            return;
        }

        if (tool is EditorTool.LevelUp or EditorTool.LevelDown or EditorTool.BuffAdd or EditorTool.BuffRemove or EditorTool.RemoveUnit)
        {
            var army = area.Armies.ElementAtOrDefault(slot) ?? throw new InvalidDataException($"地块 #{id} 没有第 {slot + 1} 槽单位");
            // 移除单位
            if (tool == EditorTool.RemoveUnit)
            {
                doc.RemoveArmy(id, slot);
                return;
            }
            // 升级、降级
            if (tool is EditorTool.LevelUp or EditorTool.LevelDown)
            {
                int next = Math.Clamp(army.level + (tool == EditorTool.LevelUp ? 1 : -1), 0, MAX_ARMY_LEVEL);
                if (next != army.level)
                    doc.EditRuntime(() =>
                    {
                        army.level = next;
                        army.ResetMaxStrength(false);
                        army.hp = army.GetMaxStrength();
                    });
                return;
            }
            // 重新设置单位buff卡
            if (!Enum.IsDefined(buff))
                throw new InvalidDataException("未知 buff");
            int mask = 1 << (int)buff, cards = tool == EditorTool.BuffAdd ? army.cards | mask : army.cards & ~mask;
            if (cards != army.cards)
                doc.EditRuntime(() =>
                {
                    army.cards = cards;
                    army.ResetMaxStrength(false);
                    army.hp = army.GetMaxStrength();
                });
            return;
        }

        string construction = tool switch
        {
            EditorTool.City => "city",
            EditorTool.Industry => "industry",
            EditorTool.Airport => "airport",
            EditorTool.ClearConstruction => "none",
            _ => null
        };
        string installation = tool switch
        {
            EditorTool.Fort => "fort",
            EditorTool.Entrenchment => "entrenchment",
            EditorTool.Antiaircraft => "antiaircraft",
            EditorTool.Radar => "radar",
            EditorTool.ClearInstallation => "none",
            _ => null
        };
        if (construction == null && installation == null)
            throw new InvalidDataException("未知布置操作");
        if (sea && tool is not (EditorTool.ClearConstruction or EditorTool.ClearInstallation))
            throw new InvalidDataException("建筑和地面工事需要陆地地块");
        doc.EditRuntime(() =>
        {
            area.Authored = true;
            if (installation != null)
                area.Installation = (INSTALLATION_TYPE)BattleScenario.ParseInstallation(installation);
            if (construction != null)
            {
                int maximum = tool == EditorTool.City ? MAX_CITY_LEVEL : tool == EditorTool.Industry ? MAX_INDUSTRY_LEVEL : tool == EditorTool.Airport ? MAX_AIRPORT_LEVEL : 0;
                var type = (CONSTRUCTION_TYPE)BattleScenario.ParseConstruction(construction);
                int next = area.Construction == type ? area.ConstructionLevel + 1 : 1;
                area.Construction = type;
                area.ConstructionLevel = Math.Clamp(next, 0, maximum);
            }
        });
    }
}
