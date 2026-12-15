namespace WC2;

public enum CardEffectOperation
{
    SET,
    ADJUST,
    CLEAR,
}

public enum AreaStructureSlot
{
    CONSTRUCTION,
    INSTALLATION,
}

public enum ConstructionInitialLevel
{
    AREA_DEFAULT,
}

public enum UnitBuffKind
{
    ASSAULT,
    DEFENCE,
    CARRIER,
    COMMANDER,
}

public enum BuffArmyTarget
{
    SELECTED,
    FRONT,
    ALL,
}

public abstract class CardEffectDef
{
    public string type = "";
    public readonly List<CardConditionDef> conditions = new();
    public virtual ActionRandomness Randomness => ActionRandomness.Unknown;
}

public abstract class CardConditionDef
{
    public string type = "";
}

public enum CardConditionGroupMode
{
    ALL,
    ANY,
    NOT,
}

public sealed class CardConditionGroupDef : CardConditionDef
{
    public CardConditionGroupMode mode;
    public readonly List<CardConditionDef> children = new();
}

public enum TargetAreaArmyMode
{
    FRONT,
    ANY,
    ALL,
}

public sealed class TargetAreaArmyConditionDef : CardConditionDef
{
    public TargetAreaArmyMode mode;
    public readonly List<CardConditionDef> children = new();
}

public enum NumericConditionOperator
{
    LESS_THAN,
    LESS_THAN_OR_EQUAL,
    EQUAL,
    GREATER_THAN_OR_EQUAL,
    GREATER_THAN,
}

public sealed class TargetArmyNavyConditionDef : CardConditionDef
{
    public bool expected;
}

public sealed class TargetArmyBuffConditionDef : CardConditionDef
{
    public UnitBuffKind buff;
    public bool mustHave;
}

public sealed class TargetArmyLevelConditionDef : CardConditionDef
{
    public NumericConditionOperator operation;
    public int value;
    public bool valueIsMaximum;
}

public sealed class TargetArmyIdConditionDef : CardConditionDef
{
    public int armyId;
    public bool mustEqual;
}

public sealed class TargetArmyUnitTypeConditionDef : CardConditionDef
{
    public string unitType = "";
    public bool mustEqual;
}

public sealed class TargetArmyArmyTypeConditionDef : CardConditionDef
{
    public string armyType = "";
    public bool mustEqual;
}

public enum AreaLevelKind { CITY, INDUSTRY, AIRPORT, PORT }

public sealed class TargetAreaLevelConditionDef : CardConditionDef
{
    public AreaLevelKind kind;
    public NumericConditionOperator operation;
    public int value;
}

public sealed class TargetArmyHealthConditionDef : CardConditionDef
{
    public NumericConditionOperator operation;
    public short value;
    public bool valueIsPercent;
    public bool valueIsMaximum;
}

public sealed class SourceCountryBuffCountConditionDef : CardConditionDef
{
    public UnitBuffKind buff;
    public int lessThan;
}

public sealed class AreaStructureEffectDef : CardEffectDef
{
    public override ActionRandomness Randomness => ActionRandomness.None;
    public AreaStructureSlot slot;
    public CONSTRUCTION_TYPE structure;
    public INSTALLATION_TYPE installation;
    public CardEffectOperation operation;
    public int levelDelta;
    public bool toMaximum;
    public ConstructionInitialLevel initialLevel = ConstructionInitialLevel.AREA_DEFAULT;
}

public abstract class BuffArmyEffectDef : CardEffectDef
{
    public BuffArmyTarget target;
}

public sealed class UnitBuffEffectDef : BuffArmyEffectDef
{
    public override ActionRandomness Randomness => buff == UnitBuffKind.COMMANDER
        ? ActionRandomness.Presentation : ActionRandomness.None;
    public UnitBuffKind buff;
}

public sealed class ArmyHealthEffectDef : BuffArmyEffectDef
{
    public override ActionRandomness Randomness => ActionRandomness.None;
    // Bit 15 selects percent-of-max-HP; bits 0..14 are a signed 15-bit amount.
    public ushort packedAmount;

    public bool IsPercent => (packedAmount & 0x8000) != 0;
    public int Amount
    {
        get
        {
            int value = packedAmount & 0x7fff;
            return (value & 0x4000) != 0 ? value - 0x8000 : value;
        }
    }
}

public sealed class ArmyLevelEffectDef : BuffArmyEffectDef
{
    public override ActionRandomness Randomness => ActionRandomness.None;
    public const sbyte ToMinimum = sbyte.MinValue;
    public const sbyte ToMaximum = sbyte.MaxValue;
    public sbyte levels;
}

public sealed class ResearchEffectDef : CardEffectDef
{
    public override ActionRandomness Randomness => ActionRandomness.None;
    public byte turns;
    public byte maxLevel;
}

public sealed class DraftArmyEffectDef : CardEffectDef
{
    public override ActionRandomness Randomness => ActionRandomness.None;
    public int armyTypeId;
}

public sealed class StrategicStrikeEffectDef : CardEffectDef
{
    public override ActionRandomness Randomness => ActionRandomness.Gameplay;
    public COMBAT_AIRSTRIKE_PAYLOAD payload;
    public int armyTypeId;
}

public sealed class AirborneDeployEffectDef : CardEffectDef
{
    public override ActionRandomness Randomness => ActionRandomness.None;
    public int armyTypeId;
    public bool capture;
}

public sealed class CardPresentationDef
{
    public string sound = "";
}

public sealed class CardEffectContext
{
    public CCountry sourceCountry;
    public CardDef card;
    public CArea targetArea;
    public int targetAreaId;
    public int targetArmyIndex;
    // Main-thread prediction may supply a detached, already-built airport.
    // Normal execution leaves this null and reads the actual owned airports.
    internal CArea projectedAirport;
}

public readonly struct CardEffectResult
{
    public bool Success { get; }
    public string ErrorCode { get; }

    private CardEffectResult(bool success, string errorCode)
    {
        Success = success;
        ErrorCode = errorCode ?? "";
    }

    public static CardEffectResult Ok() => new(true, "");
    public static CardEffectResult Fail(string errorCode) => new(false, errorCode);
}

public interface ICardEffectHandler
{
    bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode);
    CardEffectResult Apply(CardEffectContext context, CardEffectDef effect);
}

public static class CardEffectRegistry
{
    private static readonly Dictionary<string, ICardEffectHandler> s_handlers =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["area-structure"] = new AreaStructureEffectHandler(),
            ["buff-army"] = new BuffArmyEffectHandler(),
            ["research"] = new ResearchEffectHandler(),
            ["draft-army"] = new DraftArmyEffectHandler(),
            ["strategic-strike"] = new StrategicStrikeEffectHandler(),
            ["airborne-deploy"] = new AirborneDeployEffectHandler(),
        };

    public static bool TryGet(string type, out ICardEffectHandler handler) =>
        s_handlers.TryGetValue(type ?? "", out handler);
}

public sealed class BuffArmyEffectHandler : ICardEffectHandler
{
    private static readonly UnitBuffEffectHandler s_buffHandler = new();
    private static readonly ArmyHealthEffectHandler s_healthHandler = new();
    private static readonly ArmyLevelEffectHandler s_levelHandler = new();

    public bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode) =>
        GetHandler(effect).CanApply(context, effect, out errorCode);

    public CardEffectResult Apply(CardEffectContext context, CardEffectDef effect) =>
        GetHandler(effect).Apply(context, effect);

    private static ICardEffectHandler GetHandler(CardEffectDef effect) => effect switch
    {
        UnitBuffEffectDef => s_buffHandler,
        ArmyHealthEffectDef => s_healthHandler,
        ArmyLevelEffectDef => s_levelHandler,
        _ => InvalidBuffArmyEffectHandler.Instance,
    };

    private sealed class InvalidBuffArmyEffectHandler : ICardEffectHandler
    {
        public static readonly InvalidBuffArmyEffectHandler Instance = new();

        public bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode)
        {
            errorCode = "invalid-effect-definition";
            return false;
        }

        public CardEffectResult Apply(CardEffectContext context, CardEffectDef effect) =>
            CardEffectResult.Fail("invalid-effect-definition");
    }
}

public static class AirCardTargetRules
{
    public static bool ValidateCommon(CardEffectContext context, out CArea area, out string errorCode)
    {
        area = context?.targetArea;
        errorCode = "";
        if (context?.sourceCountry == null) { errorCode = "missing-source-country"; return false; }
        if (area == null) { errorCode = "missing-target-area"; return false; }
        if (context.sourceCountry.IsSpectator || area.country?.IsSpectator == true)
        { errorCode = "spectator-not-participating"; return false; }
        if (!area.info.enable) { errorCode = "target-disabled"; return false; }
        var airport = context.projectedAirport;
        bool projected = airport?.country == context.sourceCountry && airport.info.enable
            && airport.GetAirportLevel() > 0;
        if (context.sourceCountry.GetNumAirport() <= 0 && !projected)
        { errorCode = "source-has-no-airport"; return false; }
        float distance = context.sourceCountry.GetMinDstToAirport(context.targetAreaId);
        if (projected)
        {
            float dx = (float)(area.info.armyPos[0] - airport.info.constructionPos[0]);
            float dy = (float)(area.info.armyPos[1] - airport.info.constructionPos[1]);
            float proposedDistance = MathF.Sqrt(dx * dx + dy * dy);
            if (distance < 0 || proposedDistance < distance) distance = proposedDistance;
        }
        if (distance <= 0 || distance >= context.sourceCountry.AirstrikeRadius())
        { errorCode = "target-out-of-air-range"; return false; }
        return true;
    }
}

// 空袭/轰炸/核弹的应用效果
public sealed class StrategicStrikeEffectHandler : ICardEffectHandler
{
    public bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode)
    {
        if (effect is not StrategicStrikeEffectDef strike)
        { errorCode = "invalid-effect-definition"; return false; }
        if (CObjectDef.Instance().GetArmyDef(strike.armyTypeId) == null)
        { errorCode = "unknown-army-type"; return false; }
        if (!AirCardTargetRules.ValidateCommon(context, out CArea area, out errorCode)) return false;
        // 不能打击自己
        if (area.country == context.sourceCountry) { errorCode = "target-is-friendly"; return false; }
        // 不能轰炸滚木
        if (area.armyCount <= 0) { errorCode = "target-has-no-army"; return false; }
        return true;
    }

    public CardEffectResult Apply(CardEffectContext context, CardEffectDef effect)
    {
        if (!CanApply(context, effect, out string errorCode)) return CardEffectResult.Fail(errorCode);
        var fight = new CFight();
        var strike = (StrategicStrikeEffectDef)effect;
        fight.AirStrikesAttack(context.sourceCountry, context.targetAreaId,
            (int)strike.payload, strike.armyTypeId);
        fight.ApplyResult();
        return CardEffectResult.Ok();
    }
}

// 空降/召唤类的效果
public sealed class AirborneDeployEffectHandler : ICardEffectHandler
{
    public bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode)
    {
        if (effect is not AirborneDeployEffectDef deploy)
        { errorCode = "invalid-effect-definition"; return false; }
        if (!AirCardTargetRules.ValidateCommon(context, out CArea area, out errorCode)) return false;
        if (area.info.sea) { errorCode = "target-wrong-terrain"; return false; }
        if (CObjectDef.Instance().GetArmyDef(deploy.armyTypeId) == null)
        { errorCode = "unknown-army-type"; return false; }
        if (!deploy.capture && area.country != context.sourceCountry)
        { errorCode = "airborne-capture-disabled"; return false; }
        if (area.country == context.sourceCountry)
        {
            if (area.armyCount >= AREA_RENDER_ARMY_LIMIT)
            { errorCode = "target-army-capacity"; return false; }
        }
        else if (area.armyCount > 0)
        { errorCode = "target-enemy-army-present"; return false; }
        return true;
    }

    public CardEffectResult Apply(CardEffectContext context, CardEffectDef effect)
    {
        if (!CanApply(context, effect, out string errorCode)) return CardEffectResult.Fail(errorCode);
        var deploy = (AirborneDeployEffectDef)effect;
        CArea area = context.targetArea;
        CCountry previousOwner = area.country;
        if (deploy.capture && previousOwner != context.sourceCountry)
        {
            previousOwner?.RemoveArea(context.targetAreaId);
            context.sourceCountry.AddArea(context.targetAreaId);
            area.country = context.sourceCountry;
            if (previousOwner != null && previousOwner.IsConquested())
                previousOwner.BeConquestedBy(context.sourceCountry);
        }
        return area.DraftArmy(deploy.armyTypeId) != null
            ? CardEffectResult.Ok() : CardEffectResult.Fail("draft-failed");
    }
}

// 单位招募相关的effect handler
public sealed class DraftArmyEffectHandler : ICardEffectHandler
{
    public bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode)
    {
        errorCode = "";
        if (effect is not DraftArmyEffectDef draft)
        { errorCode = "invalid-effect-definition"; return false; }
        if (context?.sourceCountry == null)
        { errorCode = "missing-source-country"; return false; }
        CArea area = context?.targetArea;
        if (area == null) { errorCode = "missing-target-area"; return false; }
        if (!area.info.enable) { errorCode = "target-disabled"; return false; }
        if (area.country != context.sourceCountry)
        { errorCode = "target-wrong-owner"; return false; }
        if (area.armyCount >= AREA_RENDER_ARMY_LIMIT)
        { errorCode = "target-army-capacity"; return false; }
        ArmyDef armyDef = CObjectDef.Instance().GetArmyDef(draft.armyTypeId);
        if (armyDef == null) { errorCode = "unknown-army-type"; return false; }
        bool navyCard = context.card.type == NAVY_TYPE_CARD;
        if (navyCard != armyDef.IsNavy())
        { errorCode = "card-army-domain-mismatch"; return false; }
        // 海军特化检查：必须在港口、必须足够容纳海军
        if (navyCard)
        {
            if (!area.info.sea || area.GetPortLevel() <= 0)
            { errorCode = "target-not-sea-port"; return false; }
            if (area.armyCount >= AREA_NAVY_LIMIT)
            { errorCode = "target-navy-capacity"; return false; }
        }
        else if (area.info.sea)
        { errorCode = "target-wrong-terrain"; return false; }
        return true;
    }

    public CardEffectResult Apply(CardEffectContext context, CardEffectDef effect)
    {
        if (!CanApply(context, effect, out string errorCode)) return CardEffectResult.Fail(errorCode);
        return context.targetArea.DraftArmy(((DraftArmyEffectDef)effect).armyTypeId) != null
            ? CardEffectResult.Ok() : CardEffectResult.Fail("draft-failed");
    }
}

public static class CardEffectExecutor
{
    public static bool CanApply(CardEffectContext context, out string errorCode)
    {
        errorCode = "";
        if (context?.card?.effects == null || context.card.effects.Count == 0)
        {
            errorCode = "missing-effect";
            return false;
        }

        foreach (CardEffectDef effect in context.card.effects)
        {
            // 先检查通用条件
            if (!CardConditionEvaluator.CanApply(context, effect, out errorCode)) return false;
            if (!CardEffectRegistry.TryGet(effect.type, out ICardEffectHandler handler))
            {
                errorCode = "unknown-effect";
                return false;
            }
            // 再检查effect的默认条件
            if (!handler.CanApply(context, effect, out errorCode)) return false;
        }
        return true;
    }

    public static CardEffectResult Apply(CardEffectContext context)
    {
        if (!CanApply(context, out string errorCode)) return CardEffectResult.Fail(errorCode);

        foreach (CardEffectDef effect in context.card.effects)
        {
            CardEffectRegistry.TryGet(effect.type, out ICardEffectHandler handler);
            CardEffectResult result = handler.Apply(context, effect);
            if (!result.Success) return result;
        }
        return CardEffectResult.Ok();
    }
}

public static class CardConditionEvaluator
{
    public static bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode)
    {
        errorCode = "";
        foreach (CardConditionDef condition in effect.conditions)
        {
            if (!Evaluate(condition, context, effect, null, out errorCode)) return false;
        }
        return true;
    }

    public static bool CanMeetSourceConditions(CCountry country, CardDef card)
    {
        if (country == null || card == null) return false;
        foreach (CardEffectDef effect in card.effects)
        foreach (CardConditionDef condition in effect.conditions)
        {
            if (EvaluateWithoutTarget(condition, country) == PartialConditionResult.FALSE)
                return false;
        }
        return true;
    }

    private enum PartialConditionResult { FALSE, TRUE, UNKNOWN }

    private static bool Evaluate(
        CardConditionDef condition, CardEffectContext context, CardEffectDef effect,
        CArmy armyOverride, out string errorCode)
    {
        errorCode = "";
        CArmy army = armyOverride ?? GetTargetArmy(context, effect);
        switch (condition)
        {
            case CardConditionGroupDef group:
                return EvaluateGroup(group, context, effect, armyOverride, out errorCode);
            case TargetAreaArmyConditionDef areaArmy:
                return EvaluateAreaArmy(areaArmy, context, effect, out errorCode);
            case TargetArmyNavyConditionDef navy:
                if (army == null) { errorCode = "missing-target-army"; return false; }
                if (army.IsNavy() != navy.expected)
                { errorCode = "target-army-navy-mismatch"; return false; }
                return true;
            case TargetArmyBuffConditionDef armyBuff:
                if (army == null) { errorCode = "missing-target-army"; return false; }
                if (army.HasCard(ToArmyCard(armyBuff.buff)) != armyBuff.mustHave)
                { errorCode = "target-army-buff-mismatch"; return false; }
                return true;
            case TargetArmyLevelConditionDef level:
                if (army == null) { errorCode = "missing-target-army"; return false; }
                int expectedLevel = level.valueIsMaximum ? MAX_ARMY_LEVEL : level.value;
                if (!CompareNumber(army.level, level.operation, expectedLevel))
                { errorCode = "target-army-level-limit"; return false; }
                return true;
            case TargetArmyIdConditionDef armyId:
                if (army?.basicAbilities == null) { errorCode = "missing-target-army"; return false; }
                if ((army.basicAbilities.id == armyId.armyId) != armyId.mustEqual)
                { errorCode = "target-army-id-mismatch"; return false; }
                return true;
            case TargetArmyUnitTypeConditionDef unitType:
                if (army?.basicAbilities == null) { errorCode = "missing-target-army"; return false; }
                if (string.Equals(army.basicAbilities.unitType, unitType.unitType,
                        StringComparison.OrdinalIgnoreCase) != unitType.mustEqual)
                { errorCode = "target-army-unit-type-mismatch"; return false; }
                return true;
            case TargetArmyArmyTypeConditionDef armyType:
                if (army?.basicAbilities == null) { errorCode = "missing-target-army"; return false; }
                if (string.Equals(army.basicAbilities.armyType, armyType.armyType,
                        StringComparison.OrdinalIgnoreCase) != armyType.mustEqual)
                { errorCode = "target-army-army-type-mismatch"; return false; }
                return true;
            case TargetAreaLevelConditionDef areaLevel:
                if (context?.targetArea == null) { errorCode = "missing-target-area"; return false; }
                int actualLevel = GetAreaLevel(context.targetArea, areaLevel.kind);
                if (!CompareNumber(actualLevel, areaLevel.operation, areaLevel.value))
                { errorCode = "target-area-level-mismatch"; return false; }
                return true;
            case TargetArmyHealthConditionDef health:
                if (army == null) { errorCode = "missing-target-army"; return false; }
                int healthTarget = health.valueIsMaximum ? army.GetMaxStrength() :
                    health.valueIsPercent ? health.value * army.GetMaxStrength() / 100 : health.value;
                if (!CompareNumber(army.hp, health.operation, healthTarget))
                { errorCode = "target-army-health-mismatch"; return false; }
                return true;
            case SourceCountryBuffCountConditionDef count:
                if (context.sourceCountry == null)
                { errorCode = "missing-source-country"; return false; }
                if (CountCountryBuff(context.sourceCountry, count.buff) >= count.lessThan)
                { errorCode = "source-buff-count-limit"; return false; }
                return true;
            default:
                errorCode = "unknown-condition";
                return false;
        }
    }

    // 这是为了支持简单的布尔逻辑
    private static bool EvaluateGroup(
        CardConditionGroupDef group, CardEffectContext context, CardEffectDef effect,
        CArmy armyOverride, out string errorCode)
    {
        errorCode = "";
        if (group.mode == CardConditionGroupMode.NOT)
        {
            bool result = Evaluate(group.children[0], context, effect, armyOverride, out _);
            if (!result) return true;
            errorCode = "condition-not-failed";
            return false;
        }
        if (group.mode == CardConditionGroupMode.ALL)
        {
            foreach (CardConditionDef child in group.children)
                if (!Evaluate(child, context, effect, armyOverride, out errorCode)) return false;
            return true;
        }

        foreach (CardConditionDef child in group.children)
            if (Evaluate(child, context, effect, armyOverride, out _)) return true;
        errorCode = "condition-any-failed";
        return false;
    }

    // 地块上的单位是否符合条件
    private static bool EvaluateAreaArmy(
        TargetAreaArmyConditionDef areaArmy, CardEffectContext context, CardEffectDef effect,
        out string errorCode)
    {
        errorCode = "";
        CArea area = context?.targetArea;
        if (area == null) { errorCode = "missing-target-area"; return false; }
        if (area.armyCount <= 0) { errorCode = "missing-target-army"; return false; }

        if (areaArmy.mode == TargetAreaArmyMode.FRONT)
        {
            CArmy frontArmy = area.GetArmy(0);
            foreach (CardConditionDef child in areaArmy.children)
                if (!Evaluate(child, context, effect, frontArmy, out errorCode)) return false;
            return true;
        }

        for (int index = 0; index < area.armyCount; ++index)
        {
            CArmy army = area.GetArmy(index);
            bool matches = true;
            foreach (CardConditionDef child in areaArmy.children)
            {
                if (!Evaluate(child, context, effect, army, out _))
                { matches = false; break; }
            }
            if (areaArmy.mode == TargetAreaArmyMode.ANY && matches) return true;
            if (areaArmy.mode == TargetAreaArmyMode.ALL && !matches)
            { errorCode = "target-area-army-condition-failed"; return false; }
        }
        if (areaArmy.mode == TargetAreaArmyMode.ALL) return true;
        errorCode = "target-area-no-matching-army";
        return false;
    }

    // 数字比较
    private static bool CompareNumber(int actual, NumericConditionOperator operation, int expected) =>
        operation switch
        {
            NumericConditionOperator.LESS_THAN => actual < expected,
            NumericConditionOperator.LESS_THAN_OR_EQUAL => actual <= expected,
            NumericConditionOperator.EQUAL => actual == expected,
            NumericConditionOperator.GREATER_THAN_OR_EQUAL => actual >= expected,
            NumericConditionOperator.GREATER_THAN => actual > expected,
            _ => false,
        };

    // 获取地块的建筑等级
    // 这里给机场和港口做了兼容，方便未来修改
    private static int GetAreaLevel(CArea area, AreaLevelKind kind) => kind switch
    {
        AreaLevelKind.CITY => area.GetCityLevel(),
        AreaLevelKind.INDUSTRY => area.GetIndustryLevel(),
        AreaLevelKind.AIRPORT => area.GetAirportLevel(),
        AreaLevelKind.PORT => area.GetPortLevel(),
        _ => 0,
    };

    // 评估不取目标的用卡条件（比如国家的指挥官数量）
    private static PartialConditionResult EvaluateWithoutTarget(
        CardConditionDef condition, CCountry country)
    {
        if (condition is SourceCountryBuffCountConditionDef count)
            return CountCountryBuff(country, count.buff) < count.lessThan
                ? PartialConditionResult.TRUE : PartialConditionResult.FALSE;
        if (condition is not CardConditionGroupDef group)
            return PartialConditionResult.UNKNOWN;

        if (group.mode == CardConditionGroupMode.NOT)
        {
            PartialConditionResult child = EvaluateWithoutTarget(group.children[0], country);
            return child == PartialConditionResult.TRUE ? PartialConditionResult.FALSE :
                child == PartialConditionResult.FALSE ? PartialConditionResult.TRUE :
                PartialConditionResult.UNKNOWN;
        }

        bool sawUnknown = false;
        foreach (CardConditionDef child in group.children)
        {
            PartialConditionResult result = EvaluateWithoutTarget(child, country);
            if (group.mode == CardConditionGroupMode.ALL && result == PartialConditionResult.FALSE)
                return PartialConditionResult.FALSE;
            if (group.mode == CardConditionGroupMode.ANY && result == PartialConditionResult.TRUE)
                return PartialConditionResult.TRUE;
            if (result == PartialConditionResult.UNKNOWN) sawUnknown = true;
        }
        if (sawUnknown) return PartialConditionResult.UNKNOWN;
        return group.mode == CardConditionGroupMode.ALL
            ? PartialConditionResult.TRUE : PartialConditionResult.FALSE;
    }

    // 计算国家的某种单位buff数量
    // 目前是和卡牌对齐，未来可以引入新的buff
    public static int CountCountryBuff(CCountry country, UnitBuffKind buff)
    {
        int count = 0;
        ARMY_CARD armyCard = ToArmyCard(buff);
        foreach (int areaId in country.areaIdList)
        {
            CArea area = g_Scene.GetArea(areaId);
            if (area == null) continue;
            for (int armyIndex = 0; armyIndex < area.armyCount; ++armyIndex)
                if (area.GetArmy(armyIndex)?.HasCard(armyCard) == true) ++count;
        }
        return count;
    }

    private static CArmy GetTargetArmy(CardEffectContext context, CardEffectDef effect)
    {
        if (context?.targetArea == null) return null;
        int armyIndex = effect switch
        {
            BuffArmyEffectDef buffArmy when buffArmy.target == BuffArmyTarget.FRONT => 0,
            _ => context.targetArmyIndex,
        };
        return context.targetArea.GetArmy(armyIndex);
    }

    internal static ARMY_CARD ToArmyCard(UnitBuffKind buff) => buff switch
    {
        UnitBuffKind.ASSAULT => ASSAULT,
        UnitBuffKind.DEFENCE => DEFENCE,
        UnitBuffKind.CARRIER => CARRIER,
        UnitBuffKind.COMMANDER => COMMANDER,
        _ => throw new ArgumentOutOfRangeException(nameof(buff)),
    };
}

internal static class BuffArmyTargetResolver
{
    public static bool TryValidateArea(
        CardEffectContext context, out CArea area, out string errorCode)
    {
        area = context?.targetArea;
        errorCode = "";
        if (area == null) { errorCode = "missing-target-area"; return false; }
        if (!area.info.enable) { errorCode = "target-disabled"; return false; }
        if (area.country != context.sourceCountry)
        { errorCode = "target-wrong-owner"; return false; }
        if (area.armyCount <= 0) { errorCode = "missing-target-army"; return false; }
        return true;
    }

    // all vs sselected vs front
    public static IEnumerable<int> GetArmyIndices(
        CArea area, int selectedIndex, BuffArmyTarget target)
    {
        if (target == BuffArmyTarget.ALL)
        {
            for (int index = 0; index < area.armyCount; ++index) yield return index;
            yield break;
        }
        yield return target == BuffArmyTarget.FRONT ? 0 : selectedIndex;
    }
}

public sealed class UnitBuffEffectHandler : ICardEffectHandler
{
    public bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode)
    {
        errorCode = "";
        if (effect is not UnitBuffEffectDef buffEffect)
        {
            errorCode = "invalid-effect-definition";
            return false;
        }
        if (!BuffArmyTargetResolver.TryValidateArea(context, out CArea area, out errorCode))
            return false;

        bool hasArmy = BuffArmyTargetResolver.GetArmyIndices(
            area, context.targetArmyIndex, buffEffect.target)
            .Any(index => area.GetArmy(index) != null);
        if (!hasArmy)
        {
            errorCode = "missing-target-army";
            return false;
        }
        if (buffEffect.buff == UnitBuffKind.COMMANDER && context.sourceCountry.commanderTurn > 0)
        {
            errorCode = "commander-cooling-down";
            return false;
        }
        return true;
    }

    public CardEffectResult Apply(CardEffectContext context, CardEffectDef effect)
    {
        if (!CanApply(context, effect, out string errorCode)) return CardEffectResult.Fail(errorCode);

        var buffEffect = (UnitBuffEffectDef)effect;
        List<int> indices = BuffArmyTargetResolver.GetArmyIndices(
            context.targetArea, context.targetArmyIndex, buffEffect.target).ToList();
        foreach (int index in indices)
        {
            CArmy army = context.targetArea.GetArmy(index);
            if (army == null) continue;
            ApplyToArmy(army, buffEffect, context.sourceCountry);
        }

        if (buffEffect.buff == UnitBuffKind.COMMANDER)
        {
            CCountry country = context.sourceCountry;
            country.commanderAlive = true;

            if (country.ai && g_GameManager.gameMode != CGameManager.MULTIPLAYER)
            {
                string commanderName = country.GetCommanderName();
                if (commanderName != null)
                {
                    string dialogue = Sprintf("commander return %ld", (long)(GetRand() % 5 + 1));
                    var gameState = (CGameState)CStateManager.Instance().GetStatePtr(GAME);
                    gameState.ShowCommanderNotification(dialogue, commanderName, false);
                }
            }
        }
        return CardEffectResult.Ok();
    }

    /// <summary>Only the unit mutation, usable on a detached preview. Country
    /// commander state, dialogue and RNG remain in the real effect handler.</summary>
    internal static void ApplyToArmy(CArmy army, UnitBuffEffectDef effect, CCountry owner)
    {
        army.AddCard(CardConditionEvaluator.ToArmyCard(effect.buff));
        if (effect.buff != UnitBuffKind.COMMANDER) return;
        CommanderAbility ability = GetCommanderAbility(owner.GetCommanderLevel());
        army.AddStrength(ability.armyAbility.instantRecovery);
        army.ResetMaxStrength(false);
    }

}

public sealed class ArmyHealthEffectHandler : ICardEffectHandler
{
    public bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode)
    {
        errorCode = "";
        if (effect is not ArmyHealthEffectDef health)
        { errorCode = "invalid-effect-definition"; return false; }
        if (!BuffArmyTargetResolver.TryValidateArea(context, out CArea area, out errorCode)) return false;

        // hp的默认条件
        foreach (int index in BuffArmyTargetResolver.GetArmyIndices(
                     area, context.targetArmyIndex, health.target))
        {
            CArmy army = area.GetArmy(index);
            if (army == null) continue;
            if (health.Amount > 0 && army.hp < army.GetMaxStrength()) return true;
            if (health.Amount < 0 && army.hp > 0) return true;
        }
        errorCode = health.Amount > 0 ? "target-army-full-health" : "target-army-no-health";
        return false;
    }

    public CardEffectResult Apply(CardEffectContext context, CardEffectDef effect)
    {
        if (!CanApply(context, effect, out string errorCode)) return CardEffectResult.Fail(errorCode);
        var health = (ArmyHealthEffectDef)effect;
        CArea area = context.targetArea;
        List<int> indices = BuffArmyTargetResolver.GetArmyIndices(
            area, context.targetArmyIndex, health.target).ToList();
        // Removing a dead unit shifts the stack, so damage is applied from the back.
        if (health.Amount < 0) indices.Reverse();
        foreach (int index in indices)
        {
            CArmy army = area.GetArmy(index);
            if (army == null) continue;
            int amount = health.IsPercent
                ? health.Amount * army.GetMaxStrength() / 100
                : health.Amount;
            if (amount >= 0) army.AddStrength(amount);
            else area.LostArmyStrength(index, -amount);
        }
        return CardEffectResult.Ok();
    }

}

public sealed class ArmyLevelEffectHandler : ICardEffectHandler
{
    public bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode)
    {
        errorCode = "";
        if (effect is not ArmyLevelEffectDef levelEffect)
        { errorCode = "invalid-effect-definition"; return false; }
        if (!BuffArmyTargetResolver.TryValidateArea(context, out CArea area, out errorCode))
            return false;

        foreach (int index in BuffArmyTargetResolver.GetArmyIndices(
                     area, context.targetArmyIndex, levelEffect.target))
        {
            CArmy army = area.GetArmy(index);
            if (army == null) continue;
            if (levelEffect.levels > 0 && army.level < MAX_ARMY_LEVEL) return true;
            if (levelEffect.levels < 0 && army.level > 0) return true;
        }
        errorCode = levelEffect.levels > 0 ? "target-army-max-level" : "target-army-min-level";
        return false;
    }

    public CardEffectResult Apply(CardEffectContext context, CardEffectDef effect)
    {
        if (!CanApply(context, effect, out string errorCode)) return CardEffectResult.Fail(errorCode);
        var levelEffect = (ArmyLevelEffectDef)effect;
        CArea area = context.targetArea;
        foreach (int index in BuffArmyTargetResolver.GetArmyIndices(
                     area, context.targetArmyIndex, levelEffect.target))
            area.GetArmy(index)?.AdjustLevel(levelEffect.levels);
        return CardEffectResult.Ok();
    }
}

public sealed class ResearchEffectHandler : ICardEffectHandler
{
    public bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode)
    {
        errorCode = "";
        if (effect is not ResearchEffectDef research)
        { errorCode = "invalid-effect-definition"; return false; }
        if (context?.sourceCountry == null)
        { errorCode = "missing-source-country"; return false; }
        if (context.sourceCountry.techTurn > 0)
        { errorCode = "research-in-progress"; return false; }
        if (context.sourceCountry.tech >= research.maxLevel)
        { errorCode = "research-max-level"; return false; }
        return true;
    }

    public CardEffectResult Apply(CardEffectContext context, CardEffectDef effect)
    {
        if (!CanApply(context, effect, out string errorCode)) return CardEffectResult.Fail(errorCode);
        var research = (ResearchEffectDef)effect;
        // 支持升科技立即生效
        if (research.turns == 0) context.sourceCountry.tech++;
        else context.sourceCountry.techTurn = research.turns;
        return CardEffectResult.Ok();
    }
}

public sealed class AreaStructureEffectHandler : ICardEffectHandler
{
    public bool CanApply(CardEffectContext context, CardEffectDef effect, out string errorCode)
    {
        errorCode = "";
        if (effect is not AreaStructureEffectDef structureEffect)
        {
            errorCode = "invalid-effect-definition";
            return false;
        }
        if (context.targetArea == null)
        {
            errorCode = "missing-target-area";
            return false;
        }

        CArea area = context.targetArea;
        if (!area.info.enable)
        {
            errorCode = "target-disabled";
            return false;
        }
        if (area.country != context.sourceCountry)
        {
            errorCode = "target-wrong-owner";
            return false;
        }
        if (area.info.sea)
        {
            errorCode = "target-wrong-terrain";
            return false;
        }

        if (structureEffect.slot == AreaStructureSlot.INSTALLATION)
            return CanApplyInstallation(area, structureEffect, out errorCode);

        if (structureEffect.operation == CardEffectOperation.CLEAR)
        {
            if (area.info.constructionType == NO_CONSTRUCTION)
            {
                errorCode = "no-construction-to-destroy";
                return false;
            }
            return true;
        }

        if (area.info.constructionType != NO_CONSTRUCTION &&
            area.info.constructionType != structureEffect.structure)
        {
            errorCode = "construction-type-mismatch";
            return false;
        }

        int maximum = GetMaximumLevel(structureEffect.structure);
        if (maximum == 0)
        {
            errorCode = "invalid-construction-type";
            return false;
        }
        if (structureEffect.toMaximum)
        {
            if (area.info.constructionType == structureEffect.structure &&
                area.info.constructionLevel >= maximum)
            {
                errorCode = "construction-max-level";
                return false;
            }
            return true;
        }
        if (structureEffect.levelDelta > 0)
        {
            if (area.info.constructionType == structureEffect.structure &&
                area.info.constructionLevel >= maximum)
            {
                errorCode = "construction-max-level";
                return false;
            }
            return true;
        }
        if (structureEffect.levelDelta < 0)
        {
            if (area.info.constructionType != structureEffect.structure || area.info.constructionLevel <= 0)
            {
                errorCode = "construction-min-level";
                return false;
            }
            return true;
        }

        errorCode = "invalid-construction-adjustment";
        return false;
    }

    public CardEffectResult Apply(CardEffectContext context, CardEffectDef effect)
    {
        if (!CanApply(context, effect, out string errorCode)) return CardEffectResult.Fail(errorCode);

        var structureEffect = (AreaStructureEffectDef)effect;
        CArea area = context.targetArea;
        if (structureEffect.slot == AreaStructureSlot.INSTALLATION)
        {
            area.installationType = structureEffect.operation == CardEffectOperation.CLEAR
                ? NO_INSTALLATION
                : structureEffect.installation;
            return CardEffectResult.Ok();
        }
        if (structureEffect.operation == CardEffectOperation.CLEAR)
        {
            area.DestroyConstruction();
            return CardEffectResult.Ok();
        }

        int maximum = GetMaximumLevel(structureEffect.structure);
        if (area.info.constructionType == NO_CONSTRUCTION)
        {
            area.Construct((int)structureEffect.structure);
            if (structureEffect.toMaximum)
            {
                area.info.constructionLevel = maximum;
                return CardEffectResult.Ok();
            }

            int remainingIncrease = structureEffect.levelDelta - 1;
            if (remainingIncrease > 0)
                area.info.constructionLevel = Math.Min(maximum, area.info.constructionLevel + remainingIncrease);
            return CardEffectResult.Ok();
        }

        if (structureEffect.toMaximum)
        {
            area.info.constructionLevel = maximum;
        }
        else
        {
            area.info.constructionLevel = Math.Clamp(
                area.info.constructionLevel + structureEffect.levelDelta, 0, maximum);
            if (area.info.constructionLevel == 0) area.DestroyConstruction();
        }
        return CardEffectResult.Ok();
    }

    private static bool CanApplyInstallation(
        CArea area, AreaStructureEffectDef effect, out string errorCode)
    {
        errorCode = "";
        if (effect.operation == CardEffectOperation.SET)
        {
            if (effect.installation == NO_INSTALLATION)
            {
                errorCode = "invalid-installation-type";
                return false;
            }
            if (area.installationType != NO_INSTALLATION)
            {
                errorCode = "installation-already-exists";
                return false;
            }
            return true;
        }
        if (effect.operation == CardEffectOperation.CLEAR)
        {
            if (area.installationType == NO_INSTALLATION)
            {
                errorCode = "no-installation-to-destroy";
                return false;
            }
            return true;
        }

        errorCode = "invalid-installation-operation";
        return false;
    }

    private static int GetMaximumLevel(CONSTRUCTION_TYPE structure) => structure switch
    {
        CONSTRUCTION_TYPE.CITY => MAX_CITY_LEVEL,
        CONSTRUCTION_TYPE.INDUSTRY => MAX_INDUSTRY_LEVEL,
        CONSTRUCTION_TYPE.AIRPORT => MAX_AIRPORT_LEVEL,
        _ => 0,
    };
}
