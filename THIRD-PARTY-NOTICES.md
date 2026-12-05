# 第三方素材与组件

本仓代码采用 [Apache License 2.0](LICENSE)，并保留 [NOTICE](NOTICE)。以下内容不属于 Apache 2.0 授权范围，各自遵循其原始许可。

## 音乐

| 项 | 内容 |
|---|---|
| 曲名 | Parisian |
| 作者 | Kevin MacLeod（[incompetech.com](https://incompetech.com/music/royalty-free/)） |
| 授权 | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) |
| 文件 | `src/Tiisu.App/Assets/bgm/lobby.wav`（44.1 kHz / 立体声 / 41.45 s） |
| 修改 | 音量 -5 dB、作为菜单 BGM 循环播放 |

随仓库分发，需保留以上署名。主菜单底部提供可点击署名，指向作者音乐库与许可证全文。

## 音效与语音

`src/Tiisu.App/Assets/sounds/` 与 `src/Tiisu.App/Assets/voices/` 全部由本仓
`tools/Tiisu.AudioGen` 程序合成（正弦/噪声与 TTS），不含第三方录音素材。

## 第三方库

| 组件 | 版本 | 许可 | 用途 |
|---|---|---|---|
| [NAudio](https://github.com/naudio/NAudio) | 2.2.1 | MIT | 音频混音与播放（BGM + 音效） |
| NAudio.Asio / Core / Midi / Wasapi / WinForms / WinMM | 2.2.1 | MIT | NAudio 传递依赖 |
| HarfBuzzSharp / NativeAssets.Win32 | 14.2.1.301 | MIT | SkiaSharp.HarfBuzz 传递依赖 |
| OpenTK / OpenTK.GLControl | 4.8.2 / 4.0.1 | MIT | OpenGL 窗口与控件 |
| GLFW（OpenTK.redist.glfw） | 3.3.8.39 | Zlib/libpng | 窗口/输入原生库 |
| YogaSharp.Core / SkiaSharp.Views.Desktop.Common | 1.0.6 / 4.153.1 | MIT | 布局/桌面控件传递依赖 |
| [SkiaSharp](https://github.com/mono/SkiaSharp)（含 NativeAssets.Win32 / Views.WindowsForms / HarfBuzz） | 4.153.1 | MIT | 2D 绘制与牌面渲染 |
| [YogaSharp.Layout](https://github.com/RaZeR-RaY/YogaSharp) | 1.0.6 | MIT | 牌桌 Flex 布局 |
| [.NET](https://github.com/dotnet/runtime)（含 Windows Desktop Runtime） | 10 | MIT | 运行时与 WinForms |
| [xUnit](https://xunit.net/) / xunit.runner.visualstudio | 2.9.3 / 3.1.4 | Apache-2.0 | 测试（仅开发） |
| [Microsoft.NET.Test.Sdk](https://github.com/microsoft/vstest) / coverlet.collector | 17.14.1 / 6.0.4 | MIT | 测试（仅开发） |
| [System.Speech](https://github.com/dotnet/runtime) | 9.0.0 | MIT | `Tiisu.AudioGen` 语音合成 |


## 牌面素材

| 来源 | 版本/提交 | 许可 | 用途 |
|---|---|---|---|
| [lietxia/mahjong_graphic](https://github.com/lietxia/mahjong_graphic) | 3e27580 (2023-05-14) | 自定义自由许可：可商用、可修改、可再分发，无署名要求 | 牌面矢量素材；本项目重排为 `Assets/tiles.png` |

许可证全文：`src/Tiisu.App/Assets/licenses/TILES-LICENSE.txt`

## 字体

| 组件 | 版本 | 许可 | 用途 |
|---|---|---|---|
| [文渊圆体 WenYuan Rounded SC](https://github.com/takushun-wu/WenYuanFonts) | v1.110 | SIL OFL 1.1 | 默认界面圆体；完整字体，URO + Ext-A 全覆盖 |
| [霞鹜新晰黑＋ LXGW Neo XiHei Plus](https://github.com/lxgw/LxgwNeoXiHei) | v1.309 | IPA Font License 1.0 | 可选界面黑体；完整字体，URO + Ext-A 全覆盖 |

- 文件：`src/Tiisu.App/Assets/fonts/WenYuanRoundedSCVF.ttf`、`src/Tiisu.App/Assets/fonts/LXGWNeoXiHeiPlus.ttf`
- 许可证全文：`src/Tiisu.App/Assets/fonts/LICENSE-WenYuan.md`、`src/Tiisu.App/Assets/fonts/LICENSE-LXGWNeoXiHei.md`
- 未修改字形；分发时保留本声明与各自许可证。
- 覆盖口径：两款字体均覆盖 GB18030-2022 实现级别 1 的 URO + Ext-A 共 27,584 个汉字；级别 2 新增的 196 个字仍需用官方测试样本逐字复核后才能宣称完全合规。
