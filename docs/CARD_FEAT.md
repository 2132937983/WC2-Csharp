# 卡牌配置文档（carddef.xml使用说明）

这份文档面向想要修改或添加卡牌的人。原来的设计过程和迁移记录保存在`CARD_FEAT_INITIAL_DESIGN.md`，这里原则上只介绍当前版本实际支持的写法。

## `carddef.xml`结构层级介绍

当前的`carddef.xml`分成三片区域：全局卡牌定义、CardTab变体，以及国家到CardTab变体的映射。

```text
<cards>
├── <definitions>                        全局卡牌定义
│   └── <card>
│       ├── key / name / legacy-id / type
│       ├── price / industry / round / tech
│       ├── image / intro
│       ├── ai-weight / ai-role
│       ├── price-scaling / cooldown-mode
│       ├── <costs>                      可增长的资源开销
│       │   └── <resource>
│       ├── <effects>                    卡牌实际效果
│       │   └── <effect>
│       │       └── <conditions>         该效果的合法目标条件
│       └── <presentation>               展示效果，目前主要是音效
│
├── <cardtabs>                           可复用的卡牌界面变体
│   └── <variant id="...">
│       └── <cardtabs>
│           └── <cardtab tab="...">
│               └── <card key="..."/>
│
└── <countries>                         国家使用哪个CardTab变体
    └── <country name="..." cardtab="..."/>
```

卡牌定义和卡牌界面是分开的。把卡牌加入`definitions`只代表它可以被游戏读取；想让玩家在购买界面看到它，还需要把它的`key`放进某个CardTab变体。

举个例子，我们可以定义一张英国的丘吉尔坦克，但是这个数据如果不加入英国/英联邦系的cardTab，则这张卡牌就不会被启用。

这种多cardTab变体的作用是什么呢，就是让一个国家可以拥有更多/更少的卡（以前这种做不了，当然其实我们上一版国别化已经支持了——可以把一个国家的某张卡造价改成9999/9999，但我们现在可以直接展示更多或者更少的卡了，这不是很酷吗.jpg）

目前这些cardTab还只是静态的，并且也不支持科技以外的解锁方式，但是这部分可能要留待未来——我们要先完成地图和界面的轻度编辑支持，然后来写科技树/事件链的时候回过头来支持动态card，甚至更广阔的，动态兵种特性。

## 定义一张卡牌

一个最小的造兵卡可以写成：

```xml
<card key="de-tank" name="Tank" legacy-id="44"
      type="army" price="220" industry="80"
      round="0" tech="3"
      image="card_tank.png" intro="Tank Intro">
    <effects>
        <effect type="draft-army" unit="de-tank">
            <conditions>
                <target-area>
                    <condition property="industry-level"
                               operator="greater-than" value="1" />
                </target-area>
            </conditions>
        </effect>
    </effects>
</card>
```

### 卡牌基础字段

`key`: 卡牌的全局唯一字符串标识。CardTab以及代码中的卡牌查找优先使用它。

`name`: 显示名称在字符串表中的key。

`legacy-id`: 卡牌的数字id，主要供仍然使用数字动作参数，以及冷却等运行时状态使用。值必须是非负整数，并且不能和其他卡牌重复。运行时状态按id动态存储，不再限制卡牌数量。

`type`: 卡牌大类，目前支持`army`、`navy`、`airforce`、`development`和`strategy`。这个字段会影响部分效果是否合法；它不负责决定卡牌显示在哪个购买标签中。

`price`、`industry`: 固定的金钱和工业开销。需要动态开销时使用下文的`costs`。

`round`: 使用后的普通冷却回合数。

`maxTimes`: 保留字段。目前只有部分旧逻辑，不建议在正式配置中使用；以后会在明确每回合次数、整局次数或充能恢复等语义后重新设计。现在不要用这个配置！！！！

`tech`: 购买所需的科技等级。

`image`: 卡牌图片资源名，包含扩展名。

`intro`: 卡牌说明在字符串表（stringtable_cn.xml等）中的key。

`ai-weight`: AI在同一用途的候选卡中挑选具体卡牌时使用的排序权重，数值越大越优先。未填写时为0；价格不会额外改变这个排序，造兵逻辑自身对单位价值的计算除外。

`ai-role`: 强制指定AI如何分类这张卡。目前支持`air-strike`、`fortification`、`unit-buff`、`construction`、`draft-land`和`draft-navy`。不填写时，AI会根据效果类型自动分类；无法识别的卡不会被现有AI主动购买。这个属性可以针对混合效果进行配置

`price-scaling="commander-level"`和`cooldown-mode="commander"`: 指挥官卡专用。带`commander`增益效果的卡牌必须同时设置这两个字段，其他卡牌不能设置。未来考虑引入将军和指挥部系统，所以指挥官卡这个可能只是现在过渡。

## 卡牌开销

一般卡牌直接使用`price`和`industry`。如果开销会随科技等级增长，则改用`costs`：

```xml
<card key="research" name="Research" legacy-id="21"
      type="strategy" round="0" tech="1"
      image="card_research.png" intro="Research Intro">
    <costs>
        <resource type="money" base="120" growth="120" />
        <resource type="industry" base="60" growth="60" />
    </costs>
    <effects>
        <effect type="research" turns="3" max-level="5" />
    </effects>
</card>
```

目前资源类型只支持`money`和`industry`。实际开销为`base + growth * (当前科技等级 - 1)`。同一种资源不能重复定义。

`base`和`growth`都使用有符号整数，因此也可以配置负开销或随科技等级下降的开销。结算结果会限制在32位整数范围内。负开销会在用卡结算时增加对应资源，不过当前AI主要按卡牌效果和`ai-weight`选择卡牌，并不会专门评价一张卡带来的资源收益。（兼容原版ai，未来考虑添加更多ai变体和configurable AI）

只要卡牌存在`costs`，其中出现的资源就以这里的计算结果为准；没有出现在`costs`中的资源仍然读取卡牌顶层的`price`或`industry`。

未来考虑支持其他资源增长方式。

## 卡牌冷却

普通卡牌使用后把`round`写入卡牌冷却。每回合递减后，归零时才能再次购买。

研发卡不使用普通卡牌冷却，而是由`techTurn`记录研发进度。指挥官卡也不使用`round`，其冷却由指挥官死亡后的`commanderTurn`驱动。

未来考虑支持更多种冷却机制，但这是未来的事情了。

## 卡牌效果

一张卡可以在`effects`中放置多个效果。使用前会依次检查所有效果及其条件；任意一个效果不合法，整张卡都不能使用。执行时按XML顺序应用效果。

这里需要注意：预检查可以避免正常情况下只执行一半，但执行阶段本身没有事务回滚。如果前一个效果改变了后一个效果依赖的状态，导致后一个效果在执行时失败，已经生效的前置效果不会撤销。因此多效果卡应尽量避免让同一张卡中的效果互相破坏合法条件。

另外，卡牌条件会在介绍完所有执行效果后再介绍，目前的卡牌条件支持简单的布尔逻辑语义。

目前支持以下效果：

- `draft-army`: 普通造兵（对应原版的陆军、海军两栏）
- `area-structure`: 建造或调整建筑、工事（原版即城市、工业、机场和战壕等工事）
- `buff-army`: 添加单位增益、回血或调整等级（对应原版的补给线、王牌部队、攻防运输船、指挥官）
- `research`: 研发
- `strategic-strike`: 空袭、轰炸或核打击
- `airborne-deploy`: 空降或特殊招募

### 普通造兵 `draft-army`

```xml
<effect type="draft-army" unit="de-tank">
    <conditions>
        <target-area>
            <any>
                <condition property="city-level" operator="greater-than" value="3" />
                <condition property="industry-level" operator="greater-than" value="0" />
            </any>
        </target-area>
    </conditions>
</effect>
```

`unit`引用`armydef.xml`中具体兵种的`key`或数字`id`。`draft-army`只能用于`army`或`navy`卡，并且这类卡只能包含一个`draft-army`效果。也就是说，当你指定了`unit`后，造兵卡就会制造这个单位。

造兵效果自带一些不能由条件取消的约束：只能在己方启用地块使用，地块必须还有叠兵容量；`army`卡只能招募非海军并且不能在海域使用；`navy`卡只能招募`navy="true"`的兵种，并且目标必须是仍有海军容量的海上港口。

目前造兵卡还不支持一次造多个单位，未来考虑支持。

### 建筑和工事 `area-structure`

建设城市、工业或机场：

```xml
<effect type="area-structure"
        slot="construction" structure="city"
        operation="adjust" amount="+1"
        initial-level="area-default" />
```

设置地块工事：

```xml
<effect type="area-structure"
        slot="installation" structure="fort"
        operation="set" />
```

`construction`目前支持`city`、`industry`和`airport`。`operation="adjust"`时，`amount`支持以下写法：

- 正整数：增加指定等级，超过上限时停在上限
- 负整数：降低指定等级，降到0时拆除建筑
- `+inf`：直接升到该建筑的最高等级
- `-inf`：直接拆除当前建筑

例如：

```xml
<!-- 城市增加两级；空地先按地图默认方式建造，再继续增加剩余等级 -->
<effect type="area-structure"
        slot="construction" structure="city"
        operation="adjust" amount="+2"
        initial-level="area-default" />

<!-- 拆除目标地块当前的建筑，不要求预先写建筑类型 -->
<effect type="area-structure"
        slot="construction" operation="clear" />
```

一个地块不能用这种效果直接把已有建筑替换成另一种类型。目标必须是我方启用的陆地地块；已有建筑类型不同、已经满级或无法继续降低时，该目标不合法。

`installation`目前支持`fort`、`entrenchment`、`antiaircraft`和`radar`。工事槽同一时间只能放一种工事：

```xml
<!-- 只有当前没有工事时才能设置 -->
<effect type="area-structure"
        slot="installation" structure="radar"
        operation="set" />

<!-- 清除当前工事，不填写structure -->
<effect type="area-structure"
        slot="installation" operation="clear" />
```

`initial-level`目前只支持`area-default`。它表示在空地上新建建筑时沿用地块原本的建造逻辑，而不是直接指定一个任意初始等级。

目前城市和工厂、机场还是互斥的，工事之间也是互斥的，未来考虑添加更多的地块内政支持？

### 单位效果 `buff-army`

添加固定增益：

```xml
<effect type="buff-army" operation="add-buff"
        buff="assault" target="selected">
    <conditions>
        <target-army>
            <condition property="buff" operator="lacks" value="assault" />
        </target-army>
    </conditions>
</effect>
```

目前`buff`支持`carrier`、`assault`、`defence`和`commander`。

`add-buff`不会自动禁止重复添加。原版卡牌使用`property="buff" operator="lacks"`作为条件来避免重复；如果以后希望重复使用同一增益来触发其他效果，可以有意省略这条条件。

回血：

```xml
<!-- 回复地块中所有合法单位100%最大生命值 -->
<effect type="buff-army" operation="health"
        target="all" amount="+100%" />
```

`amount`可以写定值或百分比，也允许负数。非百分比范围为-16384到16383，不能为0。

百分比以每个目标单位自己的最大生命值计算。正数不会超过最大生命值；负数会按伤害处理，并且可以杀死和移除单位。`target="all"`时，只要地块中至少存在一个可治疗或可伤害的单位，效果就可以使用，随后会对地块内全部单位逐个结算。

升级或降级：

```xml
<effect type="buff-army" operation="level"
        target="front" levels="+1" />
```

`levels`支持`-127..-1`、`+1..+126`、`+inf`和`-inf`。

升级不会超过单位最高等级，降级不会低于0级。降级后如果当前生命值超过新等级的最大生命值，会回调到新的上限。

三种`target`分别为：

- `selected`: 玩家在侧边栏中选中的单位
- `front`: 地块顶部单位
- `all`: 地块中的全部单位

所有`buff-army`操作都自带相同的地块约束：目标必须是己方启用的地块，并且至少有一支单位。这些约束不需要在`conditions`中重复配置。

`selected`只适合需要玩家在右侧叠兵栏中明确选择单位的卡牌。合法目标箭头绘制时还没有这个选择，因此箭头阶段会以地块顶部单位作为候选，真正用卡时再检查实际选中的单位。`front`始终作用于顶部单位；点击叠兵栏中的其他单位可能先改变单位置顶顺序。

### 指挥官卡

指挥官本质上仍然是一个`buff-army operation="add-buff"`效果，但必须同时设置专用价格和冷却模式：

```xml
<card key="commander" name="Commander" legacy-id="25"
      type="strategy" price="10" industry="0" round="0"
      price-scaling="commander-level"
      cooldown-mode="commander"
      tech="1" image="card_commander.png" intro="Commander Intro">
    <effects>
        <effect type="buff-army" operation="add-buff"
                buff="commander" target="front">
            <conditions>
                <all>
                    <target-army>
                        <condition property="buff" operator="lacks"
                                   value="commander" />
                    </target-army>
                    <source-country>
                        <condition property="buff-count" buff="commander"
                                   operator="less-than" value="1" />
                    </source-country>
                </all>
            </conditions>
        </effect>
    </effects>
</card>
```

`price-scaling="commander-level"`会在基础金钱价格上增加`5 * 指挥官等级`。`cooldown-mode="commander"`表示用卡后不进入普通冷却；带指挥官的单位死亡时，如果指挥官卡当前不在冷却，则进入指挥官复活冷却。已经处于冷却时不会重新计时。

指挥官上场数量不是由`commanderAlive`直接限制，而是由`source-country buff-count`条件控制。把上例的`value="1"`改成`value="3"`，即可允许场上同时存在最多三个指挥官。指挥官效果还会按当前指挥官能力提供一次即时回血。

由于未来可能研发将领系统，因此指挥官卡可能不会引入更多的特性支持。

### 研发 `research`

```xml
<effect type="research" turns="3" max-level="5" />
```

`turns`是研发所需回合，`max-level`是科技上限。两者范围均不超过255，其中`max-level`不能为0。研发效果只能用于`strategy`卡，一张卡最多包含一个研发效果。

`turns="0"`表示科技等级立即增加1；大于0时只设置研发倒计时。已有研发正在进行，或国家科技已经达到`max-level`时，卡牌不可购买。

考虑到未来的科技树支持，研发或许会变成科技树的入口——或者我们单独拿一个新的入口让ai选择。

### 策略打击 `strategic-strike`

```xml
<effect type="strategic-strike"
        payload="1" unit="am-airstrike" />
```

`unit`引用`armydef.xml`中的具体空袭兵种，其攻击力和图片会用于结算与动画。`payload`用于区分原版的三种结算类型：

- `1`、`airstrike`或`fighter`: 战斗机空袭
- `2`、`bomb`或`bomber`: 轰炸
- `3`、`nuclear`或`nuclearbomb`: 核打击

`payload`决定采用哪一类原版结算规则，`unit`决定本次攻击实际使用哪份兵种数据和飞机图片。因此同为战斗机空袭，可以分别引用`airstrike`、`am-airstrike`或其他自行添加的空袭兵种。

策略打击自带以下目标约束，不需要在`conditions`中重复书写：使用国至少有一个机场；目标处于机场范围内且距离不为0；不能攻击自己的地块；目标地块中必须有单位。

### 空降 `airborne-deploy`

```xml
<effect type="airborne-deploy"
        unit="de-infantry" occupation="capture" />
```

`unit`可以引用任意具体兵种。`occupation="capture"`表示落地后占领目标地块，`occupation="none"`表示只生成单位而不改变地块归属。空降和策略打击都只能用于`airforce`卡，而且一张空军任务卡只能包含一个任务效果。

空降同样要求使用国拥有机场且目标位于机场范围内。目标必须是陆地：落在己方地块时，叠兵不能达到容量上限；落在其他地块时，目标必须没有驻军。`occupation="none"`不能投放到非己方地块，因为这种模式不允许改变地块所有权。

未来卡牌的拓展需要建立在新ai的基础上——其实不是为了让ai强化能力，只是让ai能够适配更多种的卡牌设计。

## 用卡条件

条件写在某个`effect`的`conditions`内部。条件必须先说明检测对象，目前有三个范围：

- `target-army`: 目标单位
- `target-area`: 目标地块
- `source-country`: 使用卡牌的国家

同一个范围内直接并列的条件默认全部满足。需要更复杂的组合时使用`all`、`any`和`not`：

```xml
<conditions>
    <target-area>
        <any>
            <condition property="city-level"
                       operator="greater-than" value="2" />
            <condition property="industry-level"
                       operator="greater-than-or-equal" value="1" />
        </any>
    </target-area>
</conditions>
```

`all`表示所有子条件成立，`any`表示至少一个子条件成立，`not`只能包含一个子条件并对结果取反。这三种组合可以继续嵌套。

### 单位条件

```xml
<target-army>
    <condition property="navy" operator="equal" value="false" />
    <condition property="buff" operator="lacks" value="carrier" />
    <condition property="army-type" operator="equal" value="infantry" />
    <condition property="health" operator="less-than" value="max" />
</target-army>
```

当前支持的单位属性包括：

- `navy`: `equal|not-equal`，值为`true|false`
- `buff`: `has|lacks`
- `level`: 数值比较，值也可以是`max`
- `health`: 数值或百分比比较，值也可以是`max`
- `army-id`: 匹配具体兵种`key/id`
- `army-type`: 匹配`armydef.xml`的二级分类
- `unit-type`: 匹配`armydef.xml`的一级分类

数值比较符支持`less-than`、`less-than-or-equal`、`equal`、`greater-than-or-equal`和`greater-than`。

`army-id`的值推荐写具体兵种`key`，也可以写数字id。`army-type`和`unit-type`的值必须已经在`armydef.xml`对应的分类表中声明。

`health`写普通整数时和当前生命值直接比较；写百分比时先按该单位最大生命值换算。例如`value="50%"`表示半血，`value="max"`表示当前等级的满血。`level`的`max`表示游戏当前的单位最高等级。

### 地块条件及地块中的单位

```xml
<target-area>
    <condition property="airport-level"
               operator="greater-than-or-equal" value="1" />
    <army target="any">
        <condition property="unit-type"
                   operator="equal" value="armor" />
        <condition property="health"
                   operator="less-than" value="100%" />
    </army>
</target-area>
```

地块等级属性目前包括`city-level`、`industry-level`、`airport-level`和`port-level`。

在`target-area`中嵌套`army`可以检查地块中的单位：`front`只检查顶部单位，`any`表示至少有一个单位满足内部的全部条件，`all`表示地块中所有单位都满足。

`army`内部的多个条件始终共同作用于同一个单位。例如`target="any"`不是“地块中有一支坦克并且可能有另一支残血单位”，而是“至少存在一支同时属于坦克且残血的单位”。空地对`front`、`any`和`all`都判定为不满足。

需要判断“地块里是否至少存在一个可回血单位”时，应使用这种嵌套的`<army target="any">`，而不是把`target-army`直接写在地块效果里。直接使用`target-army`时，默认检查这次用卡上下文所指向的单位；在目标箭头阶段通常就是顶部单位。

### 国家条件

```xml
<source-country>
    <condition property="buff-count" operator="less-than"
               buff="commander" value="3" />
</source-country>
```

目前国家条件只支持统计场上某种单位增益的数量，主要供指挥官上限使用。

## 展示效果

`presentation`不改变游戏结算，只负责用卡时的展示（目前只支持音效）：

```xml
<presentation sound="build" />
```

目前音效支持`build`、`buff`、`supply`和`level-up`。

## AI字段

AI首先按照效果或`ai-role`把卡牌分成用途类别，再在当前国家的CardTab中查找可以买且效果匹配的候选卡。候选卡按`ai-weight`从大到小排列。

```xml
<card key="advanced-fort" name="Advanced Fort" legacy-id="82"
      type="development" price="100" industry="50"
      round="1" tech="3" ai-role="fortification" ai-weight="20"
      image="card_landfort.png" intro="Advanced Fort Intro">
```

通常不需要写`ai-role`，因为`strategic-strike`、`area-structure`、`buff-army`和`draft-army`等效果都可以自动分类。只有一张卡的效果组合无法表达你希望的AI用途时，才用`ai-role`覆盖分类。

`ai-weight`只负责同类卡牌的优先顺序，不代表通用的“使用概率”。AI是否决定造兵、建设、空袭，以及选择哪个目标，仍由对应的原版决策逻辑决定。现有AI也可能假定某类卡的关键效果是唯一的，因此复杂的多效果卡不一定能得到合理评价。

## CardTab变体

CardTab变体决定购买界面的标签内容和卡牌顺序。同一变体可以被多个国家复用。

```xml
<cardtabs>
    <variant id="0">
        <cardtabs>
            <cardtab tab="land">
                <card key="infantry" />
                <card key="armour" />
                <card key="artillery" />
            </cardtab>
            <cardtab tab="navy">
                <card key="destroyer" />
                <card key="cruiser" />
            </cardtab>
            <cardtab tab="airforce">
                <card key="airstrike" />
                <card key="airborne-force" />
            </cardtab>
            <cardtab tab="development">
                <card key="city" />
                <card key="industry" />
            </cardtab>
            <cardtab tab="strategy">
                <card key="research" />
                <card key="carrier" />
            </cardtab>
        </cardtabs>
    </variant>
</cardtabs>
```

支持的标签为`land`、`navy`、`airforce`、`development`和`strategy`。标签不可以省略，卡牌顺序就是XML中的书写顺序。变体`0`必须存在，它也是没有单独映射国家时使用的默认变体。

CardTab变体及其解析结果在加载`carddef.xml`后长期保存在`CObjectDef`中，不会在切换玩家国家时重复解析。玩家切换国家时，购买界面按CardTab变体id决定是否重建：两个国家使用同一个变体时只重新绑定国家状态，不重建卡牌列表；切换到不同变体时释放旧的列表GUI并按新变体创建。全局CardTab数据本身不会随GUI释放。

## 国家与CardTab映射

```xml
<countries>
    <country name="cn" cardtab="1" />
    <country name="de" cardtab="2" />
    <country name="am" cardtab="4" />
</countries>
```

这里只保存`国家二字母名称 -> CardTab变体id`。多个国家可以指向同一个变体，因此不需要为内容相同的国家重复定义CardTab。没有出现在这里的国家统一使用变体`0`。

## 加载期检查

卡牌配置文件位于`WC2/assets/carddef.xml`。由于部分卡牌会引用兵种，自检还会同时读取`WC2/assets/armydef.xml`。

在项目根目录运行：

```powershell
dotnet run --project WC2/WC2.csproj --no-build -- --test-xml
```

以下配置会在读取`carddef.xml`时直接报错，而不是进入游戏后再失效且很难发现：

- 未知效果、资源、音效、条件属性或操作符
- 重复的卡牌`key/legacy-id`、CardTab变体id或国家映射
- CardTab引用不存在的卡牌，或国家引用不存在的变体
- 缺少变体`0`
- 兵种效果引用了`armydef.xml`中不存在的兵种
- `army/navy`卡没有且仅有一个`draft-army`效果
- 空军任务卡不是恰好包含一个`strategic-strike`或`airborne-deploy`效果
- 非`strategy`卡使用`research`
- 指挥官效果与专用价格、冷却字段没有同时出现

加载成功只代表结构和引用有效。价格、合法目标箭头、实际结算、冷却以及AI使用仍然需要在游戏中验证。

## 添加一张新卡的步骤

1. 在`definitions`中复制一张作用接近的卡，分配唯一的`key`和`legacy-id`。
2. 修改卡牌类型、价格、科技要求、图片和说明文字。
3. 在`effects`中配置实际效果，并按需要添加目标条件。
4. 把卡牌`key`加入需要显示它的CardTab变体。
5. 如果它只属于部分国家，确认这些国家已经映射到正确的CardTab变体。
6. 运行XML自检，并在游戏中验证价格显示、合法目标箭头、实际生效和AI用卡。

后续还可以继续补充具体的GUI显示规则、各类AI目标评分，以及更多完整卡牌范例。
