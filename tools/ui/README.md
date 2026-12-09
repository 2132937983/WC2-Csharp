# UI 与头像资源生成

从仓库根目录执行这些 Python 脚本，需要 Pillow。运行游戏直接使用已经生成并提交的资源，不要求安装 Python，也不依赖 `materials/`。

| 脚本 | 输出 |
|---|---|
| `build-editor-ribbons.py` | 复用原版卡牌绶带纹理，生成编辑器三类绶带 |
| `build-editor-country-icon.py` | 从原版策略图标提取旗帜，去除圆形底座 |
| `build-editor-map-icon.py` | 地图小图标 |
| `build-editor-toggle-icon.py` | 笔记本／笔的编辑器按钮及按压版本 |
| `build-editor-caption-and-frame.py` | 主菜单“编辑器”栅格文字及提示框，文字生成需要 Windows 微软雅黑字体 |
| `import-commander-portraits.py` | 从本地 `materials/` 重建五名将领的大头像和小图集，不修改能力值 |

UI 图片位于 `WC2/assets/ui/scenario-editor/`；将领头像和图集沿用原版加载约定位于 `WC2/assets/`。来源记录见 `editor-icons.sources.json`，将领表结构见 `docs/commander-assets.md`。

原始素材不纳入提交；缺少它们只影响重新生成，不影响已提交资源的正常加载。
