# 兵种特性与添加兵种的配置文档（暨armydef.xml使用说明）

该文档没有覆盖一些别名属性，但我建议就用这个文档里写的名字。

## `armydef.xml`结构层级介绍

当前的 `armydef.xml` 是一张全局扁平兵种表，不再按国家分别保存一套单位。同一国家可以直接使用任意兵种；场景、卡牌和空袭载荷均通过兵种的 `key`（也兼容数字 `id`）引用具体定义。

兵种采用三级语义：`unit-type` 是一级大类，`army-type` 是二级兵种类别，`army key/id` 是最终的具体兵种。例如 `armor -> tank -> de-tank`。前两级用于批量匹配克制或卡牌条件，具体 `key/id` 用于只匹配某一个单位定义。

```text
<armies legacy-combat-defaults="false">
├── <unit-types>                         一级分类表
│   └── <type key="..."/>
│
├── <army-types>                         二级分类表
│   └── <type key="..." unit-type="..."/>
│
├── <weapon-armor-rules>                 全局武器/护甲倍率表
│   └── <weapon type="...">
│       └── <armor type="..." rate="..."/>
│
└── <definitions>                        全局具体兵种表
    └── <army>
        ├── key                          唯一字符串标识，配置文件优先使用它
        ├── id                           唯一非负整数标识
        ├── unit-type                    必须引用一级分类
        ├── army-type                    必须引用二级分类，且所属一级分类一致
        ├── image                        图片资源名，不包含 .png
        ├── navy                         是否按海军处理，可选
        ├── strength / movement
        ├── minatk / maxatk
        ├── weapon-type / armor-type
        │
        └── <combat>
            ├── traits / can-occupy / ai-no-counter-bonus
            │
            ├── <attack>
            │   ├── mode / engagement / attack-cost
            │   ├── payload              空袭使用的具体兵种 key/id
            │   ├── <range>
            │   ├── <damage>             主动造成伤害的倍率
            │   └── <received-damage>    主动被攻击时承受伤害的倍率
            │
            ├── <counter>
            │   ├── inherit
            │   ├── <range>
            │   ├── <damage>             反击造成伤害的倍率
            │   └── <received-damage>    遭受反击时承受伤害的倍率
            │
            ├── <damage>                 用 phase 指定 attack/counter
            ├── <received-damage>        用 phase 指定 attack/counter
            │
            └── <result>
                ├── construction-level-degrade
                ├── construction-level-chance
                └── movement-restore-on-kill
```

`damage` 和 `received-damage` 都可按三级分类匹配：分别使用 `target-unit-type`、`target-army-type`、`target-army-id`，或对应的 `source-unit-type`、`source-army-type`、`source-army-id`。多个层级同时命中时，具体兵种优先于二级分类，二级分类优先于一级分类。

## 原版fallback特性开关

整个armydef\.xml的最上层是

```xml
<armies legacy-combat-defaults="false"> </armies>
```

其中`legacy-combat-defaults`这个字段表示是否启用原版的兵种特性fallback（比如坦克跨壕等等）

这是为了和完全没有接入我们的特性工程的xml保持一个最小化接入——我们的项目默认这个值是true，这样老的xml就完全不用修改即可接入代码。

## 定义兵种id

靠上的两片区域是这样写的：

```xml
<unit-types>
    <type key="infantry" />
    <type key="armor" />
    <type key="artillery" />
    <type key="navy" />
    <type key="transport" />
    <type key="air" />
</unit-types>

<army-types>
    <type key="infantry" unit-type="infantry" />
    <type key="panzer" unit-type="armor" />
    <type key="tank" unit-type="armor" />
    <type key="heavytank" unit-type="armor" />
    <type key="destroyer" unit-type="navy" />
    <type key="airstrike" unit-type="air" />
</army-types>
```

这里并没有真正添加一个可以上场的兵种，而是定义兵种的两级分类。比如说`armor`是装甲单位这个大类，而`panzer`、`tank`和`heavytank`是这个大类下面的具体兵种类别。

这两级分类主要用于卡牌条件和兵种克制。比如一条克制可以对整个`armor`生效，也可以只对`tank`生效，而不影响同为装甲单位的装甲车和重坦。`army-type`引用的`unit-type`必须已经在上面的`unit-types`里声明。

真正添加兵种是在下面的`definitions`区域：

```xml
<definitions>
    <army key="tank" id="4"
           unit-type="armor" army-type="tank"
           image="tank_others"
           strength="110" movement="2" minatk="2" maxatk="9">
        <combat traits="cross-entrenchment">
            <result movement-restore-on-kill="1" />
            <attack mode="0" engagement="0">
                <range shape="graph" min="0" max="100" />
            </attack>
        </combat>
    </army>

    <army key="de-tank" id="40"
           unit-type="armor" army-type="tank"
           image="tank_de"
           strength="110" movement="2" minatk="2" maxatk="9">
        <!-- combat配置略 -->
    </army>
</definitions>
```

这里的`key`和`id`才是一个具体兵种的身份，两者都不能和其他兵种重复。配置场景、卡牌和空袭payload时建议写`key`，数字`id`主要留给运行时代码和旧数据使用。id不要求连续，但是修改一个已经投入使用的id仍然可能影响引用它的旧配置。

三种常见的引用写法分别如下（注意，这里指向的都是最底下的unique的兵种身份）：

```xml
<!-- 战役或征服场景：直接在地块的army中填写兵种key -->
<army type="de-tank" level="2" cards="3" />

<!-- carddef.xml：招募一支德国坦克 -->
<effect type="draft-army" unit="de-tank" />

<!-- armydef.xml：让这个单位使用美国战斗机发起空袭 -->
<attack mode="2" payload="am-airstrike" attack-cost="1">
    <range shape="circle" min="0" radius-source="country" />
</attack>
```

`unit-type`和`army-type`分别引用上面定义的一级、二级分类，而且二者必须互相对应。比如`army-type="tank"`已经被声明为属于`armor`，那么这里就不能再写成`unit-type="infantry"`。

`image`现在直接指定兵种使用的图片名，代码会在后面补上`.png`。也就是说`image="tank_de"`读取的是`tank_de.png`。图片已经和国家解耦，所以想让匈牙利使用德国坦克时，不需要再准备一张`tank_hu.png`，直接让场景或卡牌引用`de-tank`即可。

因此，实际上目前添加一个新兵种只需：

1. 如果需要新的一级或二级分类，先在`unit-types`或`army-types`中添加；已有分类可以直接复用。
2. 在`definitions`中复制一个属性接近的`army`，为它分配唯一的`key`和`id`。
3. 修改数值、分类和`combat`配置。
4. 可选：在army图集中添加新的兵模图片，并把`image`设为对应的资源名；也可以直接复用已有图片。
5. 在场景或卡牌中引用这个新兵种的`key`。

完成以上步骤，就可以把一个新兵种加入游戏了。一个国家可以同时使用任意数量、任意来源的兵种，兵种本身不再属于某个固定国家。


## 武器-护甲类型判定

这个版本已经加入了武器-护甲类型判定

```xml
<weapon-armor-rules>
<!-- 推荐按 weapon 分组；weapon/armor 的 type 分别为 1..32 和 1..255。 -->
    <!-- 示例：武器 1 对护甲 2 造成 150% 伤害，对护甲 3 造成 80% 伤害。 -->
    <!--
    <weapon type="1">
        <armor type="2" rate="150%"/>
        <armor type="3" rate="0.8"/>
    </weapon>
    -->
    <!-- PS：可以写注释记录武器和护甲类型的数字对应的含义是什么，但是我们代码只解析数字 -->
    <!-- 旧格式 <rule weapon="1" armor="2" rate="150%"/> 仍可读取。 -->
    <!-- 在兵种属性中添加weapon-type和armor-type 即可指定护甲和武器类型-->
</weapon-armor-rules>
```

这里的案例直接摘自armydef.xml。

由于武器和护甲的克制关系是**通用的**，所以放在所有具体兵种定义之前设置。

没有涉及的特性对默认为1.0，也就是不增伤不减伤。

写法如上所示，还是比较直观的，支持百分比和小数两种写法。

那么如何指定单位的武器和护甲类型呢，请在army词条一级中加入`weapon-type`和`armor-type`。

值得一提的是，一个单位只能有一种护甲类型，但可以有**多种武器类型**——当然，代价就是武器的数量只有32，也即1到32。实际计算时，会取这些武器类型对目标护甲的最高倍率；未配置的武器-护甲组合按 1.0 处理。

不过其实对于轻量和一般量级的修改够用了（如果要再加，可以让ai帮着改一下数据类型，从int32改到64位整型）。

多种武器类型的写法类似：

```xml
<army key="special-artillery" id="58"
       unit-type="artillery" army-type="artillery"
       image="cannon_others"
       strength="50" movement="2" minatk="1" maxatk="9"
       weapon-type="1|2" armor-type="1">
```

其中分隔符可用`\t`、`|`、`,`和` `。


## 兵种特性设置

现阶段已经把原版中和固定id相关的主要兵种特性移入了armydef。未来如果继续添加机制上的能力，可能还需要同步修改ai，因此不一定会做很多。

后续还考虑吸收一些现有c版mod的兵种特性（比如c版复兴）——但这是另一个话题了。

兵种目前已经和国家解耦。`am-infantry`和`de-infantry`就是两个互相独立的兵种，关卡或卡牌想用哪个就直接引用哪个，不需要先查这个国家属于哪一套兵种组。

`unit-type`和`army-type`也不是写死的枚举。修改者可以自由添加新的一级大类和二级类别，只需要先在`unit-types`和`army-types`中声明，并保证具体兵种的两级分类互相对应。不过，新增分类本身不会自动带来战斗规则；需要克制、卡牌条件或其他特殊效果时，仍然要在对应配置中显式使用它。

### 基础属性字段

`key`: 具体兵种的字符串标识，必须唯一。场景、卡牌和payload建议使用这个值引用兵种。

`id`: 具体兵种的数字标识，必须是唯一的非负整数，不要求连续。

`unit-type`: 一级兵种大类，填写`unit-types`中已经声明的字符串key。

`army-type`: 二级兵种类别，填写`army-types`中已经声明的字符串key。该类别所属的`unit-type`必须和本兵种填写的一致。

`image`: 兵模图片的资源名，不带`.png`。这里直接指定最终图片，不会再根据国家名称拼接资源名。

`strength`: 血量

`movement`: 移动力

`minatk`: 最小攻击力

`maxatk`: 最大攻击力

`weapon-type`: \[可选字段\] 武器类型，一个部队可有多个武器类型，武器类型支持的表达方式有"1 3 4"、"1,3,4"、"1|3|4"等

`armor-type`: \[可选字段\] 护甲类型，一个部队只有一种护甲类型。

`navy`: \[可选字段\] 显式指定这个兵种是否属于海军，写作`navy="true"`或`navy="false"`。这个属性会参与海陆军判定、运输船显示以及卡牌的海军条件，不再通过兵种id判断。

### combat属性配置

#### traits支持的字段特性

`cross-entrenchment`：单位攻击后不会被战壕清空行动力

`recv_fort_second_counter`： 单位受到要塞炮地块的存活敌军的二次反击

`cannot-occupy`：单位击败敌人后不可占领

`secondary-attack`：单位可以造成二段伤害（支持解析，但暂未实装）

示例：

```xml
  <combat traits="cross-entrenchment cannot-occupy recv_fort_second_counter"/>
```

（combat是嵌套在army层级里的）

#### AI相关的combat属性
 
`ai-no-counter-bonus`: ai逻辑相关，当一个单位攻击某个目标不会受到反击时，这个单位会提高多少攻击倾向。

```xml
  <combat traits="recv_fort_second_counter" ai-no-counter-bonus="400"/>
```

#### result结果结算属性

目前只有3个字段

`construction-level-degrade`: 攻击触发城市降级的降级数量，原版作用于战列舰，值为1

`construction-level-chance`: 攻击触发城市降级的概率。

`movement-restore-on-kill`: 收割后回复的行动力数量（在代码中保证了不会超过这个兵种的行动力上限）

示例：

```xml
<combat>
  <result
      construction-level-degrade="1"
      construction-level-chance="30"
      movement-restore-on-kill="1"/>
</combat>
```

#### 可配置的攻击和反击属性

这些主要和伤害、索敌（射程）、反击判定有关

##### attack mode

目前一共有三种

实际上，attack mode主要决定攻击方式（normal attack vs 空袭）和攻击箭头（红色箭头 vs 黄色垂直箭头）

`0`: 近战，使用红色箭头，发起normal attack

`1`: 远程/袭扰（例如：忍者），使用黄色垂直箭头，发起normal attack

`2`: 空袭（或者法术/导弹，当然这些动画效果得自己做），使用黄色箭头，发起空袭

特别地，即使配置了`mode="0"`，如果下文中shape="circle"，或graph 的 max > 1000，代码也会自动将其视为远程投射火力/袭扰模式。

##### 空袭相关属性

`payload`: 指定实际负责这次空袭的兵种，填写`definitions`中某个具体兵种的`key`或`id`。这个兵种的`minatk/maxatk`用于计算空袭伤害，`image`用于选择动画中的飞机图片。也就是说，payload实际上是可以用我们自定义的任意兵种的：你可以给美国添加P40,P51，给冷战ru添加白天鹅，然后让航母/卡牌飞普通飞机或者你定义的飞机。

`attack-cost`：这个属性未来会推广到普通攻击上，但目前只用于空袭，字面意思：空袭后花费多少行动力，可以设置数值和inf（清空）

这样一来，同为航母，也可以使用不同的飞机和伤害数据。例如普通航母使用通用战斗机：

```xml
<army key="aircraftcarrier" id="9"
       unit-type="navy" army-type="aircraftcarrier"
       image="aircraftcarrier_others" navy="true"
       strength="280" movement="1" minatk="3" maxatk="8">
    <combat traits="recv_fort_second_counter cross-entrenchment">
        <attack mode="2" payload="airstrike" attack-cost="1">
            <range shape="circle" min="0"
                   radius-source="country" max-inclusive="false" />
        </attack>
    </combat>
</army>
```

美国航母则引用`am-airstrike`：

```xml
<army key="am-aircraftcarrier" id="57"
       unit-type="navy" army-type="aircraftcarrier"
       image="aircraftcarrier_others" navy="true"
       strength="280" movement="1" minatk="3" maxatk="8">
    <combat traits="recv_fort_second_counter cross-entrenchment">
        <attack mode="2" payload="am-airstrike" attack-cost="1">
            <range shape="circle" min="0"
                   radius-source="country" max-inclusive="false" />
        </attack>
    </combat>
</army>
```

这里两个航母的基础攻击力可以完全相同，但空袭最终会分别读取`airstrike`和`am-airstrike`的数据及图片。

##### range射程和打击模式

`shape`: 形状，graph是拓扑模式，circle是圆半径模式（注意，可以通过最大和最小射程来配置环形模式）。circle模式还会额外渲染攻击范围的阴影。

`min`: 类型是 uint16，范围 0～65535，最小射界，且区间必定包含这个值。如果圆半径的话，你想设置100.0f的半径，就填入1000（乘以10即可）。在拓扑模式下，这个值除以1000进行计算。其中，如果设置min为1000，则单位可以攻击到邻近敌人，设置为1001，则不能攻击邻近敌人。

`max`: 类型是 uint16，范围 0～65535，最大射界。区间是否包含这个值由`max-inclusive`决定。如果max设置为1000，只能攻击到邻近敌人，如果设置为1001，则一定可以攻击到隔1格的敌人。

`max-inclusive`: 射程范围区间是否包含最大值，比如原版的空袭范围就不包含边界，我建议只在circle模式设置这个属性。

`radius`: 别名字段，`<range radius="3000"/>`等价于`<range shape="circle" max="3000"/>`

`radius-source`：主要支持使用国家自带的机场范围作为攻击范围的最大值，比如`radius-source="country"`

这样，给出两个示例：

```xml
  <range shape="circle"
         min="0"
         radius-source="country"
         max-inclusive="false"/>

  <range shape="graph"
         min="0"
         max="2000"/>
```

此外还有一个combat的子节点`engagement`，其代表的是单位发起攻击的方式，0为抵近交战，1为原地投射火力，其作用我们稍后解释反击机制时说明

因此，完整示例有如：

```xml
<combat>
    <attack>
        <range shape="graph"
            min="0"
            max="2000"/>
        <engagement="0"/>
  </attack>
</combat>
```

###### 索敌判定逻辑

索敌范围有两类：拓扑模式和圆半径模式。

对于拓扑模式，我们将min和max除以1000并上取整，从而得到范围。

譬如，拓扑模式下设置范围为1000-2000，则为1-2，如设置为1500-2500，则为2-3。

随后我们代码中用广搜（原版的图不带权，所以不用更复杂的代码）确定索敌目标即可。

对于circle模式，我们将min和max除以10，转为浮点数设置，作为圆（环）范围的最小和最大半径，即可。

###### 反击判定逻辑

我们讨论攻击者和反击者的特性，这里我们引入一个“交战距离”的概念：任何单位只能反击交战距离在自身射程内的敌人。

怎么定义交战距离呢？如果engagement设置为0（即抵近交战模式），则交战距离就是0。

否则如果engagement设置为1（即投射火力模式）：如果攻击者是circle模式，则直接以拓扑距离\*1000（反击者为graph模式时）或者地图距离\*10（反击者为circle模式时）计算交战距离；如果攻击者是graph模式，则需要额外讨论：当反击者为circle模式，直接以地图距离\*10作为交战距离，否则当反击者为graph模式时，以$$\min(攻击者的最大攻击距离, 拓扑距离*1000)$$作为交战距离。

这样就完成了反击的判定。

##### 反击counter的配置

如果不配置，counter默认和attack一样（空袭除外）。

但是可以额外配置counter的距离：

```xml
  <counter inherit="attack">
      <range shape="graph" min="0" max="500"/>
  </counter>
```

这样的话，就用我们自己配置的range覆盖了反击范围。

特别地，使用空袭作为攻击方式的单位，反击是采用特殊规则的，其反击距离为0-1000，采用拓扑模式，当然，也可以自行覆盖range。

目前 `<counter>` 不单独解析以下属性：

- mode
- payload
- engagement
- attack-cost

也就是说，反击属性其实只涉及范围和增伤。

##### damage

主要和单位主动造成的**类型克制**有关。目标可以按前面定义的三级分类来填写：

- `target-unit-type`: 匹配一级大类，例如所有装甲单位`armor`
- `target-army-type`: 匹配二级类别，例如所有坦克`tank`
- `target-army-id`: 匹配一个具体兵种，填写兵种`key`或数字`id`

每条`damage`必须且只能填写其中一种目标。比如：

```xml
<attack mode="0" engagement="0">
    <!-- 对所有步兵类造成130%伤害 -->
    <damage target-unit-type="infantry" rate="130%" />

    <!-- 对所有坦克造成150%伤害 -->
    <damage target-army-type="tank" rate="150%" />

    <!-- 只对德国坦克造成200%伤害 -->
    <damage target-army-id="de-tank" rate="200%" />
</attack>
```

如果一个目标同时命中多级规则，只使用最具体的那条：`army-id`优先于`army-type`，`army-type`优先于`unit-type`。例如上面的`de-tank`最终使用200%，不会再和150%或130%相乘。

这个属性可以放在`attack`和`counter`词条下，分别表示主动攻击和反击造成的伤害倍率。

rate支持多种写法：

```xml
rate="130%"
rate="1.3"
rate="0.5"
rate="0%"
rate="inf"
```

当然，`damage`也可以直接放在`combat`下面。这时需要加上`phase="attack"`或`phase="counter"`表示它作用于主动攻击还是反击，但我建议还是归到对应的`attack`或者`counter`目录下，方便阅读。
