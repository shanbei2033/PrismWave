<div align="center">
  <h1>PrismWave</h1>
  <img src="assets/logo.png" alt="logo" width="128">
  <br>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPLv3-blue" alt="License"></a>
  <a href="https://github.com/shanbei2033/PrismWave/releases"><img src="https://img.shields.io/badge/release-v2.7.1-blue" alt="Release"></a>
  <a href="https://dotnet.microsoft.com"><img src="https://img.shields.io/badge/.NET-10-blue" alt=".NET"></a>
  <a href="https://avaloniaui.net"><img src="https://img.shields.io/badge/Avalonia-11-blueviolet" alt="Avalonia"></a>
</div>

[English README](./README.md)

PrismWave 是一款基于 **Avalonia 11 + Skia 和 .NET 10** 的跨平台音乐播放器，当前面向 Windows。
支持真实本地曲库管理、在线推荐、沉浸式全屏歌词舞台、DSD HiFi 播放；服务层抽离为 UI 无关的 `PrismWave.Core`，可跨 UI 框架复用。

## 2.7.1 更新

后续开发只在 [`main`](https://github.com/shanbei2033/PrismWave/tree/main) 上进行，桌面端仅维护 Avalonia 主力版。旧版 WinUI 3 的历史可通过 [`v1.1.2`](https://github.com/shanbei2033/PrismWave/tree/v1.1.2) 查看。

- **fix**：升级 `UpdateService` 公开跳转兜底链路，当 `api.github.com` 遇到 `HTTP 403` 限流时自动通过官方下载域名读取 `.sha256` 摘要与补丁体积（`HEAD` + `Range` 双兜底 + 严格域名/文件名/SHA-256 校验），让共享代理环境下应用内一键增量更新 100% 稳定可用。

### 2.7.0 更新回顾

- **feat**：新增 Navidrome / Subsonic（OpenSubsonic v1.16.1）远程音乐库接入与完整自动元数据补齐；重对齐 FullPlay 歌名/播放键中轴、改为弹出式音量浮层并新增基于 `libmpv` 实时探测的无高光模糊音质标签；将 HITS 电台升级为 `PRISM-RADIO-V1` 四频道云端优先架构、逐帧 `HITS` 进场动画与 FullPlay 同源三态界面（真实流光背景、无边界融于流光的胶囊频道与渐隐节目单、原地全屏滚动歌词与实时音质标签）；升级单份通用增量补丁为应用内 `/UPDATE` 与手动双击双模式，支持跨小版本/大版本升级、废弃文件清理与原子回滚。
- **fix**：HITS 电台严格锁定直播槽位不连跳并补接 LX 备用音源、210s 占位时长放宽、跨语言别名/专辑兜底与单候选超时预算，修复进页未自动开播与封面音符叠影；新增 GDStudio 全局并发限流与跨模块共享 429 熔断；首页趋势升级为 `cdn.jsdelivr.net` + `fastly.jsdelivr.net` 0ms 双 CDN 竞速，自动封面升级为 iTunes + 网易云 + QQ 三路并发竞速与海外失效封面救援；隐藏首页右侧垂直滚动条并保留其余页面滚动条。

### 2.6.0 更新回顾

- **feat**：升级高清封面归一化（`ArtworkUrlNormalizer`）、防缩略图磁盘缓存校验与 Apple iTunes 目录识别；接入双语逐字歌词（双规范 TTML 中文译文、AMLL Static / LunaBeat / Zennmn 社区词库、酷狗公开 LRC、外语歌词译文回填、8 项逐音源歌词开关与网易云手动粘贴 `MUSIC_U` 登录）；首页「今日趋势」升级为多封面 GPU SkSL 流光背景，在线/本地专辑详情页统一为顶部居中大封面渐进模糊头与简洁序号列表，底部播放栏新增方向感知切歌动画，并新增下一曲与 HITS 后台预缓存及通透 FullPlay 歌词/队列叠加层。
- **fix**：修复 QQ 音乐 QRC 小端非标准 3DES 解密与 `shc6`/`shc` 批量搜索接口，拦截网易云 / GDStudio / 音频缓存中的 30 秒 VIP 试听并隔离 VIP 缓存键与 429 冷却，修复 `CoverService` 优先下载缩略图及歌词解析异常，并修复开启浮动播放栏时右键菜单、二级「我的歌单」子菜单与弹出菜单底部多出空白的问题（`DockInset`）。

### 2.5.4 更新回顾

- **feat**：全屏播放页与 HITS 电台流光背景改用 GPU SkSL 原生着色，配合硬件圆角裁剪、全屏稳态遮挡剔除与 30 Hz 稳态流光节拍，大幅降低播放时 CPU 占用；重做浮动播放栏展开/收起及变形动画，毛玻璃与阴影全程连贯无跳变。
- **fix**：修复歌单敏感请求头过滤、曲库扫描并发覆盖、设备切换打断缓冲、重复曲目队列同步、在线音频缓存校验及本地/在线收藏混排等稳定性问题。

### 2.5.3 更新回顾

- 全屏播放页的歌词在上、下和右侧边缘平滑模糊淡出。长句向左滚动时，移出画面的文字也会渐隐，静止时保留完整的行首。
- 滚动或拖动浏览歌词时，各行文字变清晰。点击歌词即可跳转，停止操作 4 秒后自动回到当前播放行。
- 流光背景色彩更鲜明，封面翻转时图案延伸至侧边，播放控件采用半透明底色。

### 2.5.2 更新回顾

- 优化全屏播放页专辑封面的翻转动效，移除转场及悬停阴影，侧转时显示连续圆角实体侧边，并保持快速反向和窗口重排后的平滑落位。
- 播放栏与 FullPlay 共用的播放和暂停图标边缘更加圆滑。

### 2.5.1 更新回顾

- 修复覆盖安装后开启均衡器可能导致本地和在线歌曲都无法播放的问题。WASAPI 共享、独占和兼容模式均使用随应用提供的播放引擎，无需手动删除旧文件。

### 2.5.0 更新回顾

- 「设置 → 播放」和全屏播放页共用十段均衡器，内置六种预设，支持保存和分享自定义预设。
- 在「设置 → 基本」中开启浮动播放栏，收起后将鼠标移开再移回窗口底边即可唤出。
- 全屏播放背景从封面提取六种颜色，像水流一样交融。HITS 电台加快节目单加载，背景随音乐强弱律动。
- 可自行选歌测试备用音源。在线播放中断时自动尝试其他可用线路，并尽量从中断处继续播放。
- 修复播放时切换输出设备可能闪退的问题。Windows 安装版新增增量更新支持。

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

## 最新正式版 v2.7.1（Avalonia 版）

下载请前往 [v2.7.1 Release 页面](https://github.com/shanbei2033/PrismWave/releases/tag/v2.7.1)。
Windows x64 完整安装包（`PrismWave-Setup-2.7.1.exe`）内置 .NET 10 运行时与音频组件，沿用 1.x 安装标识以支持覆盖升级。
每次发版均提供**单份全版本通用增量补丁 `PrismWave-Patch-2.7.1.exe`**（以 `2.5.0` 为运行时基线，兼容 `2.5.0`–`2.7.0` 任意已安装 Windows x64 版本直接升级；`2.7.1` 起即便遇到 `api.github.com` 403 限流也能在软件内稳定一键识别并增量更新，同时支持手动下载后直接双击升级、跨小/大版本清理废弃文件与原子回滚）。首次安装或从 `2.4.0` 及更早版本升级，请下载完整安装包。
完整改动请查看[版本说明](docs/releases/v2.7.1.md)。

## 本地打包

本地打包需要 .NET 10 SDK 与 Inno Setup 6。

```powershell
.\tools\build_installer.ps1
```

脚本读取项目版本，将完整安装包、适用于各兼容版本的单份通用增量补丁（`PrismWave-Patch-<版本号>.exe`）和校验文件输出到 `artifacts/release-v<版本号>/`。请保留原始发布文件，按[发布流程](docs/qa/2026-12-16-performance-updates.md#后续发布)核对发布附件。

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
