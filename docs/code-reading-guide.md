# 本批代码阅读导航

这批包括原版风格 GUI 的 Myra XML 接入、新地图运行时、关卡编辑器、安卓文件访问和地图点位扩展。以下按运行路径阅读，比按修改时间阅读更直接。

## 关卡编辑器

1. `WC2/Game/ScenarioEditor/CEditState.cs`：进入、载入地图、地图点击／拖动、布置命令与运行时预览绑定。
2. `Model/ScenarioRuntime.cs`：实际编辑的 `CCountry`、`CArmy`、地块与开关；不依赖 GUI。
3. `Model/ScenarioDocument.cs`：XML 导入导出、撤销／重做、势力复制、驻军复制、排序与移动。`Model/FactionSettings.cs` 包含势力参数及派系／将领目录。
4. `UI/ScenarioEditorShellUI.cs`：Myra XML 组装、页签、加载／保存面板与输入路由。
5. `UI/ScenarioFactionUI.cs`、`UI/ScenarioDeploymentUI.cs`、`UI/ScenarioArmySidebarUI.cs`：势力表单、兵种目录和布置工具、驻军与 buff。
   `Deployment/ScenarioDeployment.cs` 执行布置命令；`Deployment/EditorBuffCatalog.cs` 提供可选 buff 目录。`Deployment/ScenarioBrushStroke.cs` 管笔画采样、去重和整笔撤销／取消；`Deployment/ScenarioBrush.cs` 管新旧地图圆形命中。笔刷不决定布置效果，调用方传入执行回调。
   `UI/ScenarioDeploymentPaletteUI.cs` 管地图操作区内的势力切换、横向兵种栏和高级选项；`Deployment/DeploymentPreferences.cs` 保存每种兵的默认等级、buff 与自定义排列顺序。
   `Deployment/UnitPaletteLayout.cs` 按兵模自然宽度分页，并按比例填满每页可用宽度；放兵直接使用目标地块的归属，不读取当前操作势力。
6. `Maps/EditorMapCatalog.cs`、`Maps/EditorMapAssembly.cs`：地图目录、独立资源组合、默认开关。
7. `Storage/ScenarioStorage.cs`、`Storage/ScenarioExport.cs`：本地／内置关卡列表、外部导入、ZIP 导出和平台桥接。

以上相对路径均以 `WC2/Game/ScenarioEditor/` 为根。`CEditState.cs` 保留在根目录作为入口，`Depr/` 保留历史参考。子目录用于组织职责，命名空间保持原样；界面布局 XML 仍位于 `WC2/assets/ui/`。`UI/ScenarioEditorUI.cs` 是保留的早期界面实现，当前入口使用 `ScenarioEditorShellUI`。

编辑只修改内存中的运行时对象；显式保存时序列化。地图拓扑、点位、属性和链接仍独立引用。具体行为见 `scenario-deployment.md`。

## GUI 与原版绘制

- `WC2/Engine/GUI/MyraXml/`：Myra 布局／输入与原版绘制的适配。先读 `NativeBoundView.cs`、`RoutedLegacyButton.cs` 和 `HostPointerInput.cs`。
- `WC2/assets/ui/*.xmmp`：手机／平板菜单布局与编辑器布局。
- `WC2/Game/GUI/Depr/`：迁移前的原版参考；不是新的入口。
- `WC2/Game/ScenarioEditor/Depr/`：编辑器和序列化改造前的文本备份，不参与编译。
- `WC2/tests/`：实际界面操作脚本；`WC2/Host/*SelfTest.cs`：数据与运行时检查。

## 新地图运行时

- `WC2/assets/maps/catalog.xml`：可选地图套件与默认开关。
- `d-day.*`、`d-day-detailed.*`：两套具名地图资源；各自的 `.xml` 是资源入口。
- `WC2/Game/MapRuntime/SceneMap.cs`：地图资源组装和场景坐标接口。
- `MapPresentation.cs`：兵模、旗帜、城市属性、地名、建筑与工事点位。
- `MapRenderer.cs`、`MapDecoration.cs`、`MapRiverStroke.cs`、`MapLabelLayout.cs`：几何、装饰、河流与地名显示。
- `WC2/Game/MapScene/CSceneDocumentMap.cs`、`CAreaPresentation.cs`：将新地图接入原版场景和单位／旗帜／建筑渲染。
- `WC2/Game/GameStages/BattleXmlWriter.cs`：关卡编辑器与原游戏共用的 XML 序列化及开关 BIN 写入。

`tools/map/board-editor/` 是网页地编；与应用内的关卡编辑器分开。地图布置点位的编辑／生成主要在 `board-presentation.js`、`presentation-ui.js` 中。

## 安卓与素材

- `WC2.Android/MainActivity.ScenarioStorage.cs`：文件夹持久授权、读写检查、外部 XML／BIN／ZIP 选择。
- `MainActivity.ScenarioExport.cs`：系统 ZIP 导出选择器及回调。
- `WC2.Android/MainActivity.cs` 在创建游戏前设置 `RenderOnUIThread = false`：MonoGame 默认值为 true，不关闭会让更新／渲染阻塞 Android 输入线程。触摸仍由 Activity 入队，再在游戏线程处理。
- `WC2.Android/MainActivity.Responsiveness.cs`：前台 UI 心跳与游戏阶段诊断。发布包不支持 `adb run-as`，因此诊断记录写入应用外部专属文件目录的 `responsiveness.log`，可用 `adb pull /sdcard/Android/data/com.wc2remake_pie.csharp/files/responsiveness.log` 提取，无需全盘存储权限。
- `WC2/assets/ui/scenario-editor/`：游戏实际使用的编辑器图标与背景。
- `tools/ui/`：UI 素材及将领头像生成脚本；生成说明见该目录 README。
- `docs/commander-assets.md`：将领定义、头像图集与引用说明。

## 不提交的本地内容

`materials/` 是原始素材；`tools/test/` 是地编工程；`tools/map/review/`、`docs/map-preview/` 是生成结果与检查截图。它们保留在本地并由 `.gitignore` 排除。编译产物、APK、缓存、临时目录也不提交。

地图网格 `.mesh.bin` 和地块开关 `.enable.bin` 是运行必需资产，不属于应忽略的编译产物。
