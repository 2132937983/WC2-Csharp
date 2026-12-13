using System.Xml.Linq;

namespace WC2.ScenarioEditor;

public sealed class ScenarioArea
{
    public int Id
    {
        get; init;
    }
    public CCountry Country
    {
        get; set;
    }
    public CONSTRUCTION_TYPE Construction
    {
        get; set;
    }
    public int ConstructionLevel
    {
        get; set;
    }
    public INSTALLATION_TYPE Installation
    {
        get; set;
    }
    public List<CArmy> Armies { get; } = [];

    internal XElement Template;
    internal bool Authored;
}

/// <summary>Authoritative editable runtime objects. XML is only an import/export boundary.</summary>
public sealed class ScenarioRuntime
{
    public List<CCountry> Countries { get; } = [];
    public ScenarioArea[] Areas
    {
        get;
    }
    public bool[] Enabled
    {
        get;
    }
    internal Dictionary<CCountry, XElement> CountryTemplates { get; } = [];
    internal Dictionary<CArmy, XElement> ArmyTemplates { get; } = [];

    public CCountry Country(string id) => Countries.FirstOrDefault(c => c.id == id);
    public ScenarioArea Area(int id) => id >= 0 && id < Areas.Length ? Areas[id] : null;
    internal ScenarioRuntime(XDocument source, int count, bool[] enabled = null)
    {
        Areas = Enumerable.Range(0, count).Select(id => new ScenarioArea { Id = id }).ToArray();
        Enabled = enabled ?? Enumerable.Repeat(true, count).ToArray();
        static int Int(XElement e, string key, int fallback = 0) => (int?)e.Attribute(key) ?? fallback;
        foreach (var e in source.Root.Elements("list").Where(e => (string)e.Attribute("name") == "country").Elements("country"))
        {
            var country = new CCountry
            {
                id = (string)e.Attribute("id"),
                name = (string)e.Attribute("name") ?? (string)e.Attribute("id"),
                ai = Int(e, "ai", 1) != 0,
                IsSpectator = (string)e.Attribute("spectator") is "1" or "true",
                defeatType = (DEFEAT_TYPE)BattleScenario.ParseDefeat((string)e.Attribute("defeated")),
                alliance = BattleScenario.ParseAlliance((string)e.Attribute("alliance")),
                taxRate = (float?)e.Attribute("taxfactor") ?? 1,
                money = Int(e, "money"),
                industry = Int(e, "industry"),
                tech = Int(e, "techlevel", 1),
                r = (byte)Math.Clamp(Int(e, "r", 255), 0, 255),
                g = (byte)Math.Clamp(Int(e, "g", 255), 0, 255),
                b = (byte)Math.Clamp(Int(e, "b", 255), 0, 255),
                a = (byte)Math.Clamp(Int(e, "a", 100), 0, 255),
                commanderDef = CObjectDef.Instance().GetCommanderDef((string)e.Attribute("commander"))
            };
            // Keep the reference even when the definition is unavailable during a data-only import.
            if (country.commanderDef == null && !string.IsNullOrEmpty((string)e.Attribute("commander")))
                country.commanderDef = new CommanderDef
                {
                    name = (string)e.Attribute("commander")
                };
            Countries.Add(country);
            CountryTemplates[country] = new XElement(e);
        }

        foreach (var e in source.Root.Elements("list").Where(e => (string)e.Attribute("name") == "area").Elements("area"))
        {
            var area = Area((int)e.Attribute("id")) ?? throw new InvalidDataException("关卡地块 ID 与地图不匹配");
            area.Authored = true;
            area.Template = new XElement(e);
            area.Country = Country((string)e.Attribute("country"));
            area.Construction = (CONSTRUCTION_TYPE)BattleScenario.ParseConstruction((string)e.Attribute("construction"));
            area.ConstructionLevel = Int(e, "level");
            area.Installation = (INSTALLATION_TYPE)BattleScenario.ParseInstallation((string)e.Attribute("installation"));
            foreach (var unit in e.Elements("army"))
            {
                string name = (string)unit.Attribute("type") ?? "";
                var definition = CObjectDef.Instance().armyDefsById.Values.FirstOrDefault(a => a.name == name) ?? new ArmyDef
                {
                    id = -1,
                    name = name,
                    hp = 1
                };
                var army = new CArmy();
                army.Init(definition, area.Country);
                army.level = Int(unit, "level");
                army.cards = Int(unit, "cards");
                army.ResetMaxStrength(false);
                army.hp = army.GetMaxStrength();
                area.Armies.Add(army);
                ArmyTemplates[army] = new XElement(unit);
            }
        }

        RefreshRelations();
    }

    // 编辑后重新建立对象之间的关联
    // 还需要更新commanderalive
    public void RefreshRelations()
    {
        foreach (var country in Countries)
        {
            country.areaIdList.Clear();
            country.commanderAlive = false;
        }

        foreach (var area in Areas)
        {
            area.Country?.areaIdList.Add(area.Id);
            foreach (var army in area.Armies)
            {
                army.country = area.Country;
                if (Enabled[area.Id] && army.country != null && army.HasCard(ARMY_CARD.COMMANDER))
                    army.country.commanderAlive = true;
            }
        }
    }

    // 把当前编辑数据转换成一份 XML 文档
    // 先复制原模板，保留其他内容和扩展字段，再用当前势力、地块和驻军数据替换对应列表
    internal XDocument Export(XDocument template)
    {
        var result = new XDocument(template);
        XElement List(string name)
        {
            var list = result.Root.Elements("list").FirstOrDefault(e => (string)e.Attribute("name") == name);
            if (list == null)
            {
                list = new XElement("list", new XAttribute("name", name));
                result.Root.Add(list);
            }

            return list;
        }

        BattleXmlWriter.ReplaceChildren(List("country"), "country", Countries
            .Select(c => BattleXmlWriter.Country(c, CountryTemplates.GetValueOrDefault(c))));
        BattleXmlWriter.ReplaceChildren(
            List("area"),
            "area",
            Areas
                .Where(a => a.Authored || a.Country != null || a.Armies.Count > 0 || a.Construction != NO_CONSTRUCTION || a.Installation != NO_INSTALLATION)
                .Select(a => BattleXmlWriter.Area(
                    a.Id,
                    a.Country,
                    a.Construction,
                    a.ConstructionLevel,
                    a.Installation,
                    a.Armies,
                    a.Template,
                    army => ArmyTemplates.GetValueOrDefault(army)
                ))
        );
        return result;
    }
}
