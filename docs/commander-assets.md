# 新增将领资源

原版将领通过两张独立表注册：

- `WC2/assets/commanderdef.xml`：`name` 为引用 ID，`country` 为派系名称；`rank` 为军衔，`infantry / airforce / artillery / armour / navy / honour` 为六类能力。
- `WC2/assets/generalphotos.xml`：将引用 ID 对应到大头像，`w / h / refx` 使用逻辑尺寸。高清资源文件为 `@2x.webp`。

这批注册的 ID 是 `Bradley`、`Eisenhower`、`Kluge`、`Rundstedt`、`Simonds`，派系分别是 `am`、`am`、`de`、`de`、`ca`。军衔暂用 10，六类能力均为 0，占位等待作者调整。编辑器直接读取这两张表，无需另增将领名单。

原始头像保留于 `materials/`。执行 `python tools/ui/import-commander-portraits.py` 可以重建高清头像、`generalphotos.xml` 中这五项的尺寸，以及 `general_extra_hd.xml/.webp` 小头像图集。脚本不修改能力表。

小图集通过原版 `GUIManager.LoadTextureRes` 加载，提供 `general_*.png`（税收、战败等面板）和 `match_general_*.png` 名称，兼容原有资源查询；大头像供对话和编辑器将领选择使用。
