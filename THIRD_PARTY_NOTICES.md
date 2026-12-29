# Third-party notices

## 牌序玉简 / 换牌概率推演

`overlay/EdgeDrawer.cs` 的贴边收纳与停靠状态机改编自
[Airexplosion/yixianpai-drawpredict](https://github.com/Airexplosion/yixianpai-drawpredict)。
其 MIT 许可见 `licenses/drawpredict-LICENSE.txt`：

> MIT License · Copyright (c) 2026 Airexplosion

## Microsoft Edge WebView2

发布包中的 WebView2 运行库文件按 Microsoft 的许可分发。许可和 notice 见
`licenses/WebView2-LICENSE.txt`、`licenses/WebView2-NOTICE.txt`。

## 内置求解核与战斗数据

1.0.3 起，发布包自带 `native/YxBattleSimBundled.dll` 及
`data/playadvisor_battle_config.json`、`data/playadvisor_card_effects.json`。
这些文件使用独立路径，不再在运行时读取 `com.yx.canju` 的文件。
游戏数据及相关权利归原权利方。
