# 依赖与代码参考

[项目首页](../README.md)

本页列出主项目、子模块和测试项目的主要依赖。更新依赖时，请以各项目文件及 [Git 子模块配置](../.gitmodules)为准。

## 源码及项目引用

| 项目 | 用途及说明 | 许可证 |
| --- | --- | --- |
| [HyPlayer.NeteaseProvider](https://github.com/HyPlayer/HyPlayer.NeteaseProvider) | 网易云音乐服务与 API。API 实现源自 [NeteaseCloudMusicApi](https://github.com/wwh1004/NeteaseCloudMusicApi) | MIT |
| [HyPlayer.PlayCore](https://github.com/HyPlayer/HyPlayer.PlayCore) | 播放核心及抽象 | MIT |
| [HyPlayer.Frieren](https://github.com/HyPlayer/HyPlayer.Frieren) | UWP 控件、通知及辅助代码，部分代码源自 Windows Community Toolkit | MIT |
| `HyPlayer.UWP.Chopin` | 本仓库中的播放实现项目 | GPL-3.0（本仓库） |
| [Kawazu](https://github.com/HyPlayer/Kawazu)（源自 [Cutano/Kawazu](https://github.com/Cutano/Kawazu)） | 日文分词 | MIT |
| [Impressionist](https://github.com/Storyteller-Studios/Impressionist) | 图像取色与量化 | MIT |
| [ObservableCollections](https://github.com/Cysharp/ObservableCollections) | 采用 [HyPlayer 维护的子模块](https://github.com/HyPlayer/ObservableCollections)，支持 UWP XAML、CsWinRT 和增量加载 | MIT |
| `Microsoft.Gaming.XboxGameBar.Projection` | 本仓库中的 Game Bar SDK CsWinRT 投影项目 | 本仓库代码为 GPL-3.0。SDK 使用 Microsoft Software License Terms |

## 应用及运行时 NuGet 依赖

| 项目 | 版本 | 许可证 |
| --- | --- | --- |
| [ALRC](https://github.com/kengwang/ALRC)（`ALRC.Abstraction`、`ALRC.Converters`） | 1.3.0 / 1.3.2 | CC0-1.0 |
| [AsyncAwaitBestPractices](https://github.com/brminnick/AsyncAwaitBestPractices) | 10.0.0 | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | 8.4.2 | MIT |
| [Windows Community Toolkit](https://github.com/CommunityToolkit/Windows)（Animations、Behaviors、Collections 源码适配、Controls、Converters、Extensions、Helpers、Media） | 8.2.251219 / `main` 源码适配 | MIT |
| [CommunityToolkit Labs UWP TitleBar](https://github.com/CommunityToolkit/Labs-Windows) | 0.1.251217-build.2433 | MIT |
| [ComputeSharp](https://github.com/Sergio0694/ComputeSharp)（`ComputeSharp.D2D1.Uwp`） | 3.2.0 | MIT |
| [Depository](https://github.com/kengwang/Depository)（含 Abstraction、DependencyInjection 扩展） | 4.0.1 | MIT |
| [StringSimilarity.NET](https://github.com/feature23/StringSimilarity.NET) | 7.0.1 | MIT |
| [LibNMeCab](https://github.com/komutan/NMeCab) | 0.10.2 | GPL-2.0-or-later OR LGPL-2.1-or-later |
| [.NET](https://github.com/dotnet/dotnet)（`System.Text.Json`） | 10.0.11 | MIT |
| [Windows UI Library](https://github.com/microsoft/microsoft-ui-xaml) | 2.8.7 | Microsoft Software License Terms |
| [XAML Behaviors for UWP](https://github.com/microsoft/XamlBehaviors) | 3.0.1 | MIT |
| [Microsoft Game Bar SDK](https://www.xbox.com/pc-gaming) / [CsWinRT](https://github.com/microsoft/CsWinRT) | 7.3.2607010 / 2.3.1 | Microsoft Software License Terms / MIT |
| [Polly](https://github.com/App-vNext/Polly) | 8.7.0 | BSD-3-Clause |
| [QRCoder](https://github.com/Shane32/QRCoder) | 1.8.0 | MIT |
| [TagLibSharp](https://github.com/mono/taglib-sharp) | 2.3.0 | LGPL-2.1-only |
| [Vanara](https://github.com/dahall/vanara)（`Vanara.Core`） | 5.0.7 | MIT |

## 构建与测试依赖

| 项目 | 版本 | 许可证 |
| --- | --- | --- |
| [Microsoft Windows SDK Build Tools](https://www.nuget.org/packages/Microsoft.Windows.SDK.BuildTools) | 10.0.28000.2526 | Microsoft Windows SDK License |
| [T4.Build](https://github.com/jgiannuzzi/T4.Build) | 0.2.5 | Apache-2.0 |
| [TUnit](https://github.com/thomhurst/TUnit) | 1.65.0 | MIT |
| [AwesomeAssertions](https://github.com/AwesomeAssertions/AwesomeAssertions) | 9.5.0 | Apache-2.0 |

> 如有遗漏或许可协议使用不当，请提交 Issue 或 Pull Request。
>
> If any of the licenses are not being used correctly, please submit a new issue.

## 代码参考

* NLyric [wwh1004/NLyric](https://github.com/wwh1004/NLyric)
* ncmdump [anonymous5l/ncmdump-gui](https://github.com/anonymous5l/ncmdump-gui)
