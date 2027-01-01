# 构建

需要 Windows x64、.NET Framework 4.x、.NET 8 SDK、WebView2 SDK，以及
[yixianpai-mod-sdk](https://github.com/Airexplosion/yixianpai-mod-sdk)（含生成好的 `refs/`）。
游戏引用、SDK 引用和 WebView2 文件不随本仓库分发。

在仓库根目录运行：

```powershell
.\overlay\build.ps1 `
  -Manager "<YxModManager 目录>" `
  -Game "<弈仙牌游戏目录>" `
  -Dotnet "<dotnet.exe>" `
  -CscHost "<dotnet.exe>" `
  -FxVersion "8.0.16" `
  -Unity "<游戏 Unity Managed 目录>" `
  -Sdk "<yixianpai-mod-sdk 仓库根目录>" `
  -WebViewSdk "<WebView2 SDK 目录>" `
  -Zig "<zig.exe>" `
  -LicenseDir ".\licenses"
```

`-Unity` 指向包含 `netstandard.dll` 和 UnityEngine 程序集的引用目录；`-CscHost` 与 `-Dotnet`
可指向同一个 dotnet。`-Zig` 用来从 `overlay/launch.c` 编译 `native/DamageDrawer.dll`；
已有该 DLL 时也可用 `-ExistingDrawer <dll>` 替代 `-Zig`。

构建脚本会用 `yx-patch check` 检查插件，输出到 `overlay/out/<id>/`，并生成
`dist/<id>-<version>.zip`（ZIP 内顶层是 `<id>/` 文件夹，其下是 `manifest.json`）。ID、版本号和文件名取自
`overlay/manifest.json`。

`overlay/generate_cards.py` 仅用于从同版战斗配置重新生成 `assets/cards.json`；正常构建直接使用仓库里已有的文件。

公开版 1.0.3 起，`overlay/bundled/` 中的求解核与战斗数据会一起打入发布包；1.0.4 只使用其中的 `predict` 验算接口，不带公开的候选搜索编排或摆牌执行代码：

- `YxBattleSimBundled.dll` → `bundled/native/YxBattleSimBundled.dll`
- `playadvisor_battle_config.json` → `bundled/data/battle_config.json`
- `playadvisor_card_effects.json` → `bundled/data/card_effects.json`

构建脚本会拒绝把 `native/YxBattleSim.dll`、`data/battle_config.json`、
`data/card_effects.json` 这三个旧 canju 路径打进本 MOD。
