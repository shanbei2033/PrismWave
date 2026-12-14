<div align="center">
  <h1>PrismWave</h1>
  <img src="assets/logo.png" alt="logo" width="128">
  <br>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPLv3-blue" alt="License"></a>
  <a href="https://github.com/shanbei2033/PrismWave/releases"><img src="https://img.shields.io/badge/release-v2.2.0-blue" alt="Release"></a>
  <a href="https://dotnet.microsoft.com"><img src="https://img.shields.io/badge/.NET-10-blue" alt=".NET"></a>
  <a href="https://avaloniaui.net"><img src="https://img.shields.io/badge/Avalonia-11-blueviolet" alt="Avalonia"></a>
</div>

[English README](./README.md)

PrismWave 是一款基于 **Avalonia 11 + Skia 和 .NET 10** 的跨平台音乐播放器，当前面向 Windows。
支持真实本地曲库管理、在线推荐、沉浸式全屏歌词舞台、DSD HiFi 播放；服务层抽离为 UI 无关的 `PrismWave.Core`，可跨 UI 框架复用。

## 开发版 2.3.0（尚未发布）

后续开发只在 [`main`](https://github.com/shanbei2033/PrismWave/tree/main) 上进行。旧版 WinUI 3 的历史可通过 [`v1.1.2`](https://github.com/shanbei2033/PrismWave/tree/v1.1.2) 查看。

- 库页将搜索和常用操作放在同一行，播放全部会按当前筛选结果建立队列。
- 我的歌单和艺术家改用卡片浏览。歌单按首曲封面取色生成渐变封面。合作歌曲会分别归入各位艺术家，照片可自动匹配、在线搜索或从本地导入。
- 右键重命名专辑会更新本地曲目的专辑标签。在线曲目仅更新本机曲库记录。

## 功能

- 本地音乐库扫描与文件夹管理（TagLib# 元数据、封面回退）
- 在线优先启动：应用启动后直接进入首页，首次打开默认启用在线模式
- 在线首页：TOP100 今日趋势、应用内刷新推荐、新专辑、热门歌曲，以及本地/在线统一搜索
  - 节目单与推荐由 [prismwave-hits](https://github.com/shanbei2033/prismwave-hits) 仓库生成
- 音乐库 / 专辑 / 艺术家 / 我最爱 视图，支持拖拽排序与右键上下文菜单
- 底部播放栏 + 沉浸式全屏播放页，自绘歌词舞台（平滑滚动、非活动行模糊景深、卡拉OK逐字揭示、手动浏览自动回位）
- 歌词：本地歌词、在线自动匹配、在线搜索与缓存、逐字歌词、QQ QRC 解码、网易云 YRC
- 播放队列，支持拖拽排序与在线音源按需恢复
- 播放模式：列表循环、单曲循环、随机播放
- 音频输出模式：兼容模式、WASAPI 共享、WASAPI 独占（libmpv）
- HITS 广播模式：基于节目单的在线播放，10 个音源 provider，封面与歌词缓存，预加载
- 在线歌曲可从搜索页和首页添加到库与收藏
- 开发者模式：实时播放日志窗口与本地日志文件

## 技术栈

- Avalonia 11 + FluentAvalonia（UI）
- Skia（自绘：歌词舞台、封面圆角）
- C# / .NET 10
- CommunityToolkit.Mvvm
- PrismWave.Core — UI 无关的共享服务层（音频、歌词、在线 provider、持久化）
- libmpv，支持 WASAPI 共享 / 独占路由
- TagLib# 本地元数据读取

## 项目结构

```text
PrismWave/
  src/PrismWave.Core/       UI 无关的共享服务与 ViewModel
  src/PrismWave.Avalonia/   Avalonia UI 应用（主线）
  src/PrismWave.WinUI/      旧版 WinUI 3 应用（对照）
  tests/                    Core 与 Avalonia UI 回归测试
  native/                   原生库（libmpv、BASS/DSD）
  tools/                    构建工具
```

## 运行

```powershell
git checkout main
dotnet run --project src/PrismWave.Avalonia/PrismWave.Avalonia.csproj
```

## 构建与测试

```powershell
git checkout main
dotnet build src/PrismWave.Avalonia/PrismWave.Avalonia.csproj
dotnet test tests/PrismWave.WinUI.Tests/PrismWave.WinUI.Tests.csproj
dotnet test tests/PrismWave.Avalonia.Tests/PrismWave.Avalonia.Tests.csproj
```

## 最新正式版 v2.2.0（Avalonia 版）

2.2.0 在首页新增「为你推荐」和「每日专辑」。全屏播放时，当前歌词保持清晰，封面随鼠标移动轻微倾斜。搜索结果分批显示，加载时只在列表底部显示一组音波。修复咪咕和 Audius 封面加载问题，以及推荐区和音乐库中多首歌曲同时高亮的问题。

下载请前往 [v2.2.0 Release 页面](https://github.com/shanbei2033/PrismWave/releases/tag/v2.2.0)。
Windows x64 安装器内置 .NET 10 运行时与音频组件，沿用 1.x 安装标识以支持覆盖升级。
完整改动请查看[版本说明](docs/releases/v2.2.0.md)。

## 本地打包

本地打包需要 .NET 10 SDK 与 Inno Setup 6。

```powershell
.\tools\build_installer.ps1
```

脚本读取项目版本。当前 `main` 的安装器与 SHA-256 校验文件会输出到 `artifacts/release-v2.3.0/`。

## 音频说明

播放后端直接使用 libmpv，支持 WASAPI 路由。

Windows 下可用的输出模式：

- 兼容模式
- WASAPI 共享
- WASAPI 独占

## 鸣谢

- [QQMusicDecoder](https://github.com/WXRIW/QQMusicDecoder)：帮助确认了 QQ `QRC` 逐字歌词的处理链路，尤其是歌词内容在解析前所需的解密与解压步骤。
- [LDDC](https://github.com/chenmozhijin/LDDC)：为逐字歌词 / 同步歌词的格式细节、解析容错和边界情况处理提供了很有价值的参考。

## 许可证

GPL-3.0
