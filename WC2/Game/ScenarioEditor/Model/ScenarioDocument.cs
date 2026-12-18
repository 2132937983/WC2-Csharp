using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace WC2.ScenarioEditor;

/// <summary>Editable runtime objects; XML projections are only used at import/export boundaries.</summary>
public sealed class ScenarioDocument
{
    private XDocument template, projection;
    public ScenarioRuntime Runtime
    {
        get; private set;
    }
    public XDocument Xml => projection ??= Runtime.Export(template);

    public XDocument ExportXml() => Runtime.Export(template);
    public bool[] Enabled => Runtime.Enabled;
    public bool Dirty
    {
        get; private set;
    }
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public string SourcePath
    {
        get;
    }
    public string MapDefinition => (string)template.Root.Attribute("map-definition") ?? "";
    public int MapId => (int?)template.Root.Attribute("map") ?? 1;
    public bool WrapX => (string)template.Root.Attribute("map-wrap-x") == "true";
    public MAP_RENDER_MODE RenderMode => BattleScenario.ParseMapRenderMode((string)template.Root.Attribute("map-render-mode"), SourcePath);

    private readonly Stack<(string Xml, bool[] Enabled)> undo = new(), redo = new();
    private (string Xml, bool[] Enabled)? editGroup;
    private ScenarioDocument(XDocument xml, string path, int count)
    {
        template = new(xml);
        projection = new(xml);
        SourcePath = path;
        Runtime = new(xml, count);
    }

    public XElement List(string name) => Xml.Root.Elements("list").FirstOrDefault(e => (string)e.Attribute("name") == name);
    public IEnumerable<XElement> Countries => List("country")?.Elements("country") ?? [];
    public IEnumerable<XElement> Areas => List("area")?.Elements("area") ?? [];

    public XElement Country(string id) => Countries.FirstOrDefault(e => (string)e.Attribute("id") == id);
    public XElement Area(int id) => Areas.FirstOrDefault(e => (int?)e.Attribute("id") == id);
    public static ScenarioDocument New(string definition, int count, int mapId = 1, MAP_RENDER_MODE mode = MAP_RENDER_MODE.LAYERED) => new(
        new XDocument(new XElement(
            "battle",
            new XAttribute("map", mapId),
            new XAttribute("map-render-mode", mode == MAP_RENDER_MODE.LEGACY ? "legacy" : "layered"),
            new XAttribute("map-definition", definition),
            new XAttribute("map-wrap-x", "false"),
            new XElement("list", new XAttribute("name", "country")),
            new XElement("list", new XAttribute("name", "area"))
        )),
        GetPath("conquest_11.xml"),
        count
    );
    public static XDocument Read(string path)
    {
        using var reader = System.Xml.XmlReader.Create(GetPath(path), new()
        {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit
        });
        return XDocument.Load(reader);
    }

    public static ScenarioDocument Load(string path, int count)
    {
        var xml = Read(path);
        if (xml.Root?.Name != "battle")
            throw new InvalidDataException("请选择关卡 battle XML");
        foreach (string name in new[]
        {
            "country",
            "area"
        }

        )
            if (!xml.Root.Elements("list").Any(e => (string)e.Attribute("name") == name))
                xml.Root.Add(new XElement("list", new XAttribute("name", name)));
        var ids = xml.Root.Elements("list")
            .Where(e => (string)e.Attribute("name") == "country").Elements("country")
            .Select(e => (string)e.Attribute("id"))
            .ToArray();
        if (ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct().Count() != ids.Length)
            throw new InvalidDataException("势力 ID 缺失或重复");
        var areas = xml.Root.Elements("list").Where(e => (string)e.Attribute("name") == "area").Elements("area").ToArray();
        if (areas.Any(e => (int?)e.Attribute("id") is not int id || id < 0 || id >= count) || areas
            .Select(e => (int)e.Attribute("id")).Distinct().Count() != areas.Length)
            throw new InvalidDataException("关卡地块 ID 与地图不匹配");
        if (areas.Any(e => !string.IsNullOrEmpty((string)e.Attribute("country")) && !ids.Contains((string)e.Attribute("country"))
            || string.IsNullOrEmpty((string)e.Attribute("country")) && e.Elements("army").Any()))
            throw new InvalidDataException("地块归属或驻军引用无效");
        var result = new ScenarioDocument(xml, GetPath(path), count);
        string switches = (string)xml.Root.Attribute("areasenable");
        if (!string.IsNullOrWhiteSpace(switches))
            result.ReadSwitches(result.Resolve(switches));
        return result;
    }

    public string Resolve(string value)
    {
        if (value.StartsWith("user://") || value.StartsWith("asset://") || Path.IsPathRooted(value))
            return GetPath(value);
        string local = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath)!, value));
        return File.Exists(local) ? local : GetPath(value);
    }

    /// <summary>Import scenario state by area ID onto the selected map. The input
    /// XML's legacy map number does not replace the editor's explicit map assets.</summary>
    public static ScenarioDocument LoadOnCurrentMap(string path, ScenarioDocument current)
    {
        ArgumentNullException.ThrowIfNull(current);
        // Validate every authored ID and the exact switch count before changing
        // the current document or scene. Matching numbers still require the
        // provider to use the same area-ID layout; no geometry remapping occurs.
        var result = Load(path, current.Enabled.Length);
        if (string.IsNullOrWhiteSpace((string)result.template.Root.Attribute("areasenable")))
            result.InheritSwitches(current.Enabled);
        var root = result.template.Root;
        root.SetAttributeValue("map", current.MapId);
        root.SetAttributeValue("map-render-mode", current.RenderMode == MAP_RENDER_MODE.LEGACY ? "legacy" : "layered");
        root.SetAttributeValue("map-definition", string.IsNullOrWhiteSpace(current.MapDefinition)
            ? "" : current.Resolve(current.MapDefinition));
        root.SetAttributeValue("map-wrap-x", current.WrapX ? "true" : "false");
        result.projection = null;
        result.Dirty = true;
        return result;
    }

    public void ReadSwitches(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (reader.ReadInt32() != Enabled.Length || reader.BaseStream.Length != 4 + Enabled.Length)
            throw new InvalidDataException("地块开关数量与地图不匹配");
        for (int i = 0; i < Enabled.Length; i++)
            Enabled[i] = reader.ReadByte() != 0;
    }

    public void InheritSwitches(IEnumerable<bool> values)
    {
        var flags = values.ToArray();
        if (flags.Length != Enabled.Length)
            throw new InvalidDataException("地块开关数量与地图不匹配");
        Array.Copy(flags, Enabled, flags.Length);
    }

    private (string Xml, bool[] Enabled) Snapshot() => (Xml.ToString(), (bool[])Enabled.Clone());
    private void Import((string Xml, bool[] Enabled) snapshot)
    {
        var xml = XDocument.Parse(snapshot.Xml, LoadOptions.PreserveWhitespace);
        template = new(xml);
        projection = new(xml);
        Runtime = new(xml, snapshot.Enabled.Length, snapshot.Enabled);
    }

    private void Commit((string Xml, bool[] Enabled) before)
    {
        if (before.Xml == Xml.ToString() && before.Enabled.SequenceEqual(Enabled))
            return;
        undo.Push(before);
        if (undo.Count > 32)
        {
            var keep = undo.Take(32).Reverse().ToArray();
            undo.Clear();
            foreach (var item in keep)
                undo.Push(item);
        }

        redo.Clear();
        Dirty = true;
    }

    public void EditRuntime(Action action)
    {
        if (editGroup.HasValue)
        {
            action();
            projection = null;
            return;
        }

        var before = Snapshot();
        try
        {
            action();
            Runtime.RefreshRelations();
            projection = null;
            Commit(before);
        }
        catch
        {
            Import(before);
            throw;
        }
    }

    /// <summary>Compatibility import for unknown XML extensions; live editing uses EditRuntime.</summary>
    public void Edit(Action action)
    {
        var before = Snapshot();
        try
        {
            action();
            var xml = new XDocument(Xml);
            var mask = (bool[])Enabled.Clone();
            template = new(xml);
            Runtime = new(xml, mask.Length, mask);
            projection = xml;
            if (!editGroup.HasValue)
                Commit(before);
        }
        catch
        {
            Import(before);
            throw;
        }
    }

    public void BeginEditGroup()
    {
        editGroup ??= Snapshot();
    }

    public void EndEditGroup(bool cancel = false)
    {
        if (editGroup is not { } before)
            return;
        editGroup = null;
        if (cancel)
        {
            Import(before);
            return;
        }

        Runtime.RefreshRelations();
        Commit(before);
    }

    private ScenarioArea RequireArea(int id) => Runtime.Area(id) ?? throw new InvalidDataException("请选择地块");
    public void SetEnabled(int id, bool enabled)
    {
        RequireArea(id);
        if (Enabled[id] != enabled)
            EditRuntime(() => Enabled[id] = enabled);
    }

    public void AddCountry(string id, string alliance, string flagName = null)
    {
        id = id.Trim();
        if (!Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,20}$") || Runtime.Country(id) != null)
            throw new InvalidDataException("势力 ID 必须唯一，使用 1–20 个字母、数字、横线或下划线");
        if (!Regex.IsMatch(alliance, "^[a-z]$"))
            throw new InvalidDataException("阵营使用 a - z");
        EditRuntime(() => Runtime.Countries.Add(new CCountry
        {
            id = id,
            name = string.IsNullOrWhiteSpace(flagName) ? id : flagName,
            alliance = alliance[0] - 'a' + 1,
            ai = true,
            defeatType = LAND,
            tech = 1,
            money = 300,
            industry = 100,
            taxRate = 1,
            r = 100,
            g = 150,
            b = 200,
            a = 100
        }));
    }

    public void SetCountryData(string id, int tech, int money, int industry, float tax, byte r, byte g, byte b, byte a, bool ai)
    {
        var country = Runtime.Country(id);
        if (country == null || tech < 0 || money < 0 || industry < 0 || !float.IsFinite(tax) || tax < 0)
            throw new InvalidDataException("势力初始数据无效");
        EditRuntime(() =>
        {
            country.tech = tech;
            country.money = money;
            country.industry = industry;
            country.taxRate = tax;
            country.r = r;
            country.g = g;
            country.b = b;
            country.a = a;
            country.ai = ai;
        });
    }

    // 把势力编辑表单里的设置应用到编辑器数据中，既支持新增，也支持修改。
    public void PutFaction(string originalId, FactionSettings settings, FactionCatalog catalog, string insertAfter = null)
    {
        settings.Validate(catalog);
        var country = originalId == null ? null : Runtime.Country(originalId);
        if (originalId != null && country == null)
            throw new InvalidDataException("待编辑的势力不存在");
        if (settings.Id != originalId && Runtime.Country(settings.Id) != null)
            throw new InvalidDataException("势力 ID 已存在");
        EditRuntime(() =>
        {
            if (country == null)
            {
                country = new CCountry();
                int after = Runtime.Countries.FindIndex(c => c.id == insertAfter);
                Runtime.Countries.Insert(after < 0 ? Runtime.Countries.Count : after + 1, country);
            }

            country.id = settings.Id;
            country.name = settings.Name;
            country.commanderDef = CObjectDef.Instance().GetCommanderDef(settings.Commander);
            if (country.commanderDef == null && settings.Commander != "")
                country.commanderDef = new CommanderDef
                {
                    name = settings.Commander
                };
            country.ai = settings.AI;
            country.defeatType = (DEFEAT_TYPE)BattleScenario.ParseDefeat(settings.Defeated);
            country.taxRate = settings.TaxFactor;
            country.money = settings.Money;
            country.industry = settings.Industry;
            country.tech = settings.TechLevel;
            country.alliance = settings.Alliance - 'a' + 1;
            country.r = settings.Color.R;
            country.g = settings.Color.G;
            country.b = settings.Color.B;
            country.a = settings.Color.A;
            if (originalId != null && originalId != settings.Id)
                foreach (var element in new[]
                {
                    template.Root
                }
                    .Concat(Runtime.CountryTemplates.Values)
                    .Concat(Runtime.ArmyTemplates.Values)
                    .Concat(Runtime.Areas
                    .Where(a => a.Template != null)
                    .Select(a => a.Template)))
                    foreach (var reference in element.DescendantsAndSelf().Attributes("country").Where(a => a.Value == originalId))
                        reference.Value = settings.Id;
        });
    }

    public void DeleteFaction(string id)
    {
        var country = Runtime.Country(id) ?? throw new InvalidDataException("待删除的势力不存在");
        EditRuntime(() =>
        {
            foreach (var area in Runtime.Areas.Where(a => ReferenceEquals(a.Country, country)))
            {
                foreach (var army in area.Armies)
                    Runtime.ArmyTemplates.Remove(army);
                area.Armies.Clear();
                area.Country = null;
                area.Authored = true;
            }
            Runtime.Countries.Remove(country);
            Runtime.CountryTemplates.Remove(country);
            foreach (var element in new[] { template.Root }.Concat(Runtime.CountryTemplates.Values)
                .Concat(Runtime.ArmyTemplates.Values).Concat(Runtime.Areas.Where(a => a.Template != null).Select(a => a.Template)))
                element.DescendantsAndSelf().Attributes("country").Where(a => a.Value == id).Remove();
        });
    }

    // 势力重排序
    public void ReorderFactions(IEnumerable<string> prefix)
    {
        var selected = prefix.Distinct().ToArray();
        if (selected.Any(id => Runtime.Country(id) == null))
            throw new InvalidDataException("名单包含不存在的势力");
        var ordered = selected.Select(id => Runtime.Country(id)).Concat(Runtime.Countries.Where(c => !selected.Contains(c.id))).ToArray();
        EditRuntime(() =>
        {
            Runtime.Countries.Clear();
            Runtime.Countries.AddRange(ordered);
        });
    }

    // 移动势力
    public void MoveFaction(string id, int direction)
    {
        if (direction is not (-1 or 1))
            throw new ArgumentOutOfRangeException(nameof(direction));
        var country = Runtime.Country(id) ?? throw new InvalidDataException("请选择势力");
        int index = Runtime.Countries.IndexOf(country), target = index + direction;
        if (target < 0 || target >= Runtime.Countries.Count)
            return;
        EditRuntime(() => (Runtime.Countries[index], Runtime.Countries[target]) = (Runtime.Countries[target], Runtime.Countries[index]));
    }

    // 复制势力，这样就不用修改阵营/name等相同属性了
    public string ForkFaction(string id)
    {
        var source = Runtime.Country(id) ?? throw new InvalidDataException("请选择势力");
        string prefix = id.Length > 15 ? id[..15] : id;
        int suffix = 1;
        string next;
        do
        {
            next = prefix + "_" + suffix++;
        }
        while (Runtime.Country(next) != null);
        var node = BattleXmlWriter.Country(source, Runtime.CountryTemplates.GetValueOrDefault(source));
        node.SetAttributeValue("id", next);
        var copy = new ScenarioRuntime(new XDocument(new XElement("battle", new XElement("list", new XAttribute("name", "country"), node))), 0).Countries.Single();
        EditRuntime(() =>
        {
            Runtime.Countries.Insert(Runtime.Countries.IndexOf(source) + 1, copy);
            Runtime.CountryTemplates[copy] = new XElement(node);
        });
        return next;
    }

    public sealed record GarrisonCopy(string Owner, int SourceArea, XElement[] Units);
    // 尝试复制驻军
    public GarrisonCopy CopyGarrison(int id)
    {
        var area = RequireArea(id);
        if (area.Armies.Count == 0)
            throw new InvalidDataException("这个地块没有驻军");
        return new(area.Country.id, id, area.Armies.Select(a => BattleXmlWriter.Army(a, Runtime.ArmyTemplates.GetValueOrDefault(a))).ToArray());
    }

    // 粘贴驻军
    public void PasteGarrison(int id, GarrisonCopy copy)
    {
        var area = RequireArea(id);
        if (copy == null)
            throw new InvalidDataException("请先复制驻军");
        if (!Enabled[id])
            throw new InvalidDataException("请先启用这个地块");
        if (id == copy.SourceArea)
            throw new InvalidDataException("请选择其他目标地块");
        if (area.Armies.Count + copy.Units.Length > AREA_RENDER_ARMY_LIMIT)
            throw new InvalidDataException("目标空余槽位不足，未覆盖原驻军");
        var owner = area.Country ?? Runtime.Country(copy.Owner) ?? throw new InvalidDataException("源势力已不存在，请重新复制");
        var units = copy.Units.Select(e =>
        {
            var definition = CObjectDef.Instance().armyDefsById.Values.FirstOrDefault(a => a.name == (string)e.Attribute("type")) ?? throw new InvalidDataException("兵种定义已不存在");
            var army = new CArmy();
            army.Init(definition, owner);
            army.level = (int?)e.Attribute("level") ?? 0;
            army.cards = (int?)e.Attribute("cards") ?? 0;
            army.ResetMaxStrength(false);
            army.hp = army.GetMaxStrength();
            return (Army: army, Template: new XElement(e));
        }).ToArray();
        EditRuntime(() =>
        {
            area.Country = owner;
            area.Authored = true;
            foreach (var unit in units)
            {
                area.Armies.Add(unit.Army);
                Runtime.ArmyTemplates[unit.Army] = unit.Template;
            }
        });
    }

    // 占领地块，设置主人
    public void SetOwner(int id, string owner)
    {
        var area = RequireArea(id);
        var country = Runtime.Country(owner) ?? throw new InvalidDataException("请先选择势力");
        EditRuntime(() =>
        {
            area.Country = country;
            area.Authored = true;
            foreach (var army in area.Armies)
                army.country = country;
        });
    }

    // 只能在enable的地块添加单位
    public void AddArmy(int id, string owner, string type, int level = 0, int cards = 0)
    {
        var area = RequireArea(id);
        if (!Enabled[id])
            throw new InvalidDataException("请先启用这个地块");
        var country = Runtime.Country(owner) ?? throw new InvalidDataException("请先选择势力");
        if (level < 0 || level > MAX_ARMY_LEVEL)
            throw new InvalidDataException("单位等级范围为 0 - 4");
        var definition = CObjectDef.Instance().armyDefsById.Values.FirstOrDefault(a => a.name == type) ?? throw new InvalidDataException("兵种不存在");
        if (area.Country != null && area.Country != country)
            throw new InvalidDataException("该地块属于其他势力；请先占领");
        if (area.Armies.Count >= AREA_RENDER_ARMY_LIMIT)
            throw new InvalidDataException($"每地块最多 {AREA_RENDER_ARMY_LIMIT} 个单位");
        EditRuntime(() =>
        {
            var army = new CArmy();
            army.Init(definition, country);
            army.level = level;
            army.cards = cards;
            army.ResetMaxStrength(false);
            army.hp = army.GetMaxStrength();
            area.Country = country;
            area.Authored = true;
            area.Armies.Add(army);
        });
    }

    public CArmy GetArmy(int id, int index) => RequireArea(id).Armies.ElementAtOrDefault(index) ?? throw new InvalidDataException("请选择驻军");
    public void RemoveArmy(int id, int index)
    {
        var army = GetArmy(id, index);
        EditRuntime(() => Runtime.Areas[id].Armies.Remove(army));
    }

    public void MoveArmy(int id, int index, int delta)
    {
        var army = GetArmy(id, index);
        var units = Runtime.Areas[id].Armies;
        int target = index + delta;
        if (target < 0 || target >= units.Count)
            return;
        EditRuntime(() =>
        {
            units.RemoveAt(index);
            units.Insert(target, army);
        });
    }

    public void MoveArmyToFront(int id, int index)
    {
        var army = GetArmy(id, index);
        if (index == 0)
            return;
        EditRuntime(() =>
        {
            var units = Runtime.Areas[id].Armies;
            units.RemoveAt(index);
            units.Insert(0, army);
        });
    }

    public void TransferArmy(int source, int slot, int destination)
    {
        var from = RequireArea(source);
        var to = RequireArea(destination);
        var army = GetArmy(source, slot);
        if (source == destination)
            return;
        if (!Enabled[source] || !Enabled[destination])
            throw new InvalidDataException("单位只能在启用地块之间移动");
        if (to.Armies.Count >= AREA_RENDER_ARMY_LIMIT)
            throw new InvalidDataException("目标地块已满员");
        if (to.Country != from.Country && to.Armies.Count > 0)
            throw new InvalidDataException("目标有其他势力驻军，请先处理驻军");
        EditRuntime(() =>
        {
            from.Armies.RemoveAt(slot);
            to.Country = from.Country;
            to.Authored = true;
            to.Armies.Add(army);
            army.country = to.Country;
        });
    }

    public bool Undo() => Restore(undo, redo);
    public bool Redo() => Restore(redo, undo);
    private bool Restore(Stack<(string Xml, bool[] Enabled)> source, Stack<(string Xml, bool[] Enabled)> target)
    {
        if (source.Count == 0)
            return false;
        target.Push(Snapshot());
        Import(source.Pop());
        Dirty = true;
        return true;
    }

    public void UseMapDefinition(string definition) => EditRuntime(() =>
    {
        template.Root.SetAttributeValue("map-definition", definition);
        template.Root.SetAttributeValue("map-render-mode", "layered");
        template.Root.SetAttributeValue("map-wrap-x", "false");
    });
    public string Save(string name)
    {
        ValidateSaveName(name);
        string xmlPath = GetDocumentPath(name + ".xml"), maskPath = GetDocumentPath(name + ".bin");
        var output = ExportXml();
        output.Root.SetAttributeValue("areasenable", "user://" + name + ".bin");
        if (!string.IsNullOrWhiteSpace(MapDefinition))
        {
            string resolved = Resolve(MapDefinition), assets = Path.GetFullPath(AssetsRoot) + Path.DirectorySeparatorChar, docs = Path.GetFullPath(DocumentFilePath) + Path.DirectorySeparatorChar;
            output.Root.SetAttributeValue(
                "map-definition",
                resolved.StartsWith(assets, StringComparison.OrdinalIgnoreCase)
                    ? Path.GetRelativePath(AssetsRoot, resolved).Replace('\\', '/')
                    : resolved.StartsWith(docs, StringComparison.OrdinalIgnoreCase)
                    ? "user://" + Path.GetRelativePath(DocumentFilePath, resolved).Replace('\\', '/')
                    : resolved
            );
        }

        AreaEnableFile.Write(maskPath + ".tmp", Enabled);
        output.Save(xmlPath + ".tmp");
        File.Move(maskPath + ".tmp", maskPath, true);
        File.Move(xmlPath + ".tmp", xmlPath, true);
        Dirty = false;
        return xmlPath;
    }

    public static void ValidateSaveName(string name)
    {
        if (name == null || !Regex.IsMatch(name, "^[A-Za-z0-9_-]{1,20}$"))
            throw new InvalidDataException("文件名使用 1-20 个字母、数字、横线或下划线（不含扩展名）");
    }

    public static IEnumerable<ArmyDef> SearchUnits(string unitType, string armyType, string prefix) => CObjectDef.Instance().armyDefsById.Values
        .Where(a => (string.IsNullOrEmpty(unitType) || a.unitType == unitType) && (string.IsNullOrEmpty(armyType) || a.armyType == armyType)
            && (string.IsNullOrWhiteSpace(prefix) || a.name.StartsWith(prefix.Trim(), StringComparison.OrdinalIgnoreCase)))
        .OrderBy(a => a.name, StringComparer.OrdinalIgnoreCase);
}
