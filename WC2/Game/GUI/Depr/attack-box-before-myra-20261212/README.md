# 攻击确认框迁移备份

`GUIAttackBox.cs.txt` 为迁移前的运行版本；`GUIAttackBox.pending-myra.cs.txt` 为战斗对照期间暂停的中间稿。两者不参与编译，保留供查证。

当前运行实现为 `GUI/InGame/GUIAttackBox.cs`：使用 `NativeBoundView` 承接 Myra 布局、命中和按压状态，原版按钮只作为分离的皮肤／事件身份，由该视图负责释放。

确认框打开时移到撤回按钮上方；撤回按钮不会在每帧重新抢占顶层。仍使用所有 Myra 界面原有的弹窗输入门控，没有添加跳过上层控件的例外。

确认／取消只隐藏这个常驻窗口，供下一次攻击复用。退出关卡时 `CGameState.OnExit()` 通过 `GUIManager.FreeAllChild()` 销毁：Myra 视图释放桌面与输入队列，再释放分离的按钮皮肤；旗帜和底板仅借用共享图集。撤回按钮单独持有其底板纹理的一次引用，在自身 `Dispose()` 中归还，重复释放会被保护。

布局文件为 `assets/ui/attack-confirmation-phone.xmmp` 与 `attack-confirmation-tablet.xmmp`，包含按钮、双方旗帜、兵模锚点和底板内 VS 区域。VS 图案仍属于原版底板素材，调整该区域只是调整箭头的定位参考。

`AttackConfirmationArrows.cs` 根据攻击方的 attack 配置和防守方的 counter 配置绘制方向；是否显示防守箭头调用实战与 AI 共用的 `CombatCounterRules.CanCounter()`。拓扑距离在指定攻击对象时计算一次，不在逐帧渲染时遍历整图。

箭头样式只看对应配置的 `mode`，与地图箭头／四棱锥一致，不根据 `engagementMode` 判断抛射。artillery 的 `mode=0, engagement=1` 仍使用平射红箭头。两条红箭头均在 VS 下方，进攻方在上、反击方在下；抛射／空袭保持上方斜向黄色箭头。素材直接使用原版 `arrow_red.png` 和 `arrow_yellow.png`，只建立独立的 sprite 状态并借用图集纹理，不修改地图使用的共享 sprite 或重复加载纹理。

验证入口：`--test-attack-preview` 验证近战、远程／渗透、空袭、反击范围、要塞和无随机副作用；`tests/attack_box.txt` 在隔离 Playground 中执行真实渲染与 Myra 按钮输入检查并保存截图。
