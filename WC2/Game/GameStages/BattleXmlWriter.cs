using System.Globalization;
using System.Xml.Linq;

namespace WC2;

/// <summary>Shared layout serialization. Accepts runtime objects without running a battle or editor.</summary>
public static class BattleXmlWriter
{
    public static XElement Country(CCountry country,XElement template=null)
    {
        var xml=template==null?new XElement("country"):new XElement(template);
        xml.SetAttributeValue("id",country.id);xml.SetAttributeValue("name",country.name);
        xml.SetAttributeValue("commander",country.GetCommanderName()??"");
        xml.SetAttributeValue("ai",country.ai?1:0);
        xml.SetAttributeValue("defeated",country.defeatType switch{DEFEAT_TYPE.ARMY=>"army",DEFEAT_TYPE.CORE=>"core",_=>"land"});
        xml.SetAttributeValue("taxfactor",country.taxRate.ToString("0.000000",CultureInfo.InvariantCulture));
        xml.SetAttributeValue("money",country.money);xml.SetAttributeValue("industry",country.industry);xml.SetAttributeValue("techlevel",country.tech);
        xml.SetAttributeValue("alliance",country.alliance is >=1 and <=26?((char)('a'+country.alliance-1)).ToString():"n");
        xml.SetAttributeValue("r",country.r);xml.SetAttributeValue("g",country.g);xml.SetAttributeValue("b",country.b);xml.SetAttributeValue("a",country.a);
        AI.AiPersistence.WriteXml(xml, country.Ai);
        xml.SetAttributeValue("spectator", country.IsSpectator ? "1" : null);
        return xml;
    }
    public static XElement Army(CArmy army,XElement template=null)
    {
        var xml=template==null?new XElement("army"):new XElement(template);
        string name=army.basicAbilities?.name;
        if(string.IsNullOrEmpty(name))throw new InvalidDataException("Cannot export an army without a definition name");
        xml.SetAttributeValue("type",name);xml.SetAttributeValue("level",army.level);xml.SetAttributeValue("cards",army.cards);
        return xml;
    }
    public static XElement Area(int id,CCountry owner,CONSTRUCTION_TYPE construction,int level,INSTALLATION_TYPE installation,
        IEnumerable<CArmy> armies,XElement template=null,Func<CArmy,XElement> armyTemplate=null)
    {
        var xml=template==null?new XElement("area"):new XElement(template);
        xml.SetAttributeValue("id",id);xml.SetAttributeValue("country",owner?.id??"");
        xml.SetAttributeValue("construction",construction switch{CONSTRUCTION_TYPE.CITY=>"city",CONSTRUCTION_TYPE.INDUSTRY=>"industry",CONSTRUCTION_TYPE.AIRPORT=>"airport",_=>"none"});
        xml.SetAttributeValue("level",level);
        xml.SetAttributeValue("installation",installation switch{INSTALLATION_TYPE.FORT=>"fort",INSTALLATION_TYPE.ENTRENCHMENT=>"entrenchment",INSTALLATION_TYPE.ANTIAIRCRAFT=>"antiaircraft",INSTALLATION_TYPE.RADAR=>"radar",_=>"none"});
        ReplaceChildren(xml,"army",armies.Select(a=>Army(a,armyTemplate?.Invoke(a))));
        return xml;
    }
    public static void ReplaceChildren(XElement parent,string name,IEnumerable<XElement> replacements)
    {
        var old=parent.Elements(name).ToArray();var items=replacements.ToArray();
        for(int i=0;i<old.Length;i++){if(i<items.Length)old[i].ReplaceWith(items[i]);else old[i].Remove();}
        for(int i=old.Length;i<items.Length;i++)parent.Add(items[i]);
    }
}

/// <summary>The original areasEnable BIN: little-endian int32 count, then one 0/1 byte per area.</summary>
public static class AreaEnableFile
{
    public static void Write(string path,IReadOnlyList<bool> enabled)
    {
        ArgumentNullException.ThrowIfNull(enabled);
        path=Path.GetFullPath(path);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var writer=new BinaryWriter(File.Create(temporary))){writer.Write(enabled.Count);foreach(bool on in enabled)writer.Write((byte)(on?1:0));}
            File.Move(temporary,path,true);
        }finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
}
