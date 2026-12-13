namespace WC2;

/// <summary>Combat rule defaults and XML parsing of the combat node (ArmyDefCombatRules.cpp).</summary>
public static partial class armydef_internal
{
    /// <summary>Default combat profile.</summary>
    public static void SetDefaultCombatProfile(ArmyCombatProfile profile)
    {
        profile.mode = COMBAT_ATTACK_DIRECT;
        profile.range.shape = COMBAT_RANGE_GRAPH;
        profile.range.minRange = 0;
        // graph ranges use 1000 for one step
        profile.range.maxRange = 1000;
        profile.range.maxInclusive = true;
        profile.range.radiusFromCountry = false;
        profile.engagementMode = COMBAT_ENGAGEMENT_CLOSE;
        profile.payloadArmyId = -1;
        profile.attackCost = 1;
    }

    public static void AddDamageRule(ArmyCombatRules rules, byte phaseMask,
        ArmyDamageTargetKind targetKind, string target, ushort rate)
    {
        if (rules == null || string.IsNullOrWhiteSpace(target)) return;
        if ((phaseMask & COMBAT_DAMAGE_ATTACK) != 0)
        {
            SetDamageRule(rules.attackDamageRates, targetKind, target, rate);
        }
        if ((phaseMask & COMBAT_DAMAGE_COUNTER) != 0)
        {
            SetDamageRule(rules.counterDamageRates, targetKind, target, rate);
        }
    }

    private static void SetDamageRule(ArmyCombatDamageRates rates,
        ArmyDamageTargetKind targetKind, string target, ushort rate)
    {
        switch (targetKind)
        {
            case ArmyDamageTargetKind.UNIT_TYPE:
                rates.unitTypes[target] = rate;
                break;
            case ArmyDamageTargetKind.ARMY_TYPE:
                rates.armyTypes[target] = rate;
                break;
            case ArmyDamageTargetKind.ARMY_ID:
                if (TryResolveArmyTypeReference(target, out int armyId))
                    rates.armyIds[armyId] = rate;
                break;
        }
    }

    /// <summary>Adds the original damage rules.</summary>
    private static void SetLegacyDamageRules(ArmyDef armyDef)
    {
        ushort legacyRate = EncodeDamageRate(1.3, false);
        // Old rule: armour deals bonus damage to everything, everything deals bonus damage to infantry.
        // Both conditions merge into one rate so a double hit is not 1.69.
        if (armyDef.unitType == "armor")
        {
            foreach (string targetUnitType in CObjectDef.Instance().unitTypes)
            {
                AddDamageRule(armyDef.combat,
                    COMBAT_DAMAGE_ATTACK | COMBAT_DAMAGE_COUNTER,
                    ArmyDamageTargetKind.UNIT_TYPE, targetUnitType, legacyRate);
            }
        }
        else
            AddDamageRule(armyDef.combat,
                COMBAT_DAMAGE_ATTACK | COMBAT_DAMAGE_COUNTER,
                ArmyDamageTargetKind.UNIT_TYPE, "infantry", legacyRate);
    }

    /// <summary>Writes the original compatible default combat rules.</summary>
    /// <param name="armyDef">unit definition</param>
    /// <param name="useLegacyDefaults">enable the original compatible rules</param>
    public static void SetLegacyCombatRules(ArmyDef armyDef, bool useLegacyDefaults)
    {
        SetDefaultCombatProfile(armyDef.combat.attack);
        armyDef.combat.counter = armyDef.combat.attack.Clone();
        armyDef.combat.hasExplicitAttack = false;
        armyDef.combat.hasExplicitCounter = false;
        armyDef.combat.traits = ARMY_COMBAT_TRAIT_NONE;
        armyDef.combat.constructionLevelDegrade = 0;
        armyDef.combat.constructionLevelDegradeChance = 0;
        armyDef.combat.movementRestoreAfterKill = 0;
        armyDef.combat.aiNoCounterBonus = 300;
        // the navy flag is independent; without an explicit value the old XML rule applies
        armyDef.hasExplicitNavy = false;
        armyDef.isNavy =
            useLegacyDefaults &&
            armyDef.armyType is "destroyer" or "cruiser" or "battleship" or "aircraftcarrier";
        armyDef.combat.attackDamageRates.Clear();
        armyDef.combat.counterDamageRates.Clear();
        armyDef.combat.receivedAttackDamageRates.Clear();
        armyDef.combat.receivedCounterDamageRates.Clear();

        if (!useLegacyDefaults) return;

        // these defaults only serve old XML files without a combat node
        if (armyDef.armyType == "rocket")
        {
            armyDef.combat.traits |= ARMY_COMBAT_TRAIT_CANNOT_OCCUPY;
            armyDef.combat.attack.mode = COMBAT_ATTACK_PROJECTILE;
            armyDef.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
            // as in armydef.xml: the rocket covers 1.5 to 2 steps of graph distance
            armyDef.combat.attack.range.minRange = 1500;
            armyDef.combat.attack.range.maxRange = 2000;
            armyDef.combat.counter = armyDef.combat.attack.Clone();
        }
        else if (armyDef.armyType == "aircraftcarrier")
        {
            armyDef.combat.attack.mode = COMBAT_ATTACK_AIRSTRIKE;
            armyDef.combat.attack.payloadArmyId = ResolveArmyTypeId("airstrike");
            armyDef.combat.attack.attackCost = 1;
            armyDef.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
            armyDef.combat.attack.range.shape = COMBAT_RANGE_CIRCLE;
            armyDef.combat.attack.range.minRange = 0;
            armyDef.combat.attack.range.maxRange = 0;
            armyDef.combat.attack.range.maxInclusive = false;
            armyDef.combat.attack.range.radiusFromCountry = true;
            // an air strike unit never counters with an air strike; the counter starts from the close defaults
            SetDefaultCombatProfile(armyDef.combat.counter);
        }
        else if (armyDef.armyType is "airstrike" or "bomber" or "airborne" or "nuclearbomb")
        {
            armyDef.combat.attack.mode = COMBAT_ATTACK_AIRSTRIKE;
            armyDef.combat.attack.payloadArmyId = armyDef.id;
            armyDef.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
            armyDef.combat.attack.range.shape = COMBAT_RANGE_CIRCLE;
            armyDef.combat.attack.range.minRange = 0;
            armyDef.combat.attack.range.maxRange = 0;
            armyDef.combat.attack.range.maxInclusive = false;
            armyDef.combat.attack.range.radiusFromCountry = true;
            SetDefaultCombatProfile(armyDef.combat.counter);
        }

        // Keep the legacy fallback in sync with the explicit others entries:
        // infantry, panzer, and tank use a short graph range (0..100).
        if (armyDef.armyType is "infantry" or "panzer" or "tank")
        {
            armyDef.combat.attack.range.maxRange = 100;
            armyDef.combat.counter.range.maxRange = 100;
        }

        // the original numeric traits; the actual combat still runs on the old logic
        if (armyDef.armyType == "artillery")
        {
            // the original artillery never enters the target area after a kill
            armyDef.combat.traits |= ARMY_COMBAT_TRAIT_CANNOT_OCCUPY;
        }
        if (armyDef.armyType == "battleship")
        {
            armyDef.combat.constructionLevelDegrade = 1;
            armyDef.combat.constructionLevelDegradeChance = 30;
        }
        // original rule: only tanks and heavy tanks keep their movement when attacking an
        // entrenchment; every other unit (artillery, rockets and ships included) loses it all
        if (armyDef.armyType is "tank" or "heavytank")
        {
            armyDef.combat.traits |= ARMY_COMBAT_TRAIT_CROSS_ENTRENCHMENT;
        }
        if (armyDef.armyType is "tank" or "heavytank")
        {
            // the original refunds the one movement point of the attack after a kill
            armyDef.combat.movementRestoreAfterKill = 1;
        }
        SetLegacyDamageRules(armyDef);
    }

    /// <summary>Parses a whole range node.</summary>
    public static void ParseCombatRange(TiXmlElement rangeElement, ArmyCombatRange range)
    {
        if (rangeElement == null) return;
        range.shape = ParseRangeShape(rangeElement.Attribute("shape"), range.shape);

        if (XmlValueParser.ParseUInt16Attribute(rangeElement, "min", out ushort minValue)) range.minRange = minValue;
        if (XmlValueParser.ParseUInt16Attribute(rangeElement, "max", out ushort maxValue)) range.maxRange = maxValue;
        if (XmlValueParser.ParseUInt16Attribute(rangeElement, "radius", out ushort radiusValue))
        {
            range.maxRange = radiusValue;
            range.shape = COMBAT_RANGE_CIRCLE;
            range.radiusFromCountry = false;
        }
        if (ParseBoolAttribute(rangeElement, "max-inclusive", out bool boolValue)) range.maxInclusive = boolValue;
        string radiusSource = rangeElement.Attribute("radius-source");
        if (radiusSource != null)
        {
            range.radiusFromCountry = radiusSource == "country";
        }
    }

    /// <summary>Parses a complete attack / counter profile.</summary>
    public static void ParseCombatProfile(TiXmlElement profileElement, ArmyCombatProfile profile)
    {
        if (profileElement == null) return;
        // mode accepts strings and numbers: 0 close, 1 projectile / harassment, 2 air strike
        profile.mode = ParseAttackMode(profileElement.Attribute("mode"), profile.mode);
        string payload = profileElement.Attribute("payload")?.ToLowerInvariant();
        if (payload != null)
        {
            if (!TryResolveArmyTypeReference(payload, out int payloadArmyId))
                throw new InvalidDataException($"armydef.xml: unknown air-strike payload '{payload}'");
            profile.payloadArmyId = payloadArmyId;
        }
        if (ParseActionCost(profileElement, "attack-cost", out int attackCost)) profile.attackCost = attackCost;
        profile.engagementMode = ParseEngagementMode(profileElement.Attribute("engagement"), profile.engagementMode);

        TiXmlElement rangeElement = profileElement.FirstChildElement("range");
        ParseCombatRange(rangeElement, profile.range);

        TiXmlElement engagementElement = profileElement.FirstChildElement("engagement");
        if (engagementElement != null)
        {
            string mode = engagementElement.Attribute("mode");
            profile.engagementMode = ParseEngagementMode(mode, profile.engagementMode);
        }
    }

    /// <summary>Parses the counter range (mainly for units that attack with air strikes).</summary>
    public static void ParseCombatCounterRange(TiXmlElement counterElement, ArmyCombatProfile profile)
    {
        if (counterElement == null || profile == null) return;
        // the counter has no type / mode, only its range is read
        ParseCombatRange(counterElement.FirstChildElement("range"), profile.range);
    }

    /// <summary>Forces the yellow arrow for circle ranges and graph ranges beyond one step.</summary>
    public static void NormalizeCombatProfile(ArmyCombatProfile profile)
    {
        if (profile == null || profile.mode != COMBAT_ATTACK_DIRECT) return;
        // a circle range is ranged by nature; a graph range above 1000 (one step) cannot use the close arrow.
        // type1 covers both rockets and harassment / infiltration.
        if (profile.range.shape == COMBAT_RANGE_CIRCLE || profile.range.maxRange > 1000)
        {
            profile.mode = COMBAT_ATTACK_PROJECTILE;
        }
    }

    /// <summary>Parses the damage children of a node.</summary>
    /// <param name="parent">parent node</param>
    /// <param name="inheritedPhase">phase used when the damage node has none</param>
    /// <param name="armyDef">unit definition</param>
    public static void ParseDamageElements(TiXmlElement parent, byte inheritedPhase, ArmyDef armyDef)
    {
        if (parent == null) return;
        for (TiXmlElement damageElement = parent.FirstChildElement("damage");
             damageElement != null;
             damageElement = damageElement.NextSiblingElement("damage"))
        {
            ParseDamageClassification(damageElement, "target", "damage", armyDef,
                out ArmyDamageTargetKind targetKind, out string target);
            byte phaseMask = ParseDamagePhaseMask(damageElement.Attribute("phase"), inheritedPhase);
            if (phaseMask == 0) continue;
            AddDamageRule(armyDef.combat, phaseMask, targetKind, target,
                ParseDamageRate(damageElement.Attribute("rate")));
        }
    }

    public static void ParseReceivedDamageElements(
        TiXmlElement parent, byte inheritedPhase, ArmyDef armyDef)
    {
        if (parent == null) return;
        for (TiXmlElement element = parent.FirstChildElement("received-damage");
             element != null; element = element.NextSiblingElement("received-damage"))
        {
            ParseDamageClassification(element, "source", "received-damage", armyDef,
                out ArmyDamageTargetKind sourceKind, out string source);
            byte phaseMask = ParseDamagePhaseMask(element.Attribute("phase"), inheritedPhase);
            if (phaseMask == 0) continue;
            AddReceivedDamageRule(armyDef.combat, phaseMask, sourceKind, source,
                ParseDamageRate(element.Attribute("rate")));
        }
    }

    private static void ParseDamageClassification(TiXmlElement element, string prefix,
        string nodeName, ArmyDef armyDef, out ArmyDamageTargetKind kind, out string value)
    {
        string unitType = element.Attribute($"{prefix}-unit-type");
        string armyType = element.Attribute($"{prefix}-army-type");
        string armyId = element.Attribute($"{prefix}-army-id");
        int count = (unitType != null ? 1 : 0) + (armyType != null ? 1 : 0) +
            (armyId != null ? 1 : 0);
        if (count != 1)
            throw new InvalidDataException(
                $"armydef.xml: {nodeName} in '{armyDef.name}' requires exactly one {prefix} classification");

        if (unitType != null)
        {
            kind = ArmyDamageTargetKind.UNIT_TYPE;
            value = unitType;
            if (!CObjectDef.Instance().unitTypes.Contains(value))
                throw new InvalidDataException(
                    $"armydef.xml: unknown {nodeName} {prefix} unit-type '{value}' in '{armyDef.name}'");
            return;
        }
        if (armyType != null)
        {
            kind = ArmyDamageTargetKind.ARMY_TYPE;
            value = armyType;
            if (!CObjectDef.Instance().armyTypeUnitTypes.ContainsKey(value))
                throw new InvalidDataException(
                    $"armydef.xml: unknown {nodeName} {prefix} army-type '{value}' in '{armyDef.name}'");
            return;
        }

        kind = ArmyDamageTargetKind.ARMY_ID;
        value = armyId;
        if (!TryResolveArmyTypeReference(value, out _))
            throw new InvalidDataException(
                $"armydef.xml: unknown {nodeName} {prefix} army-id '{value}' in '{armyDef.name}'");
    }

    public static void AddReceivedDamageRule(ArmyCombatRules rules, byte phaseMask,
        ArmyDamageTargetKind sourceKind, string source, ushort rate)
    {
        if (rules == null || string.IsNullOrWhiteSpace(source)) return;
        if ((phaseMask & COMBAT_DAMAGE_ATTACK) != 0)
            SetDamageRule(rules.receivedAttackDamageRates, sourceKind, source, rate);
        if ((phaseMask & COMBAT_DAMAGE_COUNTER) != 0)
            SetDamageRule(rules.receivedCounterDamageRates, sourceKind, source, rate);
    }

    /// <summary>Parses the global weapon / armor table.</summary>
    public static void ParseWeaponArmorRules(TiXmlElement parent, Dictionary<ushort, ushort> rules)
    {
        if (parent == null || rules == null) return;
        // the new format groups by weapon so the weapon type is not repeated per rule:
        // <weapon type="1"><armor type="2" rate="150%"/></weapon>
        for (TiXmlElement weaponElement = parent.FirstChildElement("weapon");
             weaponElement != null;
             weaponElement = weaponElement.NextSiblingElement("weapon"))
        {
            if (!XmlValueParser.ParseUInt8Attribute(weaponElement, "type", out byte weaponType) || weaponType == 0 || weaponType > 32)
                continue;
            for (TiXmlElement armorElement = weaponElement.FirstChildElement("armor");
                 armorElement != null;
                 armorElement = armorElement.NextSiblingElement("armor"))
            {
                if (!XmlValueParser.ParseUInt8Attribute(armorElement, "type", out byte armorType) || armorType == 0) continue;
                rules[MakeWeaponArmorRuleKey(weaponType, armorType)] = ParseDamageRate(armorElement.Attribute("rate"));
            }
        }
    }

    /// <summary>Parses and stores the combat rules of a unit.</summary>
    public static void ParseCombatRules(TiXmlElement combatElement, ArmyDef armyDef)
    {
        if (combatElement == null) return;
        TiXmlElement attackElement = combatElement.FirstChildElement("attack");
        ParseCombatProfile(attackElement, armyDef.combat.attack);
        NormalizeCombatProfile(armyDef.combat.attack);
        armyDef.combat.hasExplicitAttack = attackElement != null;

        TiXmlElement counterElement = combatElement.FirstChildElement("counter");
        if (counterElement != null)
        {
            string inherit = counterElement.Attribute("inherit");
            if (inherit != null && inherit == "attack")
            {
                armyDef.combat.counter = armyDef.combat.attack.Clone();
            }
            else if (armyDef.combat.attack.mode == COMBAT_ATTACK_AIRSTRIKE)
            {
                // an air strike attack without a declared counter mode counters in close combat
                SetDefaultCombatProfile(armyDef.combat.counter);
            }
            else
            {
                armyDef.combat.counter = armyDef.combat.attack.Clone();
            }
            ParseCombatCounterRange(counterElement, armyDef.combat.counter);
            armyDef.combat.hasExplicitCounter = true;
        }
        else if (armyDef.combat.attack.mode == COMBAT_ATTACK_AIRSTRIKE)
        {
            SetDefaultCombatProfile(armyDef.combat.counter);
            armyDef.combat.hasExplicitCounter = false;
        }
        else
        {
            armyDef.combat.counter = armyDef.combat.attack.Clone();
            armyDef.combat.hasExplicitCounter = false;
        }

        // damage nodes directly below combat as well as below attack / counter
        ParseDamageElements(combatElement, 0, armyDef);
        ParseDamageElements(attackElement, COMBAT_DAMAGE_ATTACK, armyDef);
        ParseDamageElements(counterElement, COMBAT_DAMAGE_COUNTER, armyDef);
        ParseReceivedDamageElements(combatElement, 0, armyDef);
        ParseReceivedDamageElements(attackElement, COMBAT_DAMAGE_ATTACK, armyDef);
        ParseReceivedDamageElements(counterElement, COMBAT_DAMAGE_COUNTER, armyDef);

        string traits = combatElement.Attribute("traits");
        if (HasToken(traits, "cross-entrenchment"))
        {
            armyDef.combat.traits |= ARMY_COMBAT_TRAIT_CROSS_ENTRENCHMENT;
        }
        if (HasToken(traits, "secondary-attack"))
        {
            armyDef.combat.traits |= ARMY_COMBAT_TRAIT_SECONDARY_ATTACK;
        }
        // receives the second counter of the fort guns
        if (HasToken(traits, "recv_fort_second_counter"))
        {
            armyDef.combat.traits |= ARMY_COMBAT_TRAIT_RECV_FORT_SECOND_COUNTER;
        }
        if (HasToken(traits, "cannot-occupy"))
        {
            armyDef.combat.traits |= ARMY_COMBAT_TRAIT_CANNOT_OCCUPY;
        }

        // can-occupy is the more readable form; unset keeps the legacy default.
        // The explicit attribute wins over a cannot-occupy trait.
        if (ParseBoolAttribute(combatElement, "can-occupy", out bool canOccupy))
        {
            if (canOccupy) armyDef.combat.traits &= ~ARMY_COMBAT_TRAIT_CANNOT_OCCUPY;
            else armyDef.combat.traits |= ARMY_COMBAT_TRAIT_CANNOT_OCCUPY;
        }

        if (combatElement.QueryIntAttribute("ai-no-counter-bonus", out int aiNoCounterBonus) == TIXML_SUCCESS)
        {
            armyDef.combat.aiNoCounterBonus = aiNoCounterBonus;
        }

        TiXmlElement resultElement = combatElement.FirstChildElement("result");
        if (resultElement != null)
        {
            int value;
            if (resultElement.QueryIntAttribute("construction-level-degrade", out value) == TIXML_SUCCESS ||
                // older provisional attribute names
                resultElement.QueryIntAttribute("construction-level-damage", out value) == TIXML_SUCCESS ||
                resultElement.QueryIntAttribute("construction-damage", out value) == TIXML_SUCCESS)
            {
                armyDef.combat.constructionLevelDegrade = value;
            }
            if (resultElement.QueryIntAttribute("construction-level-chance", out value) == TIXML_SUCCESS ||
                resultElement.QueryIntAttribute("construction-chance", out value) == TIXML_SUCCESS)
            {
                armyDef.combat.constructionLevelDegradeChance = value;
            }
            // movement restored after a kill
            if (resultElement.QueryIntAttribute("movement-restore-on-kill", out value) == TIXML_SUCCESS)
            {
                armyDef.combat.movementRestoreAfterKill = value;
            }
        }
    }
}

/// <summary>Combat rule queries from ArmyDef.h (ArmyDefCombatRules.cpp).</summary>
public static partial class ArmyDefFunctions
{
    public static bool TryGetAirstrikePayloadType(
        ArmyDef payload, out COMBAT_AIRSTRIKE_PAYLOAD payloadType)
    {
        payloadType = payload?.armyType switch
        {
            "airstrike" => COMBAT_AIRSTRIKE_PAYLOAD_AIRSTRIKE,
            "bomber" => COMBAT_AIRSTRIKE_PAYLOAD_BOMBER,
            "nuclearbomb" => COMBAT_AIRSTRIKE_PAYLOAD_NUCLEAR,
            _ => default,
        };
        return payload?.armyType is "airstrike" or "bomber" or "nuclearbomb";
    }

    /// <summary>Most specific matching rate: army-id, then army-type, then unit-type.</summary>
    public static float GetCombatDamageRate(ArmyCombatRules rules, ArmyDef target, byte phase)
    {
        ArmyCombatDamageRates rates = phase == COMBAT_DAMAGE_COUNTER
            ? rules.counterDamageRates : rules.attackDamageRates;
        return GetClassifiedDamageRate(rates, target);
    }

    /// <summary>Incoming rate selected by the source and whether this is attack or counter damage.</summary>
    public static float GetReceivedCombatDamageRate(
        ArmyCombatRules rules, ArmyDef source, byte phase)
    {
        ArmyCombatDamageRates rates = phase == COMBAT_DAMAGE_COUNTER
            ? rules.receivedCounterDamageRates : rules.receivedAttackDamageRates;
        return GetClassifiedDamageRate(rates, source);
    }

    private static float GetClassifiedDamageRate(ArmyCombatDamageRates rates, ArmyDef army)
    {
        if (army == null) return 1.0f;
        ushort code;
        if (!rates.armyIds.TryGetValue(army.id, out code) &&
            !rates.armyTypes.TryGetValue(army.armyType, out code) &&
            !rates.unitTypes.TryGetValue(army.unitType, out code))
            return 1.0f;
        if (code == DAMAGE_RATE_INFINITY) return float.PositiveInfinity;
        return code / 1000.0f;
    }

    /// <summary>Weapon / armor rate: the maximum over every weapon type of the mask.</summary>
    /// <param name="rules">rule table</param>
    /// <param name="weaponTypeMask">weapon types of the unit</param>
    /// <param name="armorType">armor type of the target</param>
    public static float GetWeaponArmorDamageRate(Dictionary<ushort, ushort> rules, uint weaponTypeMask, byte armorType)
    {
        if (weaponTypeMask == 0 || armorType == 0) return 1.0f;
        float bestRate = 0.0f;
        bool hasWeaponType = false;
        for (byte weaponType = 1; weaponType <= 32; ++weaponType)
        {
            uint bit = 1u << (weaponType - 1);
            if ((weaponTypeMask & bit) == 0) continue;
            hasWeaponType = true;
            if (!rules.TryGetValue(MakeWeaponArmorRuleKey(weaponType, armorType), out ushort code))
            {
                // an unconfigured weapon type keeps the default 1.0
                bestRate = Math.Max(bestRate, 1.0f);
                continue;
            }
            if (code == DAMAGE_RATE_INFINITY) return float.PositiveInfinity;
            bestRate = Math.Max(bestRate, code / 1000.0f);
        }
        return hasWeaponType ? bestRate : 1.0f;
    }

    /// <summary>Sets a damage rate (reserved for tech bonuses etc.).</summary>
    public static void SetCombatDamageRate(ArmyCombatRules rules, byte phase,
        ArmyDamageTargetKind targetKind, string target, double value, bool percentValue = false)
    {
        if (rules == null || string.IsNullOrWhiteSpace(target)) return;
        armydef_internal.AddDamageRule(rules, phase, targetKind, target,
            armydef_internal.EncodeDamageRate(value, percentValue));
    }

    public static void SetReceivedCombatDamageRate(ArmyCombatRules rules, byte phase,
        ArmyDamageTargetKind sourceKind, string source, double value, bool percentValue = false)
    {
        if (rules == null || string.IsNullOrWhiteSpace(source)) return;
        armydef_internal.AddReceivedDamageRule(rules, phase, sourceKind, source,
            armydef_internal.EncodeDamageRate(value, percentValue));
    }

    /// <summary>Clears a damage rate (reserved for tech bonuses etc.).</summary>
    public static void ClearCombatDamageRate(ArmyCombatRules rules, byte phase,
        ArmyDamageTargetKind targetKind, string target)
    {
        if (rules == null || string.IsNullOrWhiteSpace(target)) return;
        ArmyCombatDamageRates rates = phase == COMBAT_DAMAGE_COUNTER
            ? rules.counterDamageRates : rules.attackDamageRates;
        switch (targetKind)
        {
            case ArmyDamageTargetKind.UNIT_TYPE:
                rates.unitTypes.Remove(target);
                break;
            case ArmyDamageTargetKind.ARMY_TYPE:
                rates.armyTypes.Remove(target);
                break;
            case ArmyDamageTargetKind.ARMY_ID:
                if (armydef_internal.TryResolveArmyTypeReference(target, out int armyId))
                    rates.armyIds.Remove(armyId);
                break;
        }
    }

    public static void ClearReceivedCombatDamageRate(ArmyCombatRules rules, byte phase,
        ArmyDamageTargetKind sourceKind, string source)
    {
        if (rules == null || string.IsNullOrWhiteSpace(source)) return;
        ArmyCombatDamageRates rates = phase == COMBAT_DAMAGE_COUNTER
            ? rules.receivedCounterDamageRates : rules.receivedAttackDamageRates;
        switch (sourceKind)
        {
            case ArmyDamageTargetKind.UNIT_TYPE:
                rates.unitTypes.Remove(source);
                break;
            case ArmyDamageTargetKind.ARMY_TYPE:
                rates.armyTypes.Remove(source);
                break;
            case ArmyDamageTargetKind.ARMY_ID:
                if (armydef_internal.TryResolveArmyTypeReference(source, out int armyId))
                    rates.armyIds.Remove(armyId);
                break;
        }
    }
}
