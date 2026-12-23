# 高级战术 AI 当前执行流

本文描述当前代码中的高级战术 AI（`tactical-v6`）运行方式。它是代码索引，不是未来设计方案。文件路径均相对于仓库根目录。

## 1. 一回合执行流

```text
回合开始
  -> TacticalAiController.Poll
  -> 捕获游戏状态和缓存
  -> 建立/刷新战区、集团军、集群
  -> 维护长期计划生命周期
  -> 生成短期候选提案
  -> 生成预算申请并统一分配
  -> 按提案顺序提交可执行命令批次
  -> 主线程逐条验证真实状态并执行
  -> 卡牌/招募完成后必要时立即重新规划
  -> 所有行动结束
  -> 回合结束叠兵排序和持久化
```

主要入口是 [`TacticalAiController.cs`](../WC2/Game/AI/Tactical/Runtime/TacticalAiController.cs)。它负责切片执行、异步规划结果接收、命令批次、卡牌回执、取消后重试和回合完成。规划本身由 [`TacticalPlanner.cs`](../WC2/Game/AI/Tactical/TacticalPlanner.cs) 组织。

### 1.1 状态捕获和缓存

- [`TacticalCapture.cs`](../WC2/Game/AI/Tactical/Capture/TacticalCapture.cs) 从游戏对象生成规划快照。
- [`TacticalSnapshot.cs`](../WC2/Game/AI/Tactical/State/TacticalSnapshot.cs) 是规划层主要输入。
- [`TacticalPlanningCache.cs`](../WC2/Game/AI/Tactical/Infrastructure/TacticalPlanningCache.cs) 保存拓扑、威胁和区域分析的可复用结果。
- [`TacticalTopologyIndex.cs`](../WC2/Game/AI/Tactical/Infrastructure/TacticalTopologyIndex.cs) 提供邻接、陆海连接和地理索引。
- [`TacticalThreatField.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalThreatField.cs) 和 [`TacticalThreatReverseIndex.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalThreatReverseIndex.cs) 提供威胁覆盖和反向查询。

缓存必须以状态修订号和回合号失效。它们不能代替执行阶段的真实合法性检查。

### 1.2 长期计划和短期提案

长期层由 [`TacticalCampaignPlan.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalCampaignPlan.cs)、其 `Lifecycle`、`Navigation` 和 `Influence` 分部，以及 [`TacticalLongTermPlanning.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalLongTermPlanning.cs) 负责。长期层决定计划集合、目标、进度、暂停、完成和重规划。

短期层位于 [`Planning/ShortTerm`](../WC2/Game/AI/Tactical/Planning/ShortTerm)。它把当前计划和局面转换为本回合候选提案。提案统一使用 [`TacticalProposal`](../WC2/Game/AI/Tactical/State/TacticalSnapshot.cs) 表示，可包含移动、攻击、卡牌、生产或登陆命令序列。

### 1.3 提交和执行

[`TacticalOrderBatch.cs`](../WC2/Game/AI/Tactical/Runtime/TacticalOrderBatch.cs) 在主线程逐步执行命令，并重新检查单位、费用、卡牌条件、占位和目标合法性。规划器不能假设一批命令执行后局面仍未变化。

[`TacticalDeterministicBatch.cs`](../WC2/Game/AI/Tactical/Runtime/TacticalDeterministicBatch.cs) 负责可确定的卡牌/招募批次。战斗类储备招募完成后，控制器会释放旧计划并立刻重新规划，使新增单位可以在同一回合尝试强攻。

## 2. 计划类型

计划是长期意图，不等于某一个单位动作。计划状态和生命周期见 [`AiLongTermPlan.cs`](../WC2/Game/AI/Tactical/State/AiLongTermPlan.cs) 与 [`AiLongTermLifecycle.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/AiLongTermLifecycle.cs)。当前主要计划如下。

| 计划 | 作用 | 主要代码 |
| --- | --- | --- |
| 区域进攻 | 以陆路可达的高价值敌方区域为目标，持续推进和集火 | [`TacticalOperationalPlan.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalOperationalPlan.cs)、[`TacticalFormationAdvance.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalFormationAdvance.cs) |
| 灭国 | 针对与我方直接接壤且仍可完成征服的敌方目标 | [`TacticalEliminationPlan.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalEliminationPlan.cs)、[`AiEliminationObjective.cs`](../WC2/Game/AI/Tactical/State/AiEliminationObjective.cs) |
| 扩大优势 | 在正面推进可行、存在安全陆路扩张空间时扩大控制范围 | [`TacticalAdvantageExpansion.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalAdvantageExpansion.cs)、[`TacticalExpansionRelayPlanner.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalExpansionRelayPlanner.cs) |
| 区域防守 | 防守高价值区域、桥头堡和局部威胁来源 | [`TacticalCoastalDefense.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalCoastalDefense.cs)、[`TacticalCoastalDefensePlanner.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalCoastalDefensePlanner.cs) |
| 常态守备 | 为高价值区域保留基本守备责任。它是集群的当前任务，不是永久角色 | [`TacticalForceOrganization.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalForceOrganization.cs)、[`TacticalGuardRegions.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalGuardRegions.cs) |
| 登陆/桥头堡 | 建立可持续陆战入口，持续选择登陆面，不再只锁定单点 | [`TacticalLandingVoyage.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalLandingVoyage.cs)、[`TacticalBridgeheadLifecycle.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalBridgeheadLifecycle.cs)、[`TacticalOpportunisticLandingPlanner.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalOpportunisticLandingPlanner.cs) |
| 海权 | 保护航路、清除阻挡、评估护航和近岸防守 | [`TacticalSeaControlPlan.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalSeaControlPlan.cs)、[`TacticalSeaControlPlanner.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalSeaControlPlanner.cs) |
| 空降/局部扩张 | 使用空降建立局部入口，再转入扩张生命周期 | [`TacticalAirbornePlanner.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalAirbornePlanner.cs) |
| 恢复和补给 | 选择战斗前补给、战斗中补给、自然回血和残兵后撤 | [`TacticalCombatHealing.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalCombatHealing.cs)、[`TacticalHealingGatherPlanner.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalHealingGatherPlanner.cs)、[`TacticalWoundedWithdrawalPlanner.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalWoundedWithdrawalPlanner.cs) |
| 运输和增援 | 购买运输、分批下海、护航、补充桥头堡或前线 | [`TacticalTransportPlanner.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalTransportPlanner.cs)、[`TacticalReinforcement.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalReinforcement.cs) |

其它短期计划包括火力支援、护航、港口解锁、包围、局部反击、撤退火力、经济建设和生产点前推，入口集中在 [`Planning/ShortTerm`](../WC2/Game/AI/Tactical/Planning/ShortTerm)。

## 3. 集团军、集群和指挥关系

当前集群没有固定的“登陆集群”“攻击集群”或“守备集群”角色字段。角色是当前任务的诊断结果，实际持久化的是成员、锚点、计划键、支持任务和优先级。

- 集团军和集群状态位于 [`AiForceState.cs`](../WC2/Game/AI/Tactical/State/AiForceState.cs) 和 [`TacticalCampaignState.cs`](../WC2/Game/AI/Tactical/State/TacticalCampaignState.cs)。
- 开局按有单位区域建立基础集团军，再按区域和通路合并集群，逻辑在 [`TacticalForceArmies.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalForceArmies.cs) 与 [`TacticalForceOrganization.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalForceOrganization.cs)。
- 集群拆分和重新归并由 [`TacticalForceSeparation.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalForceSeparation.cs) 处理。
- 任务分派、就近性、借调和协同分别见 [`TacticalForceTasks.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalForceTasks.cs)、[`TacticalForceLocality.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalForceLocality.cs) 和 [`TacticalForceCooperation.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalForceCooperation.cs)。

一个集群可以有主任务和支持任务。计划分派时应优先保持一个清晰的主任务，协同力量按实际需求借调。执行阶段不强制整叠移动，单位仍按真实行动力、容量、掩护和威胁分别提交。

## 4. 预算模型

预算不是各计划私有的钱包。所有计划先提交 [`TacticalFundingRequest`](../WC2/Game/AI/Tactical/State/TacticalBudget.cs)，再由 [`TacticalBudgetAllocation.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalBudgetAllocation.cs) 统一竞争国库和工业。

### 4.1 预算组成

- 即时支出。当前回合造兵、建筑、运输、攻击、补给和升级。
- 保留预算。为下回合补给线、登陆启动或观察后追加行动保留的资源。
- 应急预算。计划明确声明的后续处理额度。它仍然是预算申请的一部分，不是隐形储蓄。
- 补充兵力预算。残兵后撤或任务战力缺口出现后，同一轮重新评估并提交的招募。

预算申请的用途、条件、共享键、计划键和优先级都应显式记录。请求裁剪后不能继续执行原来的完整组合，必须使用规划器提供的另一套完整方案或重新规划。

### 4.2 优先级

[`TacticalPlanBudgetPriority.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalPlanBudgetPriority.cs) 综合区域压力、计划进展、停滞时间、难度、可行性和前线距离。靠近敌方区域的任务有温和加成，避免后方支援工作长期压过前线行动。经济计划、海权、登陆、灭国和防守都使用同一套预算竞争，不应各自私留全额资源。

## 5. 当前模型能力

### 战斗和攻击

- 单位强度、价值、范围、收割威胁和预计损失评估
- 集火目标选择、攻击后威胁比较、移动后攻击
- 战略攻击和局部反击
- 围攻、突破、港口清除和灭国条件

代码主要位于 [`TacticalUnitStrength.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalUnitStrength.cs)、[`TacticalBattleProjection.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalBattleProjection.cs)、[`TacticalAttackOpportunity.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalAttackOpportunity.cs)、[`TacticalEngagement.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalEngagement.cs) 和 [`TacticalCombatPlanner.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalCombatPlanner.cs)。

### 威胁和防护

威胁场支持静态覆盖、动态投影、反向索引、增量变化和友军单位稀释。移动与登陆使用预计伤害、可达火力、编队血量和可接受损失，而不是仅按“附近有敌人”拒绝行动。

代码位于 [`TacticalThreatAssessment.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalThreatAssessment.cs)、[`TacticalThreatProjection.cs`](../WC2/Game/AI/Tactical/Infrastructure/TacticalThreatProjection.cs)、[`TacticalThreatField.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalThreatField.cs)、[`TacticalCoverGuard.cs`](../WC2/Game/AI/Tactical/Constraints/TacticalCoverGuard.cs) 和 [`TacticalProtectionPlanner.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalProtectionPlanner.cs)。

### 寻路和时间成本

陆路移动使用真实可达规则。海路使用行动力、敌方阻挡处理、清场、占港、接岸和后续陆军到达时间估计，并保留时间接近的候选路线。航路执行前再次按真实火力和编队状态检查，失败时换路、等待增援或转海权。

代码位于 [`TacticalRules.cs`](../WC2/Game/AI/Tactical/Rules/TacticalRules.cs)、[`TacticalLandingTime.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalLandingTime.cs)、[`TacticalSeaRoutes.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalSeaRoutes.cs) 和 [`TacticalLandingClusters.cs`](../WC2/Game/AI/Tactical/State/TacticalLandingClusters.cs)。

### 登陆和海权

登陆计划从安全陆地区域和已下海陆军建立，登陆集群是计划执行期间的持续普通集群，不是战略触发器。每回合可重建登陆面，优先较浅的时间深度，并允许无主陆地、空港和港口成为候选。一个计划可以保留多个接岸方向，已完成一批登陆不会销毁后续波次。支援单位按射程、上岸收益和自身暴露风险独立判断。海权计划负责航路和护航，不替代登陆计划。

代码位于 [`TacticalLandingAccess.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalLandingAccess.cs)、[`TacticalLandingVoyage.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalLandingVoyage.cs)、[`TacticalLandingOrder.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalLandingOrder.cs)、[`TacticalMaritimeCampaign.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalMaritimeCampaign.cs) 和 [`TacticalSeaControlConstraints.cs`](../WC2/Game/AI/Tactical/Constraints/TacticalSeaControlConstraints.cs)。

陆地常态守备区的释放有独立安全门槛。守备区会计算敌方从现有陆军和可生产兵种形成常态威胁所需的最短时间。陆地按兵种移动力折算，海洋按一回合一格，生产单位加上敌方收入与造价产生的生产延迟。安全后方可降低守备预留，近期可达的高价值区域仍保留守军。最终运输命令还会复查区域威胁、预留单位、登陆出发资格和路线合法性。

相关代码位于 [`TacticalGarrison.cs`](../WC2/Game/AI/Tactical/Constraints/TacticalGarrison.cs)、[`TacticalForceOrders.cs`](../WC2/Game/AI/Tactical/Planning/LongTerm/TacticalForceOrders.cs) 和 [`TacticalLandDeparture.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalLandDeparture.cs)。

### 生产、补给和恢复

模型能比较原地造兵、先建建筑再造兵、战斗前补给、战斗中补给、自然回血和残兵后撤。生产和补给结果会重新进入计划战力评估。代码见 [`TacticalProductionOptions.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalProductionOptions.cs)、[`TacticalProcurement.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalProcurement.cs)、[`TacticalRecoveryReserve.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalRecoveryReserve.cs) 和 [`TacticalCombatRecruitment.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalCombatRecruitment.cs)。

### 性能和确定性

规划在工作线程计算，主线程只负责捕获、验证和提交。威胁场、拓扑、海路和支援名册有缓存。取消或状态修订会丢弃旧结果并重试，不应把取消误判为 AI 回合结束。相关代码见 [`AiRuntime.cs`](../WC2/Game/AI/Tactical/Runtime/AiRuntime.cs)、[`TacticalWorkBudget.cs`](../WC2/Game/AI/Tactical/Infrastructure/TacticalWorkBudget.cs) 和 [`TacticalPlanningCache.cs`](../WC2/Game/AI/Tactical/Infrastructure/TacticalPlanningCache.cs)。

## 6. 依赖的游戏能力和潜规则

AI 不应重新实现以下规则，而应通过游戏现有接口查询。

| 游戏能力 | AI 依赖内容 | 主要入口 |
| --- | --- | --- |
| 兵种数据 | 生命、骰子、射程、攻击类型、运输能力、价值和生产成本 | [`Defs.cs`](../WC2/Game/Data/Defs.cs)、[`TacticalUnitStrength.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalUnitStrength.cs) |
| 移动规则 | 陆海移动、行动力消耗、上船、下船、容量和占位 | [`TacticalRules.cs`](../WC2/Game/AI/Tactical/Rules/TacticalRules.cs)、游戏移动命令实现 |
| 战斗规则 | 伤害、反击、收割、射程、攻击后行动力和随机数消耗 | [`TacticalBattleProjection.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalBattleProjection.cs)、原版战斗结算接口 |
| 卡牌规则 | 可用性、冷却、补给轮、费用、购买后行动能力 | [`TacticalPlanner.Cards.cs`](../WC2/Game/AI/Tactical/Planning/Immediate/TacticalPlanner.Cards.cs)、[`TacticalDeterministicBatch.cs`](../WC2/Game/AI/Tactical/Runtime/TacticalDeterministicBatch.cs) |
| 建筑和生产 | 建造前置、生产点、工业消耗、招募表和建成后的即时收益 | [`TacticalProductionOptions.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalProductionOptions.cs)、[`TacticalLocalProductionCapture.cs`](../WC2/Game/AI/Tactical/Capture/TacticalLocalProductionCapture.cs) |
| 工事和回血 | 地块回血能力、工事防守效果、自然恢复和补给效果 | [`TacticalFortificationAssessment.cs`](../WC2/Game/AI/Tactical/Analysis/TacticalFortificationAssessment.cs)、[`TacticalCombatHealing.cs`](../WC2/Game/AI/Tactical/Planning/ShortTerm/TacticalCombatHealing.cs) |
| 地块和阵营 | 海陆属性、所有权、联盟、中立、邻接、港口和高价值区域 | [`TacticalSnapshot.cs`](../WC2/Game/AI/Tactical/State/TacticalSnapshot.cs)、[`TacticalTopologyIndex.cs`](../WC2/Game/AI/Tactical/Infrastructure/TacticalTopologyIndex.cs) |
| 单位实例 | 单位实例 ID、归属、叠放、运输关系和死亡后的清理 | [`CArmy.cs`](../WC2/Game/BasicElements/CArmy.cs)、[`AiForceState.cs`](../WC2/Game/AI/Tactical/State/AiForceState.cs) |

## 7. 模型偏好和配置

偏好集中在 [`Preferences`](../WC2/Game/AI/Tactical/Preferences) 和 [`Configuration`](../WC2/Game/AI/Tactical/Configuration)。常用参数包括：

- 战斗损失容忍、集火收益、敌方收割威胁权重
- 前线、区域压力、停滞和计划难度的预算权重
- 登陆航路时间容忍、接岸损失容忍、海权强度比例
- 桥头堡保持回合数、登陆面半径、登陆集群合并半径
- 补给阈值、残兵阈值、自然回血目标和后撤范围
- 集群拆分阈值、集团军合并半径、互相支援时间
- 规划节点上限、工作时间预算、缓存开关和跳过模式步数

不要在计划代码中按国家、兵种或地图地块写死偏好。新规则应优先增加配置项或能力查询，再由计划组合使用。

## 8. 当前边界和规整重点

1. 计划、集群和预算已经有统一接口，但部分旧的短期兼容规划器仍在 `Planning/Immediate` 和 `Planning/ShortTerm` 中并存。
2. 集群没有固定角色，显示层把当前主任务解释成角色，容易让“守备集群”“登陆集群”产生误解。
3. `TacticalAiController` 仍同时承担生命周期、批次执行、诊断和部分兼容逻辑，是后续规整的首要候选。
4. 登陆、海权、运输和桥头堡之间有共享分析能力，也有少量历史兼容入口，新增规则应避免再复制一套寻路或威胁判断。
5. 读档保存的是长期战役状态和实例 ID，瞬时预算授权、候选提案和缓存会在读档后重建。持久化代码见 [`AiPersistence.cs`](../WC2/Game/AI/Tactical/Persistence/AiPersistence.cs) 和 [`AiCampaignStateConverter.cs`](../WC2/Game/AI/Tactical/Persistence/AiCampaignStateConverter.cs)。

这份文档用于后续代码规整。发现实现和本文不一致时，应以当前代码和运行日志为准，并在修复后更新对应章节。
