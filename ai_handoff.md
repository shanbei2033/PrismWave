# PrismWave AI 接手文档

更新于 2026-12-22（`main`，已发布版本 2.7.1）

**语言要求：接手 AI 必须全程使用中文与用户沟通。**

## 长期要求：每次修完 Bug 都要启动最新构建版

**用户于 2026-12-20 明确要求：每次修完 Bug，都必须主动启动包含本次修复的最新 Avalonia 构建版，无需等待用户再次提出。** 此要求同样适用于 Core、后台逻辑和非界面修复，优先于下方历史记录。

完成构建和相关回归后，通过终端启动本次构建生成的程序，核对进程路径、PID 和主窗口响应。**交付时保留最新窗口运行，方便用户直接体验，除非用户明确要求关闭。** 若验证后又修改了源码，须重新构建并启动更新后的版本。构建或启动失败时应排查并如实说明，不能用旧安装版、旧进程或仅有的测试结果代替。

## 长期要求：发版格式规范与全版本通用增量更新包（2026-12-22 生效）

**用户于 2026-12-22 明确要求，后续每次正式发版均必须严格遵循以下两条规范：**

1. **GitHub Release 固定写作格式**：
   - 版本说明文件同步保存为 `docs/releases/vX.Y.Z.md`，GitHub Release 标题统一为 `PrismWave X.Y.Z`，Tag 为 `vX.Y.Z`。
   - 正文结构严格沿用历史版本格式：首行一句话总览（`- 发布 PrismWave X.Y.Z，...`）→ `### feat`（新功能条目）→ `### fix`（问题修复与体验优化条目）→ `### 安装与更新`（说明单份全版本通用增量补丁与完整安装包用法），中英文 README 同步更新版本号与更新摘要。
2. **每版必打“每个历史版本都能用”的通用增量更新包**：
   - 必须通过 `.\tools\build_installer.ps1 -Version X.Y.Z` 打包完整安装包 `PrismWave-Setup-X.Y.Z.exe` 及**单份全版本通用增量补丁 `PrismWave-Patch-X.Y.Z.exe`**（以 `2.5.0` 为运行时基线，自动扫描 `artifacts/release-v2.5.0/` 起直至上一正式版的全部历史 `payload-win-x64/`，包含所有变更与新增文件并清理废弃文件、支持失败原子回滚，同时兼容应用内 `/UPDATE` 一键更新与手动双击升级，确保 `2.5.0+` 每一个已安装版本都能用同一份小体积增量包直接升级，跨小版本与跨大版本均适用）。
   - 发布后必须执行 `.\tools\sync_release_assets.ps1 -Version X.Y.Z -Upload` 完成 4 份核心附件（Setup + Patch 及各自 `.sha256`）上传与远端 SHA-256 一致性核验；严禁覆盖或删除任何历史版本的 `artifacts/release-v*/payload-win-x64/` 原始基线目录。

## 2026-12-22 · PrismWave 2.7.1 发布（修复 GitHub API 403 限流导致软件内检测不到增量补丁）

本轮基于 `2.7.0`（`173b90fc`）根治共享代理/中国大陆出口 IP 下 `api.github.com` 返回 `HTTP 403` 时软件内检测不到增量更新包的缺陷，版本号统一至 `2.7.1`（[版本说明](docs/releases/v2.7.1.md)）。

- **403 限流免疫的增量补丁兜底发现（`UpdateService.cs`、`UpdateService.Patch.cs`、`UpdateServiceTests.cs`）**：
  - 当 `api.github.com` 返回 `HTTP 403` 或不可达并回退至 `https://github.com/shanbei2033/PrismWave/releases/latest` 获取最新版本号 `v{version}` 后，自动通过官方下载域名（不消耗 API 配额）按「单份通用补丁 `PrismWave-Patch-{version}.exe` → 旧格式 `PrismWave-Patch-{current}-{version}.exe`」顺序拉取 93 字节 `.sha256` 校验文件与精确字节长度（`HEAD` + `Range: bytes=0-0` 双兜底，严格校验受信任 GitHub HTTPS 域名、单行文件名精确匹配、64 位十六进制 SHA-256 与 128 MiB 上限），同时补全 `DownloadUrl`；实网模拟 `api.github.com` 403 验证已成功解析真实 `v2.7.0` 补丁及精确 SHA-256。
- **构建与全量回归（`2.7.1`）**：Avalonia `2.7.1` 非增量 Release 构建 **0 警告、0 错误**；Core（`PrismWave.WinUI.Tests`）**1,007/1,007**、Avalonia（`PrismWave.Avalonia.Tests`）**540/540**，合计 **1,547/1,547 全部通过**（0 失败、0 跳过、0 警告）。
- **GitHub Release `v2.7.1` 与产物（`artifacts/release-v2.7.1/`，含 4 份通用核心附件 + 10 份 `2.5.0–2.5.4` 旧命名桥接补丁附件，合计 14 附件）**：
  - Release 页面：`https://github.com/shanbei2033/PrismWave/releases/tag/v2.7.1`
  - 完整安装包 `PrismWave-Setup-2.7.1.exe`：**67,487,789 字节**（约 64.36 MiB），SHA-256 `937166F3BBCAD09B6F30F8B78190AFB58C33725D4BBFAD44B254DA25D823AA46`
  - 单份全版本通用增量补丁 `PrismWave-Patch-2.7.1.exe`（基线 `2.5.0`，扫描 `2.5.0–2.7.0` 全部 **7 份历史基线**，5 覆盖文件 + 228 运行时校验 + 0 废弃移除）：**3,094,464 字节**（约 2.95 MiB），SHA-256 `20888C33F2DB86BCE39E2CC5AB3E834F5E196BD8CC8BFCC6FEC63E374B3AD460`
  - 另附 `PrismWave-Patch-2.5.0-2.7.1.exe` 至 `PrismWave-Patch-2.5.4-2.7.1.exe` 及各自 `.sha256`（每份 ~2.95 MiB），兼顾未升级过通用更新架构的 `2.5.0–2.5.4` 老客户端。
- **最新运行体验入口**：`F:\Project\PrismWave\src\PrismWave.Avalonia\bin\Release\net10.0\PrismWave.Avalonia.exe`（`FileVersion 2.7.1.0`，发版交付时按文首要求保留最新构建窗口运行并核验主窗口 `PrismWave` 与 `Responding = True`）。

## 2026-12-22 · PrismWave 2.7.0 发布（Navidrome 远程音乐库、FullPlay 音质标签与对齐重塑、HITS 电台 2.0 云端流光三态重构、大陆网络/封面加速与通用增量更新升级）

本轮基于 `2.6.0` 完整落地 Navidrome / Subsonic 协议接入、FullPlay 布局居中与实时音质标签、HITS 电台 `PRISM-RADIO-V1` 云端曲库与 FullPlay 同源三态无边界流光重塑、大陆弱网与封面四项同源底层修复、首页隐藏滚动条以及全版本通用增量补丁双模式升级，版本号统一至 `2.7.0`（[版本说明](docs/releases/v2.7.0.md)）。保留所有本地未跟踪的 `artifacts/`、`pics/`、`.tmp/`、`website/` 与本地材料。

### 1. Navidrome / Subsonic（OpenSubsonic v1.16.1）远程音乐库接入
- 新增 `Models/NavidromeModels.cs`、`Services/Contracts/INavidromeService.cs`、`Services/Implementations/NavidromeService.cs`、`ViewModels/Settings/NavidromeSettingsViewModel.cs` 与 `Views/Library/Dialogs/NavidromeServerDialog.cs`，并打通 `LibraryService`、`PlaybackService`、`OnlinePlaybackResolver`、`OnlineAudioCache`、`CoverService`、`LyricsService`、`ArtistPhotoService`、`RemoteCoverStore`（自定义 `subsonic-cover` 协议与动态签名解析）。
- 支持多服务器管理、实时曲库扫描同步与在线流式播放，与本地/在线曲库完全无缝融合；经本机官方 `navidrome.exe 0.65.0` 沙盒 + 5 首完全无标签音频实测，5/5 完整触发自动元数据补齐（高清封面、歌手/专辑识别、双语逐字歌词与歌手头像）。

### 2. FullPlay 布局对齐、弹出音量与 `libmpv` 实时音质标签
- 重排 `FullPlayPage.axaml(.cs)` 左列播放控制为对称 3-1-3 网格（`*,Auto,Auto,Auto,*`），将歌名、歌手与居中圆形播放暂停键严格锁死在同一竖直中轴；音量条收纳为 `FullPlayVolumeButton` 触发的悬浮弹窗并支持滚轮调节。
- 新增 `Models/AudioQualityModels.cs`、`MpvPlaybackEngine.ReadAudioQuality()` 与零高光哑光模糊亚克力控件 `Controls/Playback/AudioQualityBadge.cs`（严禁加高光/外发光，点击原地横向平滑展开，仅展示音频规格与实时码率，切歌与点击外部自动收起）。

### 3. HITS 电台 2.0：云端曲库同步、FullPlay 同源三态无边界流光 UI 与音源补强
- **云端优先 + 本地缓存 + 内置兜底（`PrismRadioCatalogEngine.cs`、`HitsService.cs`、内置 `Resources/radio-catalog-v1.json`）**：启动 0ms 同步读取 `%LocalAppData%\PrismWave\radio\radio-catalog-v1.json`（缺失回退内置兜底库），后台 6 小时 TTL 竞速 3 条 CDN 同步 `shanbei2033/prismwave-hits` 的 `radio/radio-catalog-v1.json`，严格校验后原子落盘并线程安全热替换（播放中保护当前曲目不被中途掐断）。
- **逐帧 `HITS` 进场动画与 FullPlay 同源三态界面（`Controls/HitsIntro.cs`、`Views/Hits/HitsStatusPage.axaml(.cs)`、`StableCoverImage.cs`）**：
  - 保留 `H` 左入、`TS` 右入、玫瑰红 `I` 顶落拼合 `HITS` 再划走的进场动画；主界面全面对齐经典 FullPlay，复用 `FullPlayBackdrop` 动态流光背景、`CoverTiltPresenter`、`AudioQualityBadge` 与弹出音量条，删除封面下方频道说明小字，彻底清除页内所有 `ToolTip` 浮窗，并新增 `StableCoverImage.HasArtwork` 杜绝封面占位音符叠影。
  - **三态交互**：默认居中大封面 + 右边缘无边框圆润胶囊 `<` 箭头（`CornerRadius="19"`）；点击滑出 **方案 A 无边界融于流光**的右侧节目单（顶部去重 `FM` 的半透明分段胶囊 4 频道切换 + 无横线留白列表 + 上下 `OpacityMask` 羽化渐隐 + 隐藏滚动条 + 最右缘无边框 `>` 箭头，主舞台平滑左移绝不遮挡）；点击音量右侧歌词按钮原地缩小左移封面与控件并在右侧展开只读 `LyricsStage`（歌词态自动收起并禁用节目单）。
- **严格直播槽位与高命中音源补强（`HitsStatusViewModel.cs`、`HitsStatusViewModel.Fallback.cs`、`OnlineProviderTrackModel.cs`、`OnlineProviderService.cs`、`PlaybackService.HitsSession.cs`、`PlaybackViewModel.cs`）**：
  - 彻底移除自动连跳逻辑，无可用音源时严格停留在实时直播槽位并提示「当前曲目暂无可用音源」+ 手动「重试」按钮，时段自然结束后自动切入下一首。
  - 补接 `BackupSources`（LX / JSON 备用源）并发竞速、为云端 94 首 `live-*` `210s` 占位时长曲目放宽完整录音校验（`75s..600s`，仍严拒 30s 试听）、规范化弯引号与剥离 `(feat. ...)`/无害重制版标签、解析网易云 `ar[].tns`/`al.tns` 跨语言别名并新增 Stage 3 专辑+歌手兜底与钢琴/伴奏版拦截、为单候选设置 6.5s 独立超时预算；接入 `IUiDispatcher` 根除进页 UI 线程竞态未自动开播问题，并在 HITS 会话中同步实时刷新 `libmpv` 音质。

### 4. 大陆弱网加速、封面三源并发、首页细节与通用增量更新升级
- **GDStudio 全局共享熔断（`Infrastructure/GdStudioCircuitGuard.cs`、`OnlineProviderService.cs`、`LyricsService.cs`）**：音源与歌词共享全局并发上限（2）与 `429` 冷却熔断器，触发 429 立即短路让位给国内直连与备用音源。
- **首页趋势三 CDN 竞速 & 隐藏滚动条（`SampleOnlineHomeService.cs`、`HomePage.axaml`）**：补齐 `fastly.jsdelivr.net`，改为 0ms 双 CDN 竞速 + 300ms 延迟 `raw.githubusercontent.com` 兜底；仅隐藏首页右侧垂直滚动条并对齐左右对称留白（滚轮正常滚动，其他页面保持滚动条）。
- **封面大陆三源并发与海外失效救援（`ICoverService.cs`、`CoverService.cs`、`RemoteCoverStore.cs`、`HomeViewModel.cs`）**：自动封面升级为 iTunes + 网易云 + QQ 音乐 `<= 2.6s` 并行竞速（含网易云跨语言别名与专辑兜底，海外慢源移出主链路）；电台封面 4 并发可重试加载；首页遇到海外失效/慢图床封面自动触发大陆高清封面救援。
- **通用增量补丁双模式升级（`tools/setup.iss`、`update.iss`、`patch.iss`、`build_patch.ps1`、`UpdateService*.cs`）**：为已发布 `v2.6.0` 补齐 `2.5.0–2.5.4 → 2.6.0` 桥接补丁后，进一步升级单份通用补丁支持应用内 `/UPDATE` 与手动双击双模式、跨小/大版本升级、旧版废弃文件清理与失败原子回滚。

### 5. 构建回归、发布产物与运行入口
- **构建与全量回归（`2.7.0`）**：Avalonia `2.7.0` 非增量 Release 构建 **0 警告、0 错误**；Core（`PrismWave.WinUI.Tests`）**998/998**、Avalonia（`PrismWave.Avalonia.Tests`）**540/540**，合计 **1,538/1,538 全部通过**（0 失败、0 跳过、0 警告）。
- **GitHub Release `v2.7.0` 与产物（`artifacts/release-v2.7.0/`，恒定 4 附件）**：
  - Release 页面：`https://github.com/shanbei2033/PrismWave/releases/tag/v2.7.0`
  - 完整安装包 `PrismWave-Setup-2.7.0.exe`：**67,476,502 字节**（约 64.35 MiB），SHA-256 `B70B5C1082015A44E6D13594DD87EA7634AC98B3908EE4E64CF7E84FA9D386B7`
  - 单份全版本通用增量补丁 `PrismWave-Patch-2.7.0.exe`（基线 `2.5.0`，扫描 `2.5.0–2.6.0` 全部 **6 份历史基线**，含 **5 个覆盖文件** `PrismWave.Avalonia.deps.json` / `PrismWave.Avalonia.dll` / `PrismWave.Avalonia.exe` / `PrismWave.Avalonia.runtimeconfig.json` / `PrismWave.Core.dll`、**228 项共享运行时校验**与 **0 项废弃移除**）：**3,093,681 字节**（约 2.95 MiB，远低于 128 MiB 上限），SHA-256 `B87C79CF990E7AA3587698E7836277443C8281A26D75E6D79D40066663C93C49`
- **最新运行体验入口**：`F:\Project\PrismWave\src\PrismWave.Avalonia\bin\Release\net10.0\PrismWave.Avalonia.exe`（`FileVersion 2.7.0.0`，发版交付时按文首要求保留最新构建窗口运行并核验主窗口 `PrismWave` 与 `Responding = True`）。

## 2026-12-21 · PrismWave 2.6.0 发布（移动端核心能力同步、Avalonia 视觉动效升级、右键菜单修复与单份通用补丁首版）

> **重要产品决策（2026-12-21 生效）**：桌面端自本轮起**仅维护 Avalonia 主力版，不再维护 WinUI 3**（Phase A–E 期间已完成最后一次基础共享/兼容同步，后续桌面端功能开发、视觉优化与缺陷修复均只面向 `PrismWave.Core` + `PrismWave.Avalonia`）。

本轮基于 `a7014564` 合并移动端 `v0.2.0-beta.4` 全量核心能力同步（Phase A–E）、Avalonia 三项视觉与切歌动效升级、浮动播放栏右键菜单底部空白根因修复，以及单份全版本通用增量补丁首次正式发布，版本号统一至 `2.6.0`（[版本说明](docs/releases/v2.6.0.md)）。保留所有本地未跟踪的 `artifacts/`、`pics/`、`.tmp/`、`website/` 与本地材料。

### 1. 移动端 `v0.2.0-beta.4` 核心能力同步（Phase A–E）

- **Phase A · 基础设施与模型（`PrismWave.Core`）**：新增 `Infrastructure/ArtworkUrlNormalizer.cs`（覆盖 `mzstatic`/`126.net`/`y.gtimg.cn`/`deezer`/`dzcdn`/`kugou`/`kuwo` 规则且严守签名 URL 安全边界）、`Infrastructure/ChineseScriptNormalizer.cs`（纯托管繁转简且保护日文假名）、`Infrastructure/HostCooldownGuard.cs`（180s 单飞探测冷却，404/取消不触发）、`Infrastructure/Lyrics/LyricsTextMatcher.cs`（37 个版本词边界匹配与 `IsRichWordHit`）；`Models/LyricsModels.cs` 增加 `Translation`/`TranslationLyrics` 字段，`Models/SettingsModels.cs` 增加 8 项逐音源歌词开关（`Amll`/`LunaBeat`/`Zennmn`/`NetEase`/`Qq`/`Kugou`/`LrcLib`/`GdStudio`）。
- **Phase B · 高清封面与 Apple iTunes 目录**：新增 `Services/Implementations/ItunesCatalogService.cs`（多区竞速、繁转简打分、Top-6 Apple Music ID、中文本地化与 128 条单飞 LRU）；修复 `CoverService.cs` 优先拉取原图而非缩略图并接入 `ArtworkUrlNormalizer`；`src/PrismWave.Avalonia/Controls/Media/RemoteCoverStore.cs`、`CoverBitmapCache.cs`、`StableCoverImage.cs` 实现 `<600px` 缩略图后台零闪烁高清重拉、安全魔数校验与内存缓存联动失效。
- **Phase C · 双语逐字歌词与社区词库**：新增 `Services/Implementations/CommunityTtmlLyricsClient.cs`（AMLL Static jsDelivr / LunaBeat TTML Hub / Zennmn 社区词库、HTTPS 白名单、体积上限与 7 天原子缓存，User-Agent 动态读取 `ApplicationVersion.Current`）；升级 `AmllTtmlParser.cs` 支持行内 `x-translation` 与 `<itunes:translations>` 双规范中文译文；修复 `QqQrcDecoder.cs` 为小端非标准 3DES + 有界 Zlib 尾部裁剪解压；升级 `LyricsService.cs` 接入酷狗公开 LRC、O(L+T) 译文回填、8 项开关与网易云 `text/plain`/JSON 制作人员/QQ 版权噪音过滤。
- **Phase D · 在线音源、音频缓存、预缓存与 HITS 直播体验**：升级 `OnlineProviderService.cs`（QQ 迁至 `shc6`/`shc` 与批量 `POST musicu.fcg`、网易云 `POST player/url/v1` `freeTrialInfo` 30 秒 VIP 试听拦截、GDStudio 试听过滤、播放/元数据 429 冷却分离）；升级 `OnlineAudioCache.cs`（音频魔数校验、30 秒试听拒绝入缓存与 VIP 缓存键隔离）；升级 `PlaybackService.cs` 与 `HitsService.cs`/`HitsStatusViewModel*.cs` 支持下一曲与 HITS 下一首后台预缓存、HITS 直播大陆优先直通与 FullPlay 真实播放进度/禁用拖拽/隐藏模式键。
- **Phase E · 桌面 UI 双语歌词、通透 FullPlay 与设置页升级**：`LyricsLinePresenter.cs`、`LyricsStage.cs` 渲染双语译文行；`FullPlayPage.axaml(.cs)` 保持歌词/队列通透流光无黑幕遮罩，HITS 直播期间展示真实进度并禁用拖拽/隐藏模式键；`SettingsPage.axaml(.cs)` 与 `SettingsViewModel.cs` 新增 8 项歌词源独立开关、「10段EQ / EQ」命名与网易云手动粘贴 `MUSIC_U` 登录（`OnlineAccountService.cs` / `OnlineAccountSettingsViewModel.cs`）。

### 2. Avalonia 桌面端视觉与动效升级

- **首页「今日趋势」多封面流光背景（`Controls/Home/TrendingFlowBackdrop.cs`、`TrendingBanner.axaml(.cs)`）**：联合当前趋势榜单多张封面提取 WCAG 亮度钳位 6 色调色板，桌面 GPU 走 Skia M88 SkSL 原生流光着色、软件渲染走引用计数 CPU 回退，遵循 30 Hz VSync 稳态节拍与遮挡/最小化自动暂停，次按钮升级为半透明玻璃态 `Button.trendingGlass`。
- **在线/本地专辑详情页统一居中大封面渐进模糊头（`Controls/Media/AlbumHeroBackdrop.cs`、`Views/Home/AlbumDetailPage.axaml(.cs)`、`Views/Library/LocalAlbumDetailPage.axaml(.cs)`）**：采用居中裁切 `FocusY = 0.50`、三档离 UI 线程预计算渐进模糊无缝过渡至 `PrismBackgroundBrush`、`EffectiveLuminance = max(average, P90 blurWash)` 高亮/黑白分屏封面 WCAG >= 4.5:1 保护与 `A → B → A` 竞态清理；恢复简洁原生曲目列表并保留在线页 `01`/`02` 曲目序号（去除每行重复小封面）。
- **底部播放栏方向感知切歌动画（`Controls/Playback/PlayerBarTrackTransition.cs`、`BottomPlayerBar.axaml(.cs)`）**：基于队列相对方向驱动双层零闪空封面滑入/交叉淡化、歌名/歌手错峰位移、快速连切打断重置、秒播加载圈防抖以及浮动栏柔和微光过渡。

### 3. 右键菜单与二级子菜单底部空白根因修复

- **根因（`Controls/Playback/DockInset.cs` 与 `Views/Shell/ShellPage.axaml:51-56`）**：开启浮动播放栏后 `PageTransitionHost.docked ScrollViewer` 后代选择器沿 Avalonia **逻辑树**渗透到从页面内打开的所有弹出菜单（右键 `ContextMenu`、二级 `我的歌单 >` 子菜单与 `FAMenuFlyout`），而弹出层视觉树独立位于 `PopupRoot` / `OverlayLayer` 中导致原有 `FindAncestorOfType<ScrollViewer>()` 未命中，`DockInset.Apply` 向菜单 `ItemsPresenter` 注入了 `+118 DIP`（1.25× DPI 下约 `147.5 px`）底部空白。
- **修复**：在 `DockInset.cs` 新增 `IsExcluded(ScrollViewer)` 排除 `PopupRoot`、`IPopupHost`、`OverlayLayer`、`ContextMenu`、`MenuBase`、`MenuItem`、`MenuFlyoutPresenter`、`FAMenuFlyoutPresenter`、`FlyoutPresenter`、`ContentDialog`（含 `TemplatedParent` 与视觉祖先）并确保 `Loaded`/`Unloaded` 订阅幂等；保留页面主 `ScrollViewer` 的 `+118 DIP` 浮动栏安全留白。新增 `tests/PrismWave.Avalonia.Tests/TrackContextMenuLayoutTests.cs`（9 项回归用例，覆盖 Mac Dark / Platinum Light、无全局 `FluentTheme` 生产主题、二级子菜单、`FAMenuFlyout` 与运行期开关浮动栏）。

### 4. 代码审查、构建回归与发布产物

- **多轮深度代码审查**：Phase A–E、视觉动效升级（含 Skia M88 CPU SkVM 崩溃防护与居中 `FocusY = 0.50` / P90 亮度保护）与右键菜单修复均已通过多轮代码审查与修复闭环。
- **构建与全量回归**：Avalonia `2.6.0` 非增量 Release 构建 **0 警告、0 错误**；Core（`PrismWave.WinUI.Tests`）**884/884**、Avalonia（`PrismWave.Avalonia.Tests`）**491/491**，合计 **1,375/1,375 全部通过**（0 失败、0 跳过、0 警告）。
- **GitHub Release `v2.6.0` 与单份通用增量补丁产物（`artifacts/release-v2.6.0/`，恒定 4 附件，无按小版本拆分补丁）**：
  - Release 页面：`https://github.com/shanbei2033/PrismWave/releases/tag/v2.6.0`
  - 完整安装包 `PrismWave-Setup-2.6.0.exe`：**67,365,191 字节**（约 64.24 MiB），SHA-256 `65DE8BAC8A34CD782958614AA14B81B7921653E6DEF94A8F1308A8DAE379FD28`
  - 单份通用增量补丁 `PrismWave-Patch-2.6.0.exe`（基线 `2.5.0`，扫描 `2.5.0–2.5.4` 全部 5 份历史基线，含 **5 个覆盖文件** `PrismWave.Avalonia.deps.json` / `PrismWave.Avalonia.dll` / `PrismWave.Avalonia.exe` / `PrismWave.Avalonia.runtimeconfig.json` / `PrismWave.Core.dll` 与 **228 项共享运行时校验**）：**2,973,446 字节**（约 2.84 MiB，远低于 128 MiB 上限），SHA-256 `129486F1903D0683D6867A14EBA6BB09852159AA79835B1B2445AB058166D81F`
- **最新运行体验入口**：`F:\Project\PrismWave\src\PrismWave.Avalonia\bin\Release\net10.0\PrismWave.Avalonia.exe`（`FileVersion 2.6.0.0`，发版交付时按文首要求保留最新构建窗口运行并核验主窗口 `PrismWave` 与 `Responding = True`）。

## 2026-12-20 · 单一通用增量补丁架构升级（已提交，自下一版生效）

用户决定告别“每增加一个历史版本就多打一份补丁”的 `O(N)` 模式，改为**每次发版只打包 1 份通用增量补丁 `PrismWave-Patch-<目标版本>.exe`**（加 `.sha256` + 完整安装包与 `.sha256`，每版恒定 4 个附件）：

- **客户端（`UpdateService.cs`、`UpdateService.Patch.cs`）**：优先匹配单份通用补丁 `PrismWave-Patch-{version}.exe`（校验官方 URL、≤128 MiB 体积与 SHA-256 摘要），同时向下兼容旧格式 `PrismWave-Patch-{CurrentVersion}-{version}.exe`。
- **打包与安装器（`tools/setup.iss`、`tools/update.iss`、`tools/patch.iss`、`tools/build_patch.ps1`、`tools/build_installer.ps1`、`tools/sync_release_assets.ps1`）**：
  - `build_installer.ps1` 默认对比自运行底座基线（`2.5.0`）起所有归档版本，将跨版本不变的共享运行时（约 228 个 `.NET 10 / Avalonia / SkiaSharp / libmpv` 文件）通过 `CheckRuntimeFile` 做 SHA-256 校验，仅将业务主程序与曾变动文件（如 5 个核心文件，约 2.87 MiB）打入 `PrismWave-Patch-<版本>.exe` 并以 `CheckOverlayFile` 执行实时备份、覆盖、失败回滚与目标校验；注册表版本检查放宽为 `>= PatchMinVersion (2.5.0)` 且 `< Target`。
  - `sync_release_assets.ps1` 默认核验并上传 4 个附件（完整包 + 单份通用补丁及各自 `.sha256`）；核验旧版（如 `v2.5.4`）时可用 `-LegacyPatches`。
- **验证与兼容性说明**：已对 `v2.5.4` 真实 payload 演练 `.\tools\build_installer.ps1 -Version 2.5.4 -UniversalPatch`，Inno Setup 6 一次编译成功（5 个覆盖文件 + 228 项运行时校验）；更新相关测试 46/46 通过（Core 全量 752/752）。**注意**：已发布的 `v2.5.0–v2.5.4` 客户端仍按旧命名查找补丁，已发布的 `v2.5.4` Release 已包含全部 4 份旧格式补丁；自升级至包含本改动的新版本（`v2.5.5+`）后，后续迭代将全程仅需 1 份通用增量补丁。

## 2026-12-20 · PrismWave 2.5.4 发布（转场流畅度、浮动栏连贯动效、流光 GPU 加速与代码审查修复）

本轮基于 `de65b00c` 合并当日“主线代码审查与修复”以及转场/浮动栏/流光 GPU 与整机性能优化，统一版本号至 `2.5.4` 并发布 GitHub Release `v2.5.4`（[版本说明](docs/releases/v2.5.4.md)，自本版起按 `feat` / `fix` 分类；含完整安装包及 `2.5.0 / 2.5.1 / 2.5.2 / 2.5.3 → 2.5.4` 全部直达增量补丁与 SHA-256 校验，位于 `artifacts/release-v2.5.4/`）。保留所有本地未跟踪的 `artifacts/`、`pics/`、`.tmp/` 与网站材料。

### 1. FullPlay 封面翻转冷启动卡顿 & 浮动播放栏连贯动效

- **FullPlay 封面翻转（`SharedCoverLayer.cs`、`FullPlayPage.axaml.cs`、`MainWindow.axaml.cs`）**：`ArtworkPair.Create` 改用 `ArrayPool<byte>.Shared` 消除 LOH 分配；背面着色器通过水平镜像矩阵直接复用正面图像，省去第二次 420×420 绘制；侧壁厚度纹理从双位图 + 万次 `GetPixel`/`SetPixel` 改为 `frontSurface.PeekPixels()` + `ArrayPool<uint>` + `Span<uint>.Fill`；预计算 16 步圆角三角表并复用 `[ThreadStatic]` 缓冲；启动就绪后后台预热 `SharedCoverLayer.WarmUp()` 与 `FullPlayColorField.WarmUp()`。`FullPlayPage.BeginEntranceTransition` 将歌词全量布局和流光持续重绘延后到 `FullPlayOverlay.TransitionTask` 完成后执行，避免 600 ms 翻转中途卡顿（保留首帧封面底色与独立 280 ms 兜底）。
- **浮动播放栏开合与设置变形（`AnimatedReveal.cs`、`ShellPage.axaml(.cs)`、`BottomPlayerBar.axaml(.cs)`、`DockGlass.cs`、新增 `DockShadow.cs`）**：
  - `AnimatedReveal` 新增可选 `CohesiveDockMotion`（仅用于 `PlayerReveal`，不改 `FullPlayOverlay`/`QueueOverlay`/`LyricsToolActions` 原有曲线）：展开 340 ms 轻快起手柔缓落位、收起 240 ms 平滑离场不生硬刹停、反向打断按剩余距离平方根缩放时长、缩放与几何进度绑定。
  - `DockIndicator` 移除二值 `IsVisible` 显隐跳变，改由 `PlayerReveal.VisualProgressChanged` 连续驱动透明度、宽度缩放与位移交接。
  - `DockGlass` 新增引用计数 `BackdropCache`（跨 `InvalidateVisual` 复用 GPU 模糊结果）与过渡期冻结机制 `SetTransitionFreeze`（设备坐标屏幕锚定 UV 采样，开合/横向变形期间零每帧截屏模糊、零横向挤压、零动画末跳帧）；新增半分辨率缓存阴影控件 `DockShadow` 替代无缓存 `BoxShadow`。
  - 消除 `DockProgress` 变形期间每帧改写 `ContentHost.Margin` 触发的全页重排，升级为 320 ms `SplineEasing(.22, 1, .36, 1)`，并在 `0 < progress < 1` 期间连续插值底色、边框、阴影透明度与收起按钮宽度。

### 2. 整机 CPU / 内存优化与 FullPlay 流光 GPU 加速

- **流光 GPU SkSL 着色器（`FullPlayColorField.cs`、`FullPlayBackdrop.cs`）**：桌面 GPU 环境（`lease.GrContext != null`）下，`WaterFlow` 与 HITS `Radio` 改为 `SKRuntimeEffect`（Skia M88 SkSL）直接在 GPU 以窗口原生分辨率着色，96×96 模糊封面通过引用计数 `RetainedBackdropTexture` 每切歌仅上传一次，单帧 CPU 录制耗时实测 **0.033 ms**，消除稳态每帧线程池调度、CPU 逐像素循环与 `RgbaF16` 纹理反复上传销毁；Headless/软件渲染自动回退原有离 UI 线程 CPU 路径（并保留 64px 采样优化、硬件 `(Half)` 与 `[ThreadStatic]` 复用，CPU `CreateFrame` 单帧 `1.370 → 0.481 ms`，`-64.9%`）。
- **窗口根圆角硬件裁剪与全屏遮挡剔除（`MainWindow.axaml`、`ShellPage.axaml.cs`）**：`WindowSurface` 由自定义 `RoundedSurface`（每帧全屏 `StreamGeometry` `ClipPath` 蒙版）改回原生 `Border` + `CornerRadius="12" ClipToBounds="True"`，直走 Avalonia `CompositionBorderVisual` 的 `Canvas.ClipRoundRect` 硬件快速路径；`FullPlayOverlay` 进场落稳后将底层 `Nav` 和 `PlayerLayer` 的 `Opacity` 置为 `0`（命中 `ServerCompositionVisual.Render` 首行早退且保留实时布局边界），退场前同步立即恢复为 `1`。
- **稳态慢速流光 30 Hz VSync 对齐节拍（`FullPlayBackdrop.cs`）**：稳态低频流光（周期 14.6–23.3 秒，33 ms 内单像素色变 `< 1.2/255`）按 33 ms 休眠后对齐下一次 `RequestAnimationFrame`，避免在 120–240 Hz 显示器上每秒重绘 180 次上层封面与歌词 `OpacityMask`；680 ms 切歌渐变自动恢复满刷新率。最小化窗口时自动暂停动画。
- **歌词、音频与网络杂项优化**：`LyricsLinePresenter.ApplyState` 增加 9 参短路并离区释放 `_edgeBitmap`；`LyricsBitmapBlur` 移除中间 `SKBitmap` 拷贝改用 `ArrayPool<byte>`（240 帧绘制 `40.30 → 6.91 ms`，`-82.9%`）；保留 `LyricsStage.OpacityMask = LyricsEdgeFade.BottomMask` 确保底部歌词柔和渐隐无生硬截断；`MpvPlaybackEngine.EventLoop` 过滤 250 ms `MPV_EVENT_NONE` 超时通知并限制纯音频缓存与解码线程；`PlaybackService.RefreshPosition` 暂停/未变化时跳过 P/Invoke 与 `Notify()`；`QueueGhostCover` 加 `DecodeMaxEdge="128"`；`AppServices` 共享单个 `SocketsHttpHandler`；`System.GC.ConserveMemory` 调为 `7`（无强制 GC 或硬内存上限）。

### 实测性能结果与验证

- **FullPlay 流光优化前后实测**（同一台 Windows x64，Intel i5-14600KF 20 线程 + RTX 5070 2560×1440 @ 180 Hz，Release `--goto FullPlay --play`）：
  - 稳态任务管理器等效 CPU 均值：`4.39% – 4.70%` → **`1.16% – 1.34%`**（约 **`-71% ~ -74%`**）
  - 稳态 1 秒峰值：`5.39% – 7.73%` → **`2.34% – 2.42%`**（约 **`-69%`**）；歌词静置秒低至 `0.23% – 0.70%`
  - 此前首轮整机 30 秒对比（1600×900）：Home 30s CPU `6.11 → 4.86 s`（`-20.5%`）、Private 峰值 `298.15 → 288.49 MiB`（`-3.2%`）；托管堆仅 ~25 MiB，常驻内存主项为原生 `libmpv-2.dll` 与 NVIDIA D3D11 驱动基线。
- **构建与全量测试**：Avalonia Release 构建 **0 警告、0 错误**；新增 `tests/PrismWave.Avalonia.Tests/TransitionSmoothnessTests.cs`（17 项，含 1280/1440/1600/1920 × 侧栏双态矩阵、SkSL 着色器绑定与全屏遮挡恢复）并更新 `FullPlayBackgroundPerformanceTests.cs` 同时断言 30 Hz 稳态与 120 Hz 切歌渐变；Core **749/749**、Avalonia **441/441**，合计 **1,190 项全部通过**。
- **当前运行体验实例**：`F:\Project\PrismWave\src\PrismWave.Avalonia\bin\Release\net10.0\PrismWave.Avalonia.exe`，PID **28952**，窗口标题 `PrismWave`，`Responding = True`。

## 2026-12-20 · 主线代码审查与修复（已随 2.5.4 发布）

本轮基于 `main` 的 `de65b00c`，修改 Avalonia 主线和共享 Core，现已随 `v2.5.4` 一并提交与发布。详见[审查报告与回归用例](docs/qa/2026-12-20-code-audit.md)。该报告已随本次提交纳入仓库，同时保留其他本地材料。

### 按优先级完成的修复

- **P0 · 账号与歌单**：`OnlinePlaybackTrack.ForStorage` 统一处理保存用的曲目信息。`UserPlaylistStore` 读入、新建、添加歌曲及在线曲库保存时过滤带 Cookie、Authorization 等敏感请求头的播放信息，清除已解析在线歌曲的临时来源，保留稳定歌曲路径。旧歌单在下次成功保存时才更新磁盘文件。
- **P0 · 曲库数据**：`LibraryService` 扫描完成后按最新设置合并歌曲，丢弃取消后的迟到结果，避免覆盖扫描期间的收藏、隐藏、在线歌曲和搜索历史。部分目录离线时保留收藏和排序位置。已丢失的历史收藏仍需从备份恢复。
- **P1 · 启动与播放**：`SettingsService` 备份并修复缺字段、空列表项及无效缓存路径。`PlaybackService` 和 `MpvPlaybackEngineHost` 仅在输出偏好改变时切换设备，避免保存收藏打断缓冲；输出初始化失败进入可重试状态。`IPlaybackEngine.PlaybackEnded` 现在携带加载序号和来源，防止手动切歌后旧事件再跳一首。
- **P1 · 队列与缓存**：按队列中的实际位置区分重复歌曲，移除缓冲中的歌曲时保留自动播放意图。`OnlineAudioCache` 区分降级音质，拒绝分段响应及错误页；清缓存后重播队列中的旧缓存条目会重新解析。
- **P2 · 交互**：修复本地收藏操作导致在线收藏消失、混合顺序重启后丢失、旧版无路径歌曲重复添加，以及开播后立即跳转被重置的问题。`PlaybackViewModel` 拖拽结束时使用最新曲目数据，队列结构已变则重新同步；刷新进度时只查一次当前行。

### 验证结果与接手注意

- Windows、.NET SDK 10.0.301，Avalonia Release 构建 **0 警告、0 错误**。Core（`PrismWave.WinUI.Tests`）**749/749**、Avalonia **424/424**，合计 **1,173 项通过，0 失败、0 跳过**。本机结果：`.tmp/audit-1220/core-full.trx`、`.tmp/audit-1220/avalonia-full.trx`；同目录 `*-before.trx` 保存修复前的失败用例。
- 工作区体验入口：`F:\Project\PrismWave\src\PrismWave.Avalonia\bin\Release\net10.0\PrismWave.Avalonia.exe`。首次启动确认主窗口响应、曲库扫描和初始化完成后关闭了测试实例。按用户新增要求重新构建并启动，交付时 PID 为 **20148**，主窗口响应正常并保留运行。补写本节时未检测到运行实例；下次请按文首要求重新核对路径与 PID。
- 账号与音频异常通过模拟请求、播放引擎和可控事件复现。真实登录音源、声卡热插拔仍待实机验证。此次没有调整 FullPlay 视觉效果，12 月 19 日记录的歌词渐隐和封面翻转仍待用户验收。

## 2026-12-19 · 2.5.3 跨版本增量更新（已完成）

负责人反馈 2.5.1 无法直接增量更新，并要求后续版本支持跨任意数量的正式版升级。现已为 2.5.3 补齐直达补丁，并把生成与发布附件核验纳入发布工具。应用内增量更新器最早从 2.5.0 提供；2.5.0 之前仍须先用完整安装包升级。

- `tools/release_assets.ps1` 按正式版号筛选 2.5.0 及之后、且早于目标版本的来源版本。`tools/build_patch.ps1` 读取各版本原始 Windows x64 payload 并按文件哈希生成直达补丁；缺少基线 payload 或存在无法安全覆盖的删除时会报错。`tools/build_installer.ps1` 正常构建新版本时自动生成所有可用来源补丁；已有 payload 时可用 `-AllPatches` 补生成缺失项，已存在且校验正确的补丁会保留。
- 新增 `tools/sync_release_assets.ps1`，按页读取 GitHub 正式版及附件，核对完整安装包、补丁和 SHA-256 文件；带 `-Upload` 时只上传缺失附件，发现远端校验不一致会停止，不覆盖已有附件。
- v2.5.3 现包含 `2.5.0 → 2.5.3`、`2.5.1 → 2.5.3` 和 `2.5.2 → 2.5.3` 三份直达补丁。Windows x64 安装版用户可在应用内重新检查更新并选择“重启并更新”。完整包及八个发布附件位于 `artifacts/release-v2.5.3/`。
- 验证：更新相关测试 52/52 通过，覆盖跳过版本以及跨小版本/大版本的补丁选择；三个旧版本的实际更新组件均成功下载线上对应补丁并通过校验。重复打包后八个附件校验值未变。2.5.3 发布回归 1,149 项通过。
- 代码及发布工具改动已提交并推送到 `origin/main`：发布提交 `c10ae50f`，跨版本补丁提交 `de65b00c`。主要文件为 `tools/build_installer.ps1`、`tools/build_patch.ps1`、新增的 `tools/release_assets.ps1` 与 `tools/sync_release_assets.ps1`、`tests/PrismWave.WinUI.Tests/IncrementalUpdateTests.cs`、README 和 v2.5.3 发布说明。
- 后续发布需保留所有要支持升级的历史 `artifacts/release-vX/payload-win-x64/` 原始文件。完整发布构建使用 `tools/build_installer.ps1 -Version X.Y.Z`；新版本 GitHub Release 建立后使用 `tools/sync_release_assets.ps1 -Version X.Y.Z -Upload` 补齐并核验附件。若历史 payload 缺失，脚本会停止并要求恢复原始文件，不能用其它版本的补丁替代。

## 2026-12-19 · FullPlay 用户验收状态

负责人明确反馈 FullPlay 歌词边缘的“模糊渐隐”仍未做到，并指出封面翻转动画看不到。此前只凭代码中存在角度插值和 Headless 回归通过就汇报完成，判断有误；这两项不能标记为用户验收通过。

- FullPlay 歌词边缘的模糊/淡出逻辑已随 2.5.3 发布，位于 `LyricsEdgeFade.cs` 与 `LyricsStage.cs`；此前反馈反映的是发布前的实现。当前仍缺少负责人对实际 FullPlay 显示的确认，代码和 Headless 结果不能替代实际窗口验收。
- FullPlay 翻转轨迹仍在 `SharedCoverLayer` / `CoverFlightMotion.RotationTarget` 中（展开目标为 `Math.Tau`，收起目标为 `0`），但运行展示没有验证到翻转。最近截图对应的进程来自旧路径 `D:\PrismWave\PrismWave.Avalonia.exe`，该文件时间为 2026-12-17 13:41；截图只捕获了已落位页面，没有记录开合过程。
- 最近一次读取本机 `%LOCALAPPDATA%\PrismWave\ui_motion.json` 得到 `0`（文件时间 2026-12-18 22:20）。这表示动效偏好为关闭；`ShellPage.BeginCoverFlight` 在 `MotionPreferences.AnimationsEnabled` 为 false 时会直接跳过封面转场。这是翻转未出现的已知原因。不要擅自改写用户偏好；验收时应先使用用户明确启用的动效设置，或用隔离配置运行，不要以关闭动效的静态截图作结论。
- 已对转场相关测试运行定向回归，46/46 通过；当前 FullPlay 视觉调整定向回归 40/40 通过，`git diff --check` 通过。这些结果只证明代码/Headless 断言通过，不代表用户要求的模糊效果或真实窗口开合表现通过。
- 上述 FullPlay 源码和测试文件现已包含在发布提交 `c10ae50f`；当前工作区另外有 `ai_handoff.md` 的未提交修改，以及大量 `artifacts/`、`pics/`、`.tmp/` 和网站相关未跟踪内容。保留这些本地材料，不要顺手清理或纳入跨版本更新提交。
- 已成功将当前源码隔离发布到 `.tmp/fullplay-flip-repair-20261218/publish/PrismWave.Avalonia.exe`。此前尝试从该目录启动，但随后桌面操作被 Escape 中断，未确认窗口/进程路径，也未核验新版翻转。请先确认运行实例路径，再用动效开启的配置手工观察 FullPlay 打开和收起的连续过程；保留旧实例与现有发布物。

## 2026-12-18 · PrismWave 2.5.2 发布

- 当前 Avalonia 改动包含 FullPlay 封面无投影实体厚度转场和更圆滑的播放/暂停图标。版本标记已更新至 2.5.2，中文发布说明为 `docs/releases/v2.5.2.md`；README 已同步指向 2.5.2。
- Windows x64 完整安装包、校验文件及 2.5.1 → 2.5.2 增量补丁位于 `artifacts/release-v2.5.2/`。完整包 `PrismWave-Setup-2.5.2.exe` 为 67,255,473 字节，SHA-256 `E465B81E5069604B065CAF0C93E76634BD11DE1B00CBCD576D4A5E0AC58DA916`；补丁 `PrismWave-Patch-2.5.1-2.5.2.exe` 为 2,854,778 字节，SHA-256 `961986EAD76784DFC2F1984456DB3FC9F7E26DC8EB40815A7621172510DADA0C`。补丁对比 233 个基线文件，只包含 4 个变更文件，低于客户端 128 MiB 限制。保留的 2.5.1 payload 未覆盖。
- 回归：Avalonia 410/410、共享 Core 726/726；结果分别位于 `.tmp/fullplay-thickness-only-1218/test-results/avalonia-2.5.2.trx` 和 `core-2.5.2.trx`。Windows x64 self-contained Release 发布与 Inno Setup 打包成功；两个安装包的 SHA-256 文件均已复核。GitHub Release `v2.5.2` 已创建并上传完整包、增量包和校验文件。

## 2026-12-18 · FullPlay 封面无投影实体厚度版（当前）

本节取代下方 2026-12-17 的 FullPlay 阴影版记录。负责人明确取消所有转场投影方案：**不要恢复投影阴影、接触影或阴影模糊；当前目标只有封面本体的实体厚度。** 本轮只维护 Avalonia，未构建或启动旧 WinUI；未提交、未推送、未对外发布，也未改动最近播放隔离分支。现有 `artifacts/`、`pics/` 和 `.tmp/` 均保留。

### 当前实现

- `SharedCoverLayer` 通过 Skia 透视绘制正反纹理面和连续圆角挤出侧壁。侧壁保持 13 DIP 的显示厚度，按转场中的封面尺寸换算模型深度；侧面渐变和内侧薄缝只表达卡片材质，封面面部暗化也已移除。共享转场没有背景投影、接触影、阴影模糊或阴影缓存，Pose 中无用的 lift 状态也已删除。
- FullPlay 自身的 `CoverTiltPresenter` 使用局部 `ShadowOnHover="False"` 策略；专辑、艺术家和歌单卡片仍沿用默认悬停阴影。共享转场开始时继续暂停 FullPlay 倾斜层，避免悬停投影穿透。
- 连续大幅 retarget、快速反向、长帧恢复和自然落位保持原实现。

### 验证与体验入口

- FullPlay/共享层定向回归 **29/29 通过，0 跳过**：`.tmp/fullplay-thickness-only-1218/test-results/fullplay-thickness-final.trx`。包含实际 Skia 前后面、45°/75°/90°/135°两方向、背面切换、四角闭合、透明封面外无投影像素、悬停无阴影、反向及自然落位。
- 使用本机已有 `pics/07-fullplay-lyrics.png` 中《无条件》封面裁图验证真实素材，专项测试 1/1 通过：`.tmp/fullplay-thickness-only-1218/test-results/fullplay-real-art-final.trx`。两方向 45°/75°/90° 的 **Headless Skia 模型帧**位于 `.tmp/fullplay-thickness-only-1218/headless-real-art-final/cover-thickness-real-art-*.png`。这些是渲染像素证据，不是实际窗口截图；几何测试帧和状态记录位于 `.tmp/fullplay-thickness-only-1218/headless-final-ours/`。
- Avalonia Release `dotnet publish` 成功。最终体验目录为 `F:\Project\PrismWave\.tmp\fullplay-thickness-only-1218\publish-final\PrismWave.Avalonia.exe`，文件版本 `2.5.1.0`。最终进程 PID **47680**，窗口标题 `PrismWave`，`Responding=True`。旧窗口 PID **46736** 和前一版体验进程 **13500** 均保留，未关闭，也未覆盖它们的发布目录。
- 三个窗口均保持运行；未手动操作 FullPlay 真实窗口，未测显示器帧率、实际鼠标悬停手感或高 DPI 实机效果。负责人可在 PID 47680 的最终窗口体验。

## 2026-12-17 · FullPlay 封面翻转、实时阴影与连续落位修复（已取消，历史记录）

历史阴影版记录，已由 2026-12-18 顶部的“无投影实体厚度版”取代。下述阴影像素结论和体验入口仅保留作历史追溯，不是当前要求；后续不得继续完善或恢复该投影方案。

### 已完成的改动

- 重写 `src/PrismWave.Avalonia/Controls/Media/SharedCoverLayer.cs`：封面作为有厚度的实体绕自身竖直中心轴翻转，正面与镜像背面通过 Skia 纹理网格投影绘制；侧边沿同一圆角轮廓挤出，避免直角尖端和切面闪动。
- 新增 `src/PrismWave.Avalonia/Controls/Media/CoverFlightMotion.cs`：提供透视投影、阴影参数、平滑曲线和带起始速度的标量/二维 Hermite 插值。中心位置、尺寸、圆角、翻转角度和抬升都保留当前姿态与速度，快速反向不会突然折角或丢失角速度。
- 修复固定大矩形阴影：原阴影只按旋转角缩窄宽度，高度仍固定为封面边长的 92%，与侧转后的图面轮廓不匹配。现在阴影直接复用带厚度封面的透视圆角轮廓，偏移、柔化、透明度和接触影随姿态/抬升更新；Headless Skia 透明封面像素证明正面阴影近似方形、侧转时阴影随封面变窄，动画结束后无残留阴影。
- 共享封面开始转场时清除并暂停 FullPlay 悬停倾斜层的旧 `BoxShadow`/动画帧，确保只显示共享层的实时投影；转场结束、中断或脱离时恢复该层，避免隐藏封面旧影穿透或落位跳接。
- 封面缓存替换使用先创建后交换；Skia 图像、着色器、绘制操作都有引用计数和异常清理。Skia 创建失败时保留 Avalonia 位图平面回退，不阻断整段转场。
- 修复连续窗口重排冻帧：目标每帧移动超过 12 DIP 时，旧逻辑把新段开始时间设为本帧进度，导致新段每帧都从局部进度 0 开始。现在先按本帧时间推进旧段，连同当前速度建立新段，再接入移动后的目标。
- 快速反向和重排不再重放已计入当前姿态/速度的飞行弧线；只在首次连续段绘制弧线，新段从当前完整姿态与速度自然续接。`AnimatedReveal` 的长帧限幅保留，长停顿恢复后仍按显示帧逐步收敛。
- `ShellPage.axaml` 的共享图层扩大到 560×560，为透视边缘和柔和阴影留出边界。

### 当前验证

- Avalonia 定向回归：28/28 通过，覆盖实际 SharedCoverLayer/Skia 前面、侧转阴影像素、Finish 清影、反向及窗口重排速度、连续 16 DIP × 4 帧的目标移动与自然落位、FullPlay 实际 Shell 转场矩阵，以及打开中途快速关闭/重开时的姿态保持与自然收敛。定向结果分别见 `.tmp/fullplay-shadow-fix/cover-shadow-transition-targeted.trx` 和 `.tmp/fullplay-shadow-fix/quick-close-open.trx`。
- Avalonia 全量测试：410/410 通过，0 失败、0 跳过，包含全部 UI 测试和新增转场用例。结果：`.tmp/fullplay-shadow-fix/final-avalonia/avalonia-final.trx`。
- 真实 Shell/Headless Skia 矩阵覆盖 1280、1440、1600、1920 × 侧栏两态；每种布局中途将窗口增宽 80 DIP 并注入 1 秒帧间隔，封面仍在后续显示帧自然落到最终封面，participant 清空、两端源图恢复且图层中心误差 ≤1 DIP。没有手动调用终点姿态代替自然调度。
- 阴影像素证据：`.tmp/fullplay-shadow-fix/cover-flight-shadow-front.png`、`cover-flight-shadow-side.png`、`cover-flight-shadow-finished.png`；另保留反向/重排帧与 TRX。验证为 Headless Skia，未测实机刷新率/FPS。
- `dotnet publish src/PrismWave.Avalonia/PrismWave.Avalonia.csproj --configuration Release --no-restore --output .tmp/fullplay-shadow-fix/publish` 成功。最新 Avalonia 已启动并响应，PID 46736，标题 `PrismWave`，入口 `.tmp/fullplay-shadow-fix/publish/PrismWave.Avalonia.exe`。接手初次检查曾看到旧 Release PID 40784；随后复查时它已不存在，本轮没有手动结束任何窗口。未启动或构建旧 WinUI。

### 接手注意

- 只继续维护 Avalonia 主线及必要的共享 Core，不构建、不启动旧 WinUI。
- 不要清理现有 `artifacts/`、`pics/` 或任一 `.tmp/` 证据目录。
- 用户体验当前修复版：`F:\Project\PrismWave\.tmp\fullplay-shadow-fix\publish\PrismWave.Avalonia.exe`（PID 46736）。后续操作前先核对实际进程与路径，不要默认结束已有窗口。

## 2026-12-17 · Avalonia：AMLL 逐字歌词、浮动栏透明度与 FullPlay 共享封面

本次代码与交接记录一并提交到本地分支 `codex/amll-fullplay-d23c`，无需重复提交。工作树：`C:\Users\Admin\.codex\worktrees\d23c\PrismWave`。未推送或发布。QA 记录见 `docs/qa/2026-10-10-avalonia-ui-test-findings.md`。

- 用户最新要求优先于桌面 AMLL 方案和下方历史记录：只做 Avalonia 主线及共享 Core，不改、不构建、不启动旧 WinUI 应用。`PrismWave.WinUI.Tests` 中本次涉及的是共享 Core 测试。用户自行体验转场，未另行要求前不再跑测试、采样或生成预览，不关闭已有窗口。

### 已完成的改动

- **AMLL**：在网易云、QQ 音乐、LRCLIB 之外接入独立歌词源 `api.amll.dev`。自动查词优先使用平台 ID（QQ MID 保留前导零），再按歌名、歌手及版本匹配，拒绝歧义或不符的现场版、混音版等。手选支持关键词搜索、按条目 ID 取词，并显示来源与贡献者。`AmllTtmlParser` 禁用 DTD，按歌曲时间轴解析主唱，分离和声、翻译与音译，不伪造逐字时间。
- **歌词优先级与切歌**：保留本地和手选优先，自动按逐字、逐行、纯文本择优，修复网易云直查命中逐行就提前缓存返回的问题。禁网不请求，单次请求限时 8 秒、总预算 12 秒，失败可降级。通过取消、版本检查和原子缓存写入，避免切歌或平台 ID 晚到时旧结果覆盖新歌。未改音频源、账号或手机端。
- **浮动栏**：`BottomPlayerBar.axaml` 背景色从 `#4223232D` 调至 `#3823232D`，保留毛玻璃、文字按钮和布局。
- **FullPlay 最终方案**：浮动栏和固定栏共用 `SharedCoverLayer`，以实际显示的小封面和大封面为起终点。打开 600 ms，移动放大并绕竖轴立体翻转一整圈（360°），收起 500 ms 反向返回。翻转平滑加减速，在约 94% 时转正，余下行程清晰落位。减弱透视，侧面保留连续厚度，避免切面闪动。按显示帧时间驱动，复用缓存位图，仅运动时按速度增加一次轻微模糊采样。过渡中隐藏两端原图，背景与控件同步淡入淡出；快速反向从当前姿态衔接，无可见起点时退化为淡入淡出，关闭动效时直接落位。

### 验证边界与体验入口

- AMLL 和浮动栏阶段：共享 Core 测试 726/726、Avalonia 测试 385/385 通过，含模拟 HTTP。公开曲目 Taylor Swift《ME!》按 QQ MID 和仅按歌名、歌手均命中同一 AMLL 条目。Windows 实跑使用隔离设置和静音 WAV 驱动 mpv 时钟，检查了手选、跳转、暂停与恢复；浮动栏覆盖 980、1280、1440、1600、1920 五种宽度及两种侧栏状态。详见上述 QA 文档。
- **以上测试早于最终转场**。一圈版仅完成 Avalonia Release 构建（0 警告、0 错误）并从工作树下 `artifacts/cover-flight-d23c/single/PrismWave.Avalonia.exe` 启动供用户体验。最终版未做帧率或高刷实测，早期原型数据不适用。

## 2026-12-17 PrismWave 2.5.1 · 修复覆盖安装后播放失败

- 发布前全量回归：Core/WinUI 703/703、Avalonia 385/385 通过。工作区 Demo 文件版本 2.5.1.0，窗口响应正常。
- 旧安装根目录可能残留另一份 `libmpv-2.dll`。2.5.0 枚举设备时使用 `Native` 版，播放时却可能加载根目录版，开启均衡器后各输出模式都可能报 `no audio or video data played`。播放和设备枚举现统一使用应用目录下 `Native/libmpv-2.dll` 的绝对路径，不再修改进程的 DLL 搜索目录。
- 同名 DLL 共存时已对照验证加载路径。保留均衡器，以零音量在 WASAPI 共享、独占和兼容模式下分别播放 MP3、ALAC，六次均有进度且未回退到静音设备。Release 构建 0 警告 0 错误，音频相关测试 68/68 通过（`artifacts/wasapi-fix-1217/audio.trx`）。[发布说明](docs/releases/v2.5.1.md)；完整安装包和 2.5.0 → 2.5.1 增量包位于 `artifacts/release-v2.5.1/`，保留两个版本的原始 payload。

## 2026-12-17 PrismWave 2.5.0

- [发布说明](docs/releases/v2.5.0.md)沿用历版中文条目格式，包含 12 月 16 日至 17 日的播放、界面、音源、更新与 FullPlay 水流背景改动。应用、Core、安装器和中英文 README 已同步至 2.5.0。
- Release 构建 0 警告、0 错误，Core/WinUI 702/702、Avalonia 385/385 全部通过。工作区启动后文件版本为 2.5.0.0，窗口响应正常。
- 首次升级到支持增量更新的版本需使用完整安装器。保留 `artifacts/release-v2.5.0/payload-win-x64` 作为后续补丁的原始基线，勿覆盖重建。构建流程见[增量更新步骤](docs/qa/2026-12-16-performance-updates.md)。

## 2026-12-17 FullPlay 封面水流背景

- `FullPlayArtworkProcessor` 从缩略图选六个代表色，`FullPlayColorField` 用流动曲面混合色板与模糊封面、抑制歌词区高光。切歌 680 ms 缓入缓出，关闭动效或隐藏时暂停流动时钟。`RadioBackdrop` 明确设置 `WaterFlow="False"`，HITS 和歌单继续用原三色方案。
- Release 构建 0 警告 0 错误，已启动新版；Avalonia 385/385 通过。四宽度 × 侧栏两种状态、背景耗时及预览说明见 [UI 验证](docs/qa/2026-10-10-avalonia-ui-test-findings.md)。本地 `artifacts/water-flow-1217/FullPlay-Water.mp4` 为 Headless 分帧预览，实际播放帧率待实机确认。

## 2026-12-17 发布前交接总览

本批改动从 `d2f7b83` 之后开始。源码、测试、[音源配置示例](docs/music-sources.example.json)、[性能对照及增量更新步骤](docs/qa/2026-12-16-performance-updates.md)和打包脚本一同提交。下方按日期保留问题复现、改动及测量条件。`artifacts/` 下的日志、截图、测试结果和本机音源配置不随代码分发。

| 模块 | 当前行为 | 后续验证 |
| --- | --- | --- |
| 播放与设备 | 设置和 FullPlay 共用十段 EQ，支持预设、保存和分享。无输出设备时静音走时，切换设备时保护旧 mpv 事件内存。 | 重点检查独占模式、拔插耳机、长时间切换及实际听感。 |
| 在线音乐 | 支持 JSON、订阅及兼容的洛雪脚本，可选歌检测。按平台和线路动态排序、故障转移并保留版本匹配。GD 使用 `.xyz`。 | 记录具体歌曲、平台、线路和失败阶段；复核中断后续播和第三方线路可用性。 |
| HITS 与缓存 | 节目单多路并发、缓存复用及替代音源，背景按封面取色和音量变化。在线音频按音质隔离，趋势优先展示本地快照。 | 大陆跨运营商首声时间和直播长时间同步仍待实测。 |
| 界面 | 启动动画分段；浮动 Dock 支持底边呼出、玻璃刷新和队列避让；更新设置切换、侧栏分组、流派排版和右下角歌词工具。 | 实机复核高刷新率、不同 DPI 下滚动和切页。 |
| 更新 | 增加 Windows x64 文件级补丁构建与安装流程。 | 首次升级到带更新器的版本需全包；发布时保留原始 payload。 |

**提交前验证**：Release 应用构建 0 警告、0 错误；Core/WinUI 702/702。Avalonia 首轮 379/384，剩余 5 项仍按左下角或旧渲染帧判断。已更新 EQ 测试，使用键盘焦点唤出工具，验证右下角位置、控件不重叠、可命中和弹窗内容；980、1280、1440、1600、1920 五个宽度定向复测 5/5 通过。使用 Headless 和命令行，未控制系统鼠标。结果见本地 `artifacts/handoff-1217/`。

## 2026-12-17 播放中切换输出设备闪退

- 10:39:00 设备变更日志与 Windows Application 1026、1000 对应，进程 31368 在 `MpvPlaybackEngine.EventLoop` 复制 `MpvEvent` 时访问违规（0xc0000005）。旧引擎销毁与事件线程读取原生内存存在竞态。
- 释放前先标记停止并调用 `mpv_wakeup`，等待事件和结束事件负载复制完再销毁句柄。事件回调留在锁外；进度、暂停、音量、滤镜电平及选项读写同步保护。
- Release 构建 0 警告 0 错误，已启动修复版。音频相关测试 67/67（artifacts/device-switch-1217/audio.trx）。新增真实 libmpv 静音样本回归：并发轮询旧引擎，两个 WASAPI 端点及 auto 各切入 10 次，兼容/共享两种模式，30 次切换后均收到播放启动事件。未控制鼠标，未实听或验证独占模式、物理热插拔。

## 2026-12-17 在线音源自动排序与故障转移

- GD Studio 使用国际版域名 `music-api.gdstudio.xyz`，Referer 为 `music.gdstudio.xyz`；未确认国内版独立 API。搜索、播放、备用组按平台分别记录成功耗时和连续失败；会话内自动降级、冷却、到期重试。原生接口故障独立计数，GD 5xx 短退避、限流遵守 Retry-After，明确不支持的操作和平台组合单独暂停 10 分钟。
- 匿名指定源迟迟未返回时可用已就绪的匹配结果；排除失效主线路后仍可试同曲 ID 的备用组。播放中断后最多换两次，尝试续播。用户取消不计故障。
- 同机模拟首组 500 ms 后 502、次组 25 ms 成功，连续 5 次无缓存解析，中位数 389 → 29 ms（降低 92.5%），故障组请求 5 → 1 次；首次 435 → 430 ms。单次真实 GD 网易云《遇上你之前的我》解析 628 ms，mpv 静音推进到 2.01 s，时长 215.95 s。未验证整曲、各地网络或全部第三方线路，后续关注实网中断续播。
- Release 构建 0 警告 0 错误，已重启客户端；相关测试 146/146（artifacts/priority-1217/verified.trx），无鼠标控制。

## 2026-12-16 音源接入复核：伊藤彩沙《す、好きなんかじゃない!》

- 真实复现：酷狗请求标题半角 !、QQ 返回全角 ！，旧版判 title-mismatch；同平台各组原来串行共用 10 秒，末组一度仅余 19 ms。改用 FormKC 保留版本限定，按平台错峰 350 ms、至多三组并行，单组 10 秒、整体 12 秒且遵守外层取消；验证最多三次 HTTPS 媒体跳转和初始字节，日志注明组名。
- 同机同曲相同用户配置：改前解析 11376 ms 失败；修改后 3743/4357/4574 ms 命中内置轻量 QQ 000DFm3b22lX0G，读取 4096 字节，媒体 5693881 字节。最终版 mpv 音量 0 播放至 2.12 s，跳转 110 s 后继续到 111.65 s，总时长 235.50 s。不是完整实听或稳定性承诺。溯音、非常刀网易云媒体一度 403，幻音独立请求也出现 TLS EOF；未验证这些线路成功。Release 构建通过，124/124（artifacts/source-review/core.trx），未控制鼠标。后续按组名与具体阶段复核。

## 2026-12-16 备用线路自选测试歌曲

- 移除固定示例曲。设置 → 在线 → 备用音源 → 选歌测试可用当前歌曲，或在该组支持的平台搜索并选择具体版本；不匹配时提示选歌，不同组测试不再相互取消。
- Release 编译成功，13/13（artifacts/lx-check/pick.trx），覆盖空选择、平台不匹配与指定 ID。未操作鼠标。21:41 后本机复查 GD Studio 入口、搜索及网易云/酷狗 URL 均见 521。内置网易云测《晴天》《起风了》均媒体 403，内置 QQ 分别连接失败及超时。后续按实际选曲和网络复测，不能据此断定所有线路失效。

## 2026-12-16 音源测试与实际播放来源

- 设置 → 在线 → 备用音源为已开启线路提供独立测试，优先当前匹配平台的歌曲，否则使用已知示例或提示选择歌曲。读取音频起始字节并显示曲名、平台、耗时、HTTP 状态或失败原因。在线歌曲播放或暂停时显示实际来源，区分缓存、常规平台和备用组；测试单独记 online.backup-test。
- Release 编译通过，37/37（artifacts/lx-check/final.trx）。实测示例曲 QQ 8029 ms 超时、网易云 895 ms HTTP 403；仅代表当次探测。未使用鼠标或完整实听，后续可切换曲目确认命中来源。

## 2026-12-16 洛雪 JS 音源兼容

- 设置 → 在线 → 备用音源支持本地 JS 和 HTTPS 脚本直链，保留 JSON、订阅手动更新、默认关闭和原开关状态。Jint 4.18.2 实现常用 LX musicUrl、异步请求、定时器与取消，支持 tx/wy/kw/kg/mg，脚本上限 1 MiB，不开放 CLR、文件或账号凭据。兼容 OIAPI data.items 格式与本机 TUN 虚拟地址。未实现完整 LX 工具库、歌词/搜索或配置视图。
- Avalonia Release 编译通过；12/12（artifacts/lx-1216/final.trx）。社区轻量 2.1.0、溯音 v1 原脚本导入、重载、模拟网络解析通过。真实《遇上你之前的我》轻量 QQ 脚本请求超时，溯音网易云媒体 403，未完整实听；用户已验证内置两个线路可用。未操作鼠标。后续依据 online.backup 日志复验上游。

## 2026-12-16 备用线路超时与诊断

- 21:15:17.516 QQ 原线路失败，3.003 秒后回退失败，两内置选项均开启。将备用单线路超时 3→8 秒，总预算 5→10 秒，增加 online.backup 阶段、状态码与耗时日志，不记完整链接。
- 同曲同机独立调用应用解析器：修改前 4376 ms 失败，修改后 3541 ms 解析到 QQ 004ecUAq1JmOIZ（媒体 206，备用耗时 2223 ms）；网易云备用媒体 403。网络有波动，不能归为提速或保证完整播放。Release 编译通过，11/11 含 3100 ms 延迟回归，见 artifacts/sourcecheck1216/backup.trx，未操作鼠标或完整实听。若复现优先核对 online.backup。洛雪 JS 与当前自定义 JSON 不兼容。

## 2026-12-16 备用音源配置与回退

- Avalonia 设置 → 在线 → 备用音源：内置轻量 QQ、溯音网易云，默认关闭；导入 JSON、添加 HTTPS 订阅、手动更新、移除，配置在 %LOCALAPPDATA%/PrismWave/music-sources.json。示例 docs/music-sources.example.json 与内置溯音相同，不必同时开启。订阅与本地文件均使用同一格式（64 KiB，最多 12 条，GET 模板 {id}，点路径支持数组下标，titlePath/idPath 可选）；不执行 JS。
- 原平台解析失败后用精确 ID 解析备用线路，跨平台候选先经原有版本匹配。检查媒体类型与文件大小，短片段过滤是启发式。实测《遇上你之前的我》QQ 返回 206 / audio/mp4 / 5225091 字节，网易云 206 / audio/mpeg / 480813 字节，后者按时长过滤。只读取文件开头，未验证完整播放。服务可用性会变动。
- Release 0 警告 0 错误，106/106（artifacts/sources-1216/final.trx），含模拟更新失败、重启、错误版本、试听过滤；未操作鼠标。后续可手动复核设置页和真实完整播放。

## 2026-12-16 《遇上你之前的我》误播 DJ 版

- 本机 20:17:46 日志：网易云 2143932459 无 URL，酷狗 00A8258E… 解析失败，误选 CE34319F…（查酷狗为 DJ LayE 版，219 秒；原曲 215.947 秒），后续反复命中旧缓存。回退匹配保留版本信息，区分不同混音，检查专辑标记；搜索缓存保留括号，音频缓存升级并按请求路径隔离。旧文件仍占空间，可通过已有缓存清理功能释放。
- Release 构建 0 警告 0 错误，相关测试 117/117（artifacts/versions-1216/core.trx），含原案例和主动选 DJ 版。未操作鼠标，未实听；原版播放地址是否可用仍取决于平台返回，后续可在有权限的账号下复验。

## 2026-12-16 《圣诞结》音源排查与回退

- 网易云 65355、1897929515、409931779 未登录实测均 code=-110、fee=1、无 URL；咪咕对应曲目音质标为 VIP，旧播放端点未返回 JSON。共享备用服务超时。新增网易云无 URL 状态日志、共用备用站并发上限 2、单请求 2.5 秒和网络故障 5 秒退避；保留较长的服务端退避。在线解析耗尽后，匹配曲库同名同歌手、时差 ≤2 秒的本地文件，避免重复尝试已排除文件。
- Avalonia Release 编译通过，核心 106/106，证据 `artifacts/source-65355-1216`。同曲单次实测备用站超时 11→2（减少 81.8%），失败返回 4331→4347 ms，未提速。无账号授权的探针仍未取得该曲音频；有播放权限的登录环境未实测，待复验。未操作鼠标。

## 2026-12-16 Dock 透明度、歌词工具和 HITS 律动

- Dock 底色不透明度从 38% 降至约 26%。FullPlay 工具移至右下角，默认隐藏，在 92 DIP 热区内淡入，半透明按钮，展开向上，偏移面板向左；键盘焦点及弹窗交互保留。
- HITS 用 FullPlayBackdrop 读取当前封面和色板；仅电台会话在 EQ 后增加 mpv astats，40 ms 采样 RMS，快起慢落调节背景缩放和亮度。暂停、缓冲、关闭动效、退出时停止律动。非节拍 BPM 分析。
- 核心 53 项通过，UI 初轮 16 项通过、1 项键盘弹窗失败，修复后 4 项关联回归通过（含新增封面/暂停测试）。原生静音测试开启 EQ，合成弱强音 30 次采样 0.000–0.911，见 `artifacts/hits-pulse-1216`。未操作系统鼠标；真实直播同步感及悬停体验待实机确认。

## 2026-12-16 首页流派无边框样式

- 频道与流派共用透明按钮模板，去掉灰色卡片，悬停变字色、按下改变透明度、键盘焦点用下划线。保留流派四列两行和独立图标。
- Release 无头布局测试通过，已检查 `artifacts/genres-flat-1216/dock-search-genres.png`。未控制鼠标，实机悬停反馈待体验。

## 2026-12-16 设置标签动画与收起侧栏分组

- 设置六个标签按方向淡入并平移 16 DIP，220 ms 缓出；连切、卸载和关闭页面动效时取消旧动画。收起侧栏时首页/搜索/HITS 电台与资料库五项之间增加 26 DIP 空白，离线自动移除，设置仍贴底。
- Release 无头测试 13/13 通过，覆盖全标签双向连切、减少动效、在线/离线分组和 Dock 布局。见 `artifacts/settings-motion-1216/layout.trx`。未控制系统鼠标；实际动效手感待用户体验。

## 2026-12-16 Dock 玻璃与动效精修

- 浮动栏底色不透明度 38%，模糊 24，圆角 26，高 92，封面圆角 12；降低描边和分隔线对比度，调整队列间距。展开/收起 420/260 ms，缩放 96%–100%，图标悬停与按下有缩放，遵循关闭动效设置。
- 仅背景按两个维度各 1/4 缩小处理，压低高光，保留局部重绘和滚动更新。Release 无头验证 26 项回归和 1 项临时基准均通过，含三种背景对比度、缩放反转及五档窗口尺寸。见 `artifacts/dock-polish-1216`，基准源码存为 benchmark.cs.txt。
- Skia CPU 同尺寸 1475×115、预热 20 帧后 120 帧，单帧中位数 1.1032→0.4719 ms（降低 57.2%），P95 1.2069→0.4969 ms（降低 58.8%）。未控制鼠标，GPU 实际帧率和悬停手感待实机确认。

## 2026-12-16 Dock 滚动残影

- 页面滚动时同步刷新可见 Dock。Skia 局部重绘将本帧矩形区域合入干净底图后再模糊；不连续裁剪请求完整重绘，避免控件残影。
- 150% 缩放下模拟黄色封面移走，修复前期望黑色实际黄色，修复后黑、蓝两次局部更新均当帧正确，区域外保持黄色。Release 无头测试 20/20 通过，见 `artifacts/dock-live-1216` 的 before/after.trx。未控制系统鼠标；真实 GPU 连续滚动与帧率仍需实机确认。

## 2026-12-16 切页时同步 Dock 毛玻璃

- 页面交叉淡入的透明度变化及过渡收尾通知可见的 Dock 重绘；相同尺寸的新绘制操作不再复用上页快照。保留音量等局部重绘保护，无常驻刷新计时器。
- Release 无头测试 19/19 通过，覆盖切页中间帧及最终帧像素、静止后停止更新、快速返回、局部重绘和布局。见 `artifacts/dock-frame-1216/frames.trx`。未操作用户鼠标，实际显卡帧耗时和视觉流畅度待实机确认。

## 2026-12-16 在线重试、Dock 呼出和队列间距

- 解析失败后播放键重新加载当前歌曲，保留队列；解析期间忽略重复点击，避免旧引擎通知覆盖失败状态。QQ 旧搜索超时时保留快捷搜索结果，共享备用服务 429/503 退避并限制单次请求时间。失败提示支持中简、中繁和英文。
- 收起后在全宽底部 84 DIP 向下移动即可呼出（先离底 88 DIP 或上移 16 DIP 重新激活）；队列跟随 Dock 上移 14 DIP，保留面板内置间隙。
- Release 编译、核心 57/57、无头布局 11/11 通过。证据 `artifacts/online-retry-1216`。静音实测网易云 522320058 已解码并推进；Jesus Saves、GALA 版追梦赤子心仍无可用地址。前者单次失败返回 4769→4002 ms，网络波动，非成功播放耗时。后续待音源恢复或已授权账号环境复测；未操作用户鼠标。

## 2026-12-16 Dock 空状态及页面布局

- 空曲目仅留细横条，首次有曲目时 380ms 展开，暂停保持。手动收起后先离底 120 DIP 再回到底边 24 DIP 才呼出。设置随侧栏贴底，Dock 留白排除输入框，修复收藏、专辑、艺术家和歌单搜索框过高。流派改为四列两行和八种 SVG 路径。
- Release 无头布局测试 11/11 通过（五档宽度、侧栏两态、搜索框与流派），见 `artifacts/dock-layout-1216`。未操作用户鼠标，实际设备滑动手感待体验。

## 2026-12-16 Dock 局部重绘与底边呼出

- 移除收起后的大按钮，鼠标进入窗口底部 24 DIP 时自动滑出，拖动、队列和沉浸页不触发。Skia 局部重绘复用完整背景，避免音量和播放控件旧像素反复模糊形成矩形色块。5 宽度 × 侧栏两态和局部重绘像素回归 11/11 通过，见 `artifacts/dock-edge-1216`。未控制系统鼠标，真实 GPU 及高 DPI 下的悬停效果待用户确认。

## 2026-12-16 第二轮：播放设置、歌词工具、Dock 与无设备播放

- EQ 改为播放页独立内嵌面板，窄屏上下排列，FullPlay 仍打开同一均衡器弹窗。左下角工具改为常驻入口，取消悬停门槛和自动隐藏，点击、键盘或外部点击控制。设置和弹窗共享状态；键盘、命中、面板与弹窗 8 项通过。
- Dock：Skia 局部模糊与透明底，内置无边框收起按钮；启用 280 ms，收展 220 ms，固定侧栏设置位置，滚动末尾留余量。980/1280/1440/1600/1920 双侧栏 10 项通过，截图 artifacts/player-fixes-1216。
- 无输出设备时 mpv 使用定时 null，设备变动后尝试 ao-reload；有设备但占用时每 8 秒重试。音频相关 84 项通过，隔离模拟下进度 0.103→0.201→0.300 秒并验证恢复 PCM 文件输出，真实硬件热插拔待验证。本轮仅定向回归，未发布。

## 2026-12-16 启动动画、全局均衡器、浮动播放栏和 HITS（工作区已完成，未发布）

- 启动字标：Prism 在 490 ms 落位，停留 40 ms 后 Wave 自上方插入，970 ms 合字，总时长仍为 1600 ms。Headless/Skia 启动测试 10/10 通过（四宽度 × 侧栏两态、禁用动效、长帧与退出），分帧图见本机 `artifacts/feature-checks-1216/intro`。
- 浮动播放栏：设置 → 基本启用，默认关闭，开关持久化，隐藏状态仅在会话内保留。底部 SVG 手柄可反向切换，220 ms 滑动淡入淡出，关闭动效时立即切换。四种宽度 × 两种侧栏 8/8 通过，900 DIP 高时收起可多用 110 DIP；临时配置重读通过。截图见 `artifacts/dock-20261216`。
- 全局 EQ：设置 → 播放或 FullPlay 左下角歌词工具打开，10 段 ±12 dB、6 个内置预设，支持自定义保存、删除和剪贴板分享码。四宽度 × 侧栏两态 Headless 已验证，见 `artifacts/feature-checks-1216/eq`。用项目 libmpv 对 48 kHz 单声道 1 kHz 正弦波渲染 WAV，1 kHz 设 −6 dB 后 RMS 实测 −6.002 dB（滤镜验证，非声卡实测）。
- HITS：按 UTC 直接并发取当日节目单，Raw、jsDelivr、Fastly 校验后取首份有效数据，失败回退索引，当日内存和磁盘缓存复用 15 分钟。mpv 仅本曲设置直播起点；静音 WAV/null 实测目标 15 秒从 14.99998 秒开始，下一次普通加载 0 秒。Audius 等待 900 ms 仍未就绪或已失败时尝试网易云/咪咕，同名、同歌手、时长误差 ≤2 秒。定向回归 30/30 通过。
- HITS 性能：本机 Release 对照 HEAD 与当前 HitsService，3 轮独立 HttpClient/空缓存交替顺序，均返回 350 首，当天真实公网节目单加载耗时中位数 959.21 → 698.70 ms（降低 27.2%），见 `artifacts/feature-checks-1216/live/output.txt`。另模拟 Raw 1200 ms 失败、CDN 160 ms 成功、360 首，预热后 5 轮中位冷加载 340.61 → 170.38 ms（−50.0%），磁盘 342.13 → 3.30 ms（−99.0%），内存 343.83 → 0.01 ms（>99.9%）。仅统计 RefreshAsync，不代表大陆各运营商首声，仍需跨网实测。
- 直播定位实测：使用仓库 libmpv、同一首当日 Audius 歌曲、固定 120 秒位置、null 输出，各新建 3 次实例，交替顺序。从 loadfile 到目标处 playback-restart 事件，先加载再跳转 10.48/10.72/3.17 秒，直接指定 start 11.52/3.61/2.85 秒，中位数 10.48 → 3.61 秒（降低 65.6%）。见 `artifacts/feature-checks-1216/play.txt`。网络波动大，单轮有变慢；仅对比原生定位策略，不含应用国内回退、节目单请求或实际声卡首声。
- 集成验证：Release 全量 Core 669/669、Avalonia 371/371。后续补 EQ 分享、存储、异常输入测试 5/5；更新剪贴板接口，FullPlay 为工具区留出空间，加入 980 DIP 侧栏双态，EQ/FullPlay 相关复测 27/27 通过（与全量有重叠）。已启动工作区 Release，窗口响应且曲库初始化成功。配置 `%LOCALAPPDATA%\PrismWave\equalizer.json`，调节后约 115 ms 应用，关闭界面立即提交；导入后可另存预设。未用 computer-use 或控制系统鼠标。建议后续在大陆不同运营商和真实输出设备核对首声及长时间换曲；未改版本、未打包、未发布。

## 2026-12-16 播放性能、今日趋势与增量更新

- **播放与内存**　全屏背景直接创建半精度图像，封面采样复用计算，歌词复用绘图对象，封面和音频磁盘缓存增量统计。单机 60 秒播放对照中，工作集中位数 334.98 → 276.99 MiB，采样峰值 393.50 → 283.15 MiB，CPU 时间 47.33 → 44.78 秒。1000 帧背景像素对比一致。
- **在线歌曲与趋势**　精确音源慢时并行准备备选，按音质隔离缓存，切歌取消旧下载。趋势按北京时间优先展示有效本地快照，并发拉取 GitHub Raw 和 jsDelivr，拒绝版本倒退。继续使用 schema 8。
- **更新**　Windows x64 安装版支持 GitHub Releases 文件级补丁，用户选择重启后生效。首次升级到具备更新器的版本仍需全包。保留每次正式发行的原始 payload，再用 `tools/build_installer.ps1 -Version <新版本> -PatchFrom <旧版本>` 生成补丁。历史包已完成隔离演练。当前工作区未改版本、未发布。
- **记录**　详见[测试数据、适用范围与发布步骤](docs/qa/2026-12-16-performance-updates.md)。

## 2026-12-15 PrismWave 2.4.0 发布

- **艺术家头像**　进入艺术家主页时复用已加载的照片路径和解码位图，并在照片显示期间移除首字母子元素，避免页面淡入时旧字母闪现或与照片叠加。照片缺失或无效时保留首字母回退。回归测试覆盖导航过渡、共享同一照片位图、父级半透明合成和无效照片。
- **歌单封面**　歌单画廊及详情封面均套用 `CoverTiltPresenter`，自动取色封面和手动 2×2 拼接封面都支持随悬停位置倾斜、抬升、投影/反光变化及移出回弹。
- **版本与发布**　项目与安装器版本更新为 2.4.0。详细发布说明见 `docs/releases/v2.4.0.md`。构建、安装器验证及远程 Release 状态以本节最终记录和 GitHub Release 为准。
- **验证**　Windows x64 Release 构建成功，0 警告/0 错误；Core/WinUI 642/642、Avalonia 349/349 通过。启动安装包内构建后窗口标题为 PrismWave、文件版本为 2.4.0，进程响应正常。
- **打包/安装器验证**　使用 `.\tools\build_installer.ps1 -Version 2.4.0`。隔离安装验证安装了 233 个文件，显示版本 `2.4.0+f4ae843884053e84f1ca5b31c07000e48f97ebb4`，随后成功卸载。验证结束后系统原有 `D:\PrismWave\` 的 2.2.0 与 R502 安装记录均保持不变。安装包 SHA-256：`6D7620BAA20BF1458CAB81095A8A2A92D21269F3D2BB1DBD81B658E321D9FEF2`。
- **GitHub 同步**　提交 `f4ae843884053e84f1ca5b31c07000e48f97ebb4` 已同步至 `main`，标签 `v2.4.0` 指向该提交。GitHub Release `v2.4.0` 已正式发布并设为最新，包含 Windows x64 安装器与 `.sha256` 校验文件；GitHub 返回的安装器 digest 与本地 SHA-256 一致。

## 2026-12-15 专辑与艺术家封面物理悬停（main 开发版）

- **效果**　专辑方形封面和艺术家圆形头像共用 `CoverTiltPresenter`：鼠标悬停时以中心为支点最多倾斜 10°，卡片放大约 5%，投影与反光随受力位置变化；移出后约 320 ms 回正并轻微回弹。固定感应面避免投影边缘反复触发移入/移出，保留点击、键盘焦点和右键菜单。
- **布局**　`AlbumsPage`、`ArtistsPage` 的网格为投影边缘留出空间，按钮模板不再裁切封面。艺术家头像继续保持圆形裁切。长名称提示移到标题文字上，避免鼠标悬停时遮住封面。
- **验证**　真实带图 Headless/Skia 走查覆盖专辑和艺术家各 1280、1440、1600、1920 宽度，侧栏展开/折叠共 16 种布局；模拟中心、四角、跨卡片切换、移出回弹和卡片复用。Avalonia 全量测试 344/344 通过。压缩动图和截图证据在 `artifacts/library-tilt-20261215/`，`Library-cover-tilt.webp` 为 660,548 字节。

本文档帮助其他 AI 快速接手 `F:\Project\PrismWave` 开发（旧路径 `d:\Backup\Project\PrismWave_Next`、`c:\Project\PrismWave`）。项目主线为 **Avalonia 11 + Skia 跨平台音乐播放器**（由 WinUI 3 版本重写而来），服务层复用 `PrismWave.Core`。

## 2026-12-14 我的歌单管理、拼接封面与详情转场

- **歌单管理**　`PlaylistsPage` 的歌单卡片右键菜单与详情页右上角“更多操作”菜单新增「重命名歌单」「更改歌单封面」「删除歌单」。删除前有确认弹窗，只移除歌单条目，歌曲和音乐库文件不变。`UserPlaylistStore` 新增 `RenameAsync`、`DeleteAsync`、`SetCoverAsync`、`ResetCoverAsync`，写盘失败仍保持内存与原文件不变；读取失败时所有修改继续被阻止。
- **封面**　`UserPlaylist.Cover` 为空时保持原有 `PlaylistArtwork` 自动取色设计（取第一首歌封面配色，按歌单 ID 固定构图）。用户在「更改歌单封面」中手动选择「拼接封面」后，从歌单中选 4 首不重复歌曲，按 2×2 拼接并缓存；少于 4 首时选项禁用且保存被 store 拒绝。选择器按曲目 Id/Path 持久化，移除所选歌曲导致拼接不足 4 首时自动清掉拼接封面并回到默认封面。旧版不含 `Cover` 字段的 `playlists.json` 继续兼容。
- **转场**　`PlaylistsPage` 的画廊与详情改为 `AnimatedReveal` 相互切换（横向位移 + 淡入淡出），进入、返回和快速反向切换均可逆，并遵循页面动效开关；详情退出动画结束后才隐藏旧视图。详情页新增“更多操作”按钮。
- **实现文件**　`Infrastructure/UserPlaylistStore.cs`、`Controls/Media/PlaylistArtwork.cs`、`Views/Library/PlaylistsPage.axaml(.cs)`、`Views/Library/Dialogs/PlaylistCoverDialog.axaml(.cs)`、`Core/ViewModels/Settings/SettingsText.cs`。
- **验证**　Avalonia 测试 341/341（新增歌单改名/删除/封面校验、失败回滚、拼接渲染、菜单操作、3 首限制与进入退出动画测试），Core/WinUI 测试 642/642，合计 983 项通过；Avalonia 构建 0 警告 0 错误。未打包、未修改版本号或标签。
- **待确认**　尚未进行真机鼠标走查（遵循 AGENTS 第 1 条）；建议在真实封面、在线封面、200% DPI 与浅色/深色主题下检查拼接封面缩略图与弹窗动效。

## 2026-12-14 PrismWave 2.3.0 开发版

**后续只在 `main` 开发 Avalonia 版。** 本次同步源码、测试和文档，未打包、未创建 `v2.3.0` 标签或 GitHub Release。现有安装包仍为 [v2.2.0](docs/releases/v2.2.0.md)（`2cb5e4c`）。下方各日期的发布和测试记录仅描述当时状态。

- **分支整理**　移除远端 `WinUI`（`10db6ce`）和 `WinUI.new`（`e56719b`）。两者未合入 `main` 的 29 个提交均可从现有标签 `v1.1.2` 追溯。`main` 内的 `src/PrismWave.WinUI/` 保留作行为对照，`tests/PrismWave.WinUI.Tests/` 仍承担共享 Core 的回归测试。
- **库**　`LibraryPage.axaml` 将标题改为“库”，同一行放置搜索框和管理文件夹、添加文件夹、重新扫描、播放全部四个 SVG 图标按钮。保留悬停提示和辅助功能名称。播放全部使用当前筛选结果。
- **我的歌单**　`PlaylistsPage` 使用与专辑一致的虚拟化卡片网格，支持搜索、新建、右键菜单和详情页，按 Esc 返回。`PlaylistArtwork` 只从第一首歌的封面取色，按歌单 ID 固定渐变构图。空歌单和缺图时用稳定的备用配色。首曲封面变化后重新生成并缓存。
- **艺术家**　`LocalMusicScanner` 读取全部表演者和首位专辑艺术家。`ArtistCredits` 规范化空白、大小写和合作署名，保留曲目的原始显示名。例如 Daniel Caesar 与 Bon Iver 的合作曲会收录到两人的卡片中。特殊组合名和同名艺人仍可能误分或合并。
- **照片**　`ArtistPhotoService` 在联网时按规范化后的同名结果匹配网易云音乐和 Deezer 照片。右键圆形照片卡片或点击详情头像可在线搜索、手动选图或本地导入。手动照片优先，保存在 `%LOCALAPPDATA%\PrismWave\artist-photos`。
- **专辑重命名**　按专辑艺术家和专辑名区分专辑，缺少专辑艺术家时取首位表演者。卡片右键改名后，`LibraryService.Rename.cs` 先在同目录副本写入并回读所有本地曲目的 `Album` 标签，再替换原文件。批次失败时尝试回滚，恢复失败会保留备份并报告路径。在线曲目只更新本机记录。同步刷新收藏、歌单、当前曲目和队列。

### 验证与待确认项

- Avalonia、Core 及安装器默认版本为 `2.3.0`，两个程序集和文件版本均为 `2.3.0.0`。Release 构建 0 警告、0 错误。Core/WinUI 642/642、Avalonia 333/333，共 975 项通过，0 失败、0 跳过。
- Headless/Skia 对五个视图检查了九种布局，共 45 张截图。实测获取 12 位艺术家的照片并验证在线选图保存。临时 WAV 覆盖重扫、合辑、同名专辑隔离、只读文件和失败回滚。未改动用户音频。详见 [QA 记录](docs/qa/2026-10-10-avalonia-ui-test-findings.md)。截图与日志仅存本机 `artifacts/library-cards-20261214/`，升级后的测试结果在 `version-230/` 子目录。
- Windows 原生文件选择器尚未手动走查。本地图片解码、裁切和保存已验证。其他音频格式的批量改名还需用样本确认标签可写性和临时空间需求。

## 2026-12-14 PrismWave 2.2.0

- 本版包含下方首页推荐、每日专辑、歌词焦点、封面悬停、搜索分批返回及曲库高亮改动。下文的未发布状态为各开发阶段记录。完整版本说明见 [v2.2.0](docs/releases/v2.2.0.md)。
- 首页推荐两列共享 `Playback.CurrentTrack`。在 `TrendingSongList` 中通过 `HomeViewModel.RecommendationTrack` 生成与播放队列相同的身份信息，先匹配整个批次中的来源路径，再按 ID 匹配。换批只更新显示，不改队列。
- 咪咕封面补齐相对路径，缺图时在同次搜索的其他来源中匹配。搜索框及分组内移除加载动画，结果区底部只显示一组 `SearchWave`。详见 [UI 验证记录](docs/qa/2026-10-10-avalonia-ui-test-findings.md)。
- Release 构建 0 警告、0 错误。Core/WinUI 631/631、Avalonia 318/318 通过。安装器由 `tools/build_installer.ps1 -Version 2.2.0` 生成，安装包、校验文件和本机验证结果在 `artifacts/release-v2.2.0/`。GitHub 发布正文沿用中文条目，末尾追加最终安装包的 SHA-256。

## 2026-12-13 FullPlay 封面悬停（main 开发版）

鼠标悬停在 FullPlay 封面上即可倾斜。以封面中心为支点，鼠标所在一侧下沉，对侧翘起。移到中心会放平，移出后约 320 ms 回正，期间轻弹一次。柔和投影和反光随倾角变化，回正后消失。关闭页面动效会立即复位。

- `FullPlayPage.axaml` 保留外层 `FullPlayCover` 的双击换封面和播放/暂停缩放（1.0 ↔ 0.93）。`CoverTiltPresenter` 在固定感应区读取鼠标坐标，只变换内层 `Plate`，避免边角下沉后反复触发移入和移出。保留 `Viewbox.ClipToBounds=False`，让翘起的边缘和阴影完整显示。
- `CoverTiltMotion.cs` 按距中心的距离计算力度，四角最大倾角 10°，透视距离为边长的 3.2 倍。跟随采用临界阻尼，移出时回弹约 5%。`RequestAnimationFrame` 在姿态稳定后停止调度，控件卸载时取消旧回调。封面图继续由 `StableCoverImage` 加载及淡入。
- Release 构建 0 警告、0 错误。Avalonia 全量 310/310 通过，含封面相关定向测试 10/10。本轮未改动 Core，未重跑 Core/WinUI。测试覆盖四角与边缘、中心固定、60/120/144 Hz 模拟帧间隔、快速反向、双击事件、暂停缩放、切歌换图、关闭动效及卸载。
- Headless/Skia 已验证 1280、1440、1600、1920 四种宽度与侧栏展开、折叠共八种布局。本机 `artifacts/fullplay-cover-tilt/` 中的 `avalonia.trx`、`tilt.trx`、`matrix.jpg` 和 `FullPlay-cover-tilt.gif` 仅作验证留档。动图取自页面渲染帧，鼠标位置为后期标注。
- **待实机验证** 在 Windows 200% DPI 下播放歌曲，沿封面四角移动鼠标并快速移出、移回，检查 GPU 渲染下的跟随手感、边缘投影和双击换封面。本次仅同步源码、测试与交接文档，未更新 v2.1.0 安装包或标签。

## 2026-12-13 首页与歌词改动（已提交至 main，`8f7bb8c`）

### FullPlay 只让正在唱的歌词清晰

`FullPlayPage.axaml` 曾显式关闭 `LyricsStageHost` 的非当前行模糊，`LyricsSceneController.ResolveTargetVisual` 也会在手动浏览时把模糊量清零。现已将 `InactiveLineBlurEnabled` 设为 `True`，手动滚动时也保留模糊。换行完成后，当前行清晰并保留逐字高亮，唱过和未唱到的行都柔和虚化。

- `LyricsLinePresenter.cs` 去掉了原来叠在模糊位图上的 18% 清晰文字。相邻行和远行都使用 `LyricsBitmapBlur.cs` 生成的缓存位图，采用双轴高斯模糊（σ = 1.9 DIP）。换行时清晰层按平方衰减，保留原有滚动动画。
- `LyricsDisplayTests.OnlyTheCurrentLyricKeepsSharpEdgesBeforeAndAfterALineChange` 对比同一行开启和关闭模糊时的像素边缘强度，覆盖换行前后及手动浏览。`FullPlayBackdropIntegrationTests` 检查页面开关，`LyricsSceneControllerTests` 检查手动浏览时的命中位置与模糊状态。
- Release 构建 0 警告、0 错误。Core/WinUI 629/629、Avalonia 301/301，合计 930/930 通过。`artifacts/fullplay-soft-blur-20261213/` 下有 `core.trx`、`avalonia.trx`、同句对照图 `soft-focus.png` 和四种宽度、两种侧栏状态的 FullPlay 截图。
- 已启动工作区 Release 版并确认窗口响应正常。截图来自 Avalonia Headless/Skia。**待实机验证** 在 200% DPI 下播放真实歌曲，观察 GPU 渲染时的换行过渡、长句横滚和手动浏览回中效果。

### 首页隐藏推荐理由，Play Now 改为「每日专辑」

- `HomePage.axaml` 不再显示「因为你喜欢……」等推荐副标题，保留「为你推荐」或「发现好歌」标题与「换一批」。原 Play Now 位置由 `EditorialFeature` 展示每日专辑，预览前三首。点击封面打开专辑详情，可整张播放，也可从指定曲目开始播放整张专辑。
- `OnlineHomeService.DailyAlbum.cs` 按北京时间选取当日专辑，优先使用 schema 8 首页专辑数据，候选不足时查询网易云新碟。只缓存曲目完整、至少三首且无重复的专辑。离线或请求失败时回退到 `daily-album.json` 中的有效缓存，无可用数据时隐藏板块。`HomeViewModel.DailyAlbum.cs` 处理加载与播放。
- 首页改动完成时 Core/WinUI 629/629、Avalonia 300/300 通过。`artifacts/daily-album-20261213/matrix/matrix.json` 记录了 1280、1440、1600、1920 四种宽度下侧栏展开和折叠共八种布局，均显示封面和三首预览，推荐副标题均已隐藏。

上述改动已随 `8f7bb8c` 推送至 main，未更新安装包。测试报告、截图和备份保存在本机 `artifacts/` 下。

## 首页「为你推荐」（2026-12-13，已合入 main，未发布）

Avalonia 首页保留「今日趋势」，原「全球热门」位置改为两列共十首歌，保留「换一批」，隐藏推荐理由。首次显示「发现好歌」，有收藏、自建歌单曲目或最近 90 天内有效收听三首不同歌曲后显示「为你推荐」。进入首页、换批或刷新时读取当前偏好。单击和右键「立即播放」使用当前批次建立队列，后续换批不会改写正在播放的队列。

- `ListeningHistoryService` 根据实际播放进度记分。听满 30 秒或半首的较短者得 1 分，达到 80% 提升到 3 分，近七天听过的歌主动重播并有效收听另加 4 分。单曲每天最多 10 分，30 天半衰期，保留 90 天。七天内两次手动快速跳过同一首歌扣 4 分并暂时排除。跳转、暂停、失败、单曲循环及 HITS 电台不会额外加分。
- `MusicPreferenceService` 从当前收藏和自建歌单分别加 10 分和 6 分。`MusicRecommendationService` 先返回可用的本地批次，按在线开关查询网易云相似歌曲、网易云或咪咕歌手作品，并发上限 3，联网预算 5 秒。支持跨日更新、请求失效、预生成下一批及网络失败时使用本地曲风候选。`RecommendationMixer` 默认按相似歌曲 5 首、歌手作品 3 首、曲风作品 2 首混合，候选不足时补位。按歌曲名与主歌手、同平台曲目 ID 去重，排除 Top 100，每位歌手最多两首，优先避开已收藏、已加歌单、近七天听过和前三批出现的歌。
- 推荐数据在 `%LOCALAPPDATA%\PrismWave\recommendations\` 下的 `listening.json` 和 `home.json`。设置 → 在线 → 为你推荐 → 清除听歌记录与推荐缓存，保留收藏和歌单。听歌记录留在本机，联网查询会使用选中的曲目 ID、歌名和歌手名。推荐不保存试听链接，沿用普通播放解析。保留 WinUI 旧页面绑定及前序搜索、Audius 封面和曲库高亮改动。
- Release 构建 0 警告、0 错误，Core 624/624、Avalonia 300/300，0 跳过。Headless/Skia 下 1280、1440、1600、1920 × 侧栏展开与折叠，滚动后各显示十首和十张封面，换批、队列和设置入口通过。五份真实首页缓存和内置数据分别连换四批，每份 40 首不同歌曲，与相应 Top 100 零重合。联网探针获取五首带封面的相似歌曲和十首歌手作品。本机 Release 原生窗口已启动，日志确认 Home，进程响应正常。截图来自 Headless，未评估长期推荐偏好命中率。
- 测试结果、探针、截图及备份在 `artifacts/home-recommendations-20261213/`，仅保留本机。推荐功能已随 `8f7bb8c` 推送至 main，未更新安装包。

## 最新修复：曲库末尾当前播放高亮错行（2026-12-12，未发布）

用户报告点击倒数第二首后音频播放正确，但倒数第七首和倒数第二首都高亮。此前几轮只调整 ListBox 选择和绘制，未处理歌曲身份冲突，因此没有解决根因。检查本机 `settings.json` 后确认，倒数第七首 `Lost Weekend` 与倒数第二首 `Flower In A Hurricane` 都是 `provider=Online`、空 `providerTrackId`，但来源 `Path` 不同。旧 `LibraryService.FromEntry` 把两者都生成为 `Online:`；`PlaybackRowSelection.FindCurrentIndex` 又优先按 ID 命中前一首，`IsCurrentItem` 按 ID 相等给每个同 ID 行加当前播放样式。这解释了错位和双高亮。

- `LibraryService.FromEntry` 在缺少 provider track ID 时改用稳定来源路径生成唯一 `TrackModel.Id`；保留空的 `OnlineProviderTrackId`，避免把合成键误当成真实服务端曲目 ID。
- `PlaybackRowSelection` 优先按唯一来源路径定位；路径或 ID 有重复时不再把所有同键行都标成播放行。
- Release build 成功，0 警告、0 错误；隔离输出位于 `src/PrismWave.Avalonia/artifacts/library-highlight-root-fix-20261212/build/`。已停止旧进程并启动新版本，PID 23768。
- 未运行测试；未提交、推送或替换发布包。代码快照在 `%TEMP%/PrismWave-library-highlight-before-fix-20261212/`，文档快照在 `%TEMP%/PrismWave-library-highlight-docs-before-root-fix-20261212/`。

## 最新修复：更新检查与网易云歌词（2026-12-12，发布后本地改动）

用户反馈检查更新失败、网易云逐字歌词搜不到。已完成代码修复与真实网络验证，详见 docs/qa/2026-12-12-update-netease-lyrics.md。用户随后明确要求同步代码并替换已有 2.1.0 setup：沿用版本号、release 和资产名，源码推送 main，v2.1.0 标签同步指向修复提交，再重建安装器并替换 setup/sha256 和发布说明。最终提交号与新资产校验结果由交付消息及本机验证记录提供。

- 替换前将原安装器、校验文件、release 元数据和原 tag 提交号备份到 artifacts/release-v2.1.0-replacement-20261212/previous-release/。不将本机 artifacts 上传到代码仓库。
- 2.1.0 同版本替换意味着已安装旧包的 2.1.0 用户仍需手动下载安装本次新 setup；数字版本检查不会将 2.1.0 判为高于 2.1.0。

- 更新检查保留官方 latest release API、安装器选择及稳定版校验；API 失败后改用官方 github.com/releases/latest 重定向取得稳定版本，失败与回退记录到 StartupLog。回退仅链接实际 release 页面，不猜测安装包。API 8 秒预算，回退 10 秒预算；尊重调用者取消，不硬编码本机代理或凭据。
- 本次生产 .NET 请求多次成功返回 2.1.0，未复现用户此前失败，故不能断言唯一根因；真实 API 响应匿名额度已用 50/60，验证了原来单点依赖和诊断缺失。强制 API 403 后，由真实公网官方 release 页面回退成功。
- 网易云原有 /api/song/lyric/v1 接口能提供 YRC，无需新第三方服务。网易云歌曲优先按 OnlineProviderTrackId、OnlineCandidateKey、netease:id 或 online://netease/id 取原曲歌词，缓存音频不影响 ID；优先有效 YRC，无 YRC 回退 LRC，不再丢弃整首。
- 手动歌词搜索改用 /api/cloudsearch/pc，使用实际输入关键词并展示非完全匹配候选；自动按元数据匹配仍要求歌名、歌手匹配及已知时长相差不超过 10 秒。网易云 LRC 也参与自动行级回退，与 LRCLIB 并发。
- 真网验证 ID 185809 / 33894312 / 1824045033 分别得到 420 / 394 / 659 个逐字片段。日志中的“病懨懨”两个版本 ID 3451456590 / 3453809889 目前接口均只返回 LRC（46 行），没有 YRC；源码修复不能创造源站没有的逐字数据。
- 顺序全量 Release 测试 Core 574/574、Avalonia 277/277；备份与真实服务探针位于 artifacts/update-lyrics-fix-20261212/，仅保留本机，不提交。

## 2026-12-12 PrismWave 2.1.0

用户授权提交代码并发布新版本。正式版本统一为 2.1.0，AssemblyVersion/FileVersion 为 2.1.0.0；更新 Avalonia、Core、版本回退、安装器默认版本、README 与 docs/releases/v2.1.0.md。历史更新测试中的 2.0.0 fixture 保留，用于验证旧版升级。

- 启动文字由 64px 调至 88px，按最终要求使用与 FullPlay 歌词一致的 Segoe UI Variable Display / Segoe UI Bold；保持原入场/合字/右出动作与关闭动效支持。Nunito 尝试已撤回，不随程序打包。
- 发布前 Release 全量：Core 559/559、Avalonia 277/277，0 失败/跳过；四宽度×侧栏两态启动动画与歌词矩阵截图均已生成。测试和打包证据位于 artifacts/release-v2.1.0/，仅保留本机。
- 使用 tools/build_installer.ps1 生成 Windows x64 自包含安装器及 .sha256，内置 .NET 10/Skia/libmpv；沿用安装 AppId、默认 D:\PrismWave（无 D 盘则 C:\PrismWave）及 /UPDATE 行为。
- 安装器先在工作区临时目录验证安装、逐文件校验、原生启动和卸载；正式包在源码提交后重建，使程序集信息中的提交号与 v2.1.0 标签对应。最终资产校验与远端提交号由发布交付消息提供。
- Release 标题 PrismWave v2.1.0，文案沿用此前中文条目和文末安装包 SHA-256；仅上传 PrismWave-Setup-2.1.0.exe 与 .exe.sha256，正式发布后设为 latest。源代码、README 与交接文档提交到 origin/main。
- 前一批交互/属性/歌词改动已于 ea0e85a 推送。以下“不发布”及“尚未提交”均为此前阶段历史状态，以本节 2.1.0 发布要求为准。

---

## 本次 GitHub 交付（2026-12-12，前一批源码提交）

本次提交包含上次提交之后的交互/播放行高亮修复、启动动画、在线解析与账户资料修复、原生右键菜单和独立歌曲属性页，以及 FullPlay 歌词大小设置、单行横向滚动和最终位置微调。以下各阶段“未提交”是当时状态，以本节交付范围为准。

- 目标：shanbei2033/PrismWave 的 origin/main；不创建 Release、tag 或安装包。
- 用户最后要求歌词再下移 20px，最终 ActiveLineVerticalOffset 从 76 改为 56 DIP，即相对最初位置上移 56px；点击定位及页面矩阵测试同步更新。
- 包含 src/、tests/、本次四份 docs/qa 报告及本交接文档。artifacts 的测试截图、TRX、原生探针、备份和诊断数据仅保留本机，认证信息不写入源码、文档或远程 URL。
- 最终验证：Core 保留本次歌词设置实现后的全量 559/559（位置微调未改 Core）；位置微调后重新执行 Avalonia 全量 277/277，0 失败/跳过；Release 构建 0 警告/错误。四宽度×两种侧栏×三档字号的最终页面证据位于 artifacts/github-handoff-20261212/final-screenshots/，TRX 位于 final-test-results/。暂存内容 diff 检查、凭据模式检查及诊断产物排除检查均通过。
- 具体提交号与远端推送校验结果由本次最终交付消息提供；此文档随源码提交，避免为嵌入自身提交号再生成额外提交。

---

## 最新接手重点：2026-12-12 FullPlay 歌词显示

用户要求歌词更大、歌词设置中可调大小、长行不换行而随播放横向显示，以及当前行上移约 70–80px。已完成，详见 [歌词显示 QA](docs/qa/2026-12-12-lyrics-display.md)。

- FullPlay 默认 48px；设置 → 歌词 → 歌词显示大小，32–72px，保存并立即生效，退出重进恢复。SettingsSnapshot 新字段放在尾部，兼容旧 JSON。
- LyricsStage 在 FullPlay 启用 SingleLine、最终 56 DIP 上移（用户要求在 76px 版本下移 20px）；点击命中同步偏移。通用舞台默认仍为 42px 和原换行行为。
- 长行按照播放/逐字进度水平移动，暂停保持、跳转重算，短行不动；所有绘制层一起移动。MaxTextWidth 必须用 PositiveInfinity，0 在当前 Avalonia 实测产生空布局，不要按 XML 注释改回 0。
- 本轮全量 Core 559/559、Avalonia 277/277；Release 0 警告/错误，diff 检查通过。四种宽度 × 两种侧栏状态 × 三档字号的 FullPlay 和对应设置页渲染证据位于 artifacts/lyrics-display-20261212/。未使用 computer-use，未提交/推送/发布。

---

## 最新接手重点：2026-12-12 原生菜单不可见根因

用户反馈前轮修复后仍看不到右键菜单。已用生产 App 主题和 Windows 原生窗口复现真正根因：FluentAvaloniaTheme 不提供 Avalonia ContextMenu/MenuItem 模板，IsOpen=true 但 Template=null、尺寸为零。之前 TestApp 加载 FluentTheme 掩盖问题。详见 [原生菜单修复报告](docs/qa/2026-12-12-native-context-menu-fix.md)。

- TrackContextMenu.Build 局部加载 FluentTheme，为菜单及子菜单提供模板；不要删除这行，也不要仅以 IsOpen 验证菜单可见。
- TrackContextInput 直接接收 Tunnel 右键按下/释放，释放后 Input 优先级打开；不再依赖 Control 在未处理释放时才合成的 ContextRequested。保留键盘、长按、空白忽略和不改变播放状态。
- 生产主题缺失回归已做失败基线复现；原生 Windows 消息路径验证曲库/搜索弹出实际非零 PopupRoot，并原生点击进入正确歌曲属性。原生子菜单程序化展开验证尺寸；悬停由 Headless 覆盖。
- 本轮 Avalonia 266/266，Release 构建 0 警告/0 错误，diff 检查通过；Core 未修改、未重跑。证据 artifacts/context-menu-native-fix-20261212/。仍未提交/推送/发布，未使用 computer-use。

---

## 最新接手重点：2026-12-12 右键菜单与属性页

用户澄清右键直接显示“添加到我最爱的 / 我的歌单 / 添加到库 / 属性”，仅“我的歌单”展开子菜单；属性进入独立页面并返回原列表。已实现，仍未提交或发布。详见 [本轮 QA](docs/qa/2026-12-12-context-menu-properties.md)。

- TrackContextInput 统一普通歌曲列表、虚拟搜索与队列右键；使用 Bubble 的 ContextRequested，按指针命中歌曲，键盘请求允许聚焦/选中项，空白不使用旧选中项；右键不触发播放或改变播放行高亮。原 TrackListInteraction 仅保留播放输入并委托菜单处理。
- 新增 TrackProperties 路由、ShellViewModel.ShowTrackProperties(TrackModel)/PropertiesTrack、只读 TrackPropertiesViewModel/Page，替换旧属性弹窗。展示实际目标歌曲的封面与十一项元数据，未知显示“未知”，长路径换行、文本可复制。
- Shell 临时保留原页实例、滚动、焦点、队列及沉浸页，返回恢复；属性中开播放器再返回保留原目标。主导航离开或 Shell 卸载清理临时引用。
- 新增 Avalonia 26 项及 Core 2 项；最终 Core 553/553、Avalonia 264/264，合计 817/817；Release 构建 0 警告/0 错误，diff 检查通过。实际生产菜单回调和隔离服务覆盖十类界面，属性页验证四宽度×侧栏两态。证据 artifacts/context-menu-properties-20261212/，仅本机保留。
- 全程未使用 computer-use；Headless 测试与渲染检查已完成，原生 Windows 右键弹出效果留给启动后的 Debug 应用手动验收。下文 782/752 等测试数量为此前阶段记录。

---

## 最新接手重点：2026-12-12 交互修复与启动动画

用户要求派出 8 个子代理修复 8 项问题，主代理负责启动动画和统一验证；全程禁止 computer-use，完成后启动当前 Debug 应用供用户手动检查。详情见 [本轮 QA 报告](docs/qa/2026-12-12-interaction-startup-fixes.md)。

- 修复库、收藏、专辑/歌手详情与歌单的播放高亮：按用户最后澄清，使用整行背景与左侧指示条，歌名保持正常颜色。PlaybackRowSelection 同步当前播放与列表选中项，同时匹配 ID 与稳定 Path，适配 occurrence ID、列表重建及停止清除。
- FullPlay 进度与音量未填充轨道底色改为局部 #40FFFFFF；移除窗口左上角 logo/文字，侧栏品牌改为 PrismWave，保留系统按钮和拖动功能。
- 封面搜索固定卡片与文本行尺寸，长标题/艺人/来源单行省略；歌词搜索改为与封面相同的居中 ContentDialog，自动填当前歌名，取消/切歌丢弃旧请求。
- 在线解析取消跨来源三个候选的饥饿问题，维持每源最多两个、4 秒候选超时与 12 秒总预算；失败 pinned 候选排除在重试之外。真实生产解析/原生播放 smoke 已验证一首完整在线流，源端付费限制仍然存在，未量化整体成功率。
- 网易云 QR 成功补取公开 profile，恢复会话保留昵称/头像，设置页绑定真实头像；尚未真实重新扫码验证。
- StartupIntro：Prism 左入、Wave 上入、中心合字后整体右出，约 1.6 秒；帧驱动 Transform，无逐帧布局。MainWindow 在动画完成后创建 Shell，启动更新检查随后执行，避免主页创建干扰运动。尊重动效关闭偏好；只播一次，退出停止回调。
- 验证：Core 551/551、Avalonia 231/231，共 782 项；最终启动时序调整后定向 17 项再次通过。生产 App/MainWindow/Shell Headless 四宽度×侧栏两态×Shell/FullPlay 共 16 变体通过。Release 构建 0 警告/0 错误。原生窗口与 Headless 分帧证据留在 artifacts/bugfix-20261212/，不提交诊断产物。
- 2026-12-12 续接验证：修复 PlaybackRowSelection 的 Avalonia 属性取值编译错误；歌曲交互 14/14（含四宽度×侧栏两态），Avalonia 全量 238/238，Release 构建 0 警告/0 错误。证据 artifacts/row-highlight-correction/。Core 本次未修改，未重跑其全量。
- 当前为工作区改动，尚未提交/推送/发布；下文 752 项及先前“本批次提交”描述属于上一轮已提交的历史。

---

## 本批次交付范围（2026-12-12）

- 提交目标：GitHub shanbei2033/PrismWave 的 main 分支，包含代码审查修复、组件内存优化、进程内存优化、回归测试和三份 QA 报告；不创建 Release。
- 最终验收：Core 545/545、Avalonia 207/207，0 失败、0 跳过；Release 构建 0 警告、0 错误。仅整理交接文档后不重复全量测试。
- 性能边界：首页短时对照驻留内存下降约 46.76MiB；FullPlay 播放态未证实显著稳定下降；实际屏幕 FPS、长期播放和真实扫码登录仍待验证。
- 排除内容：artifacts 下诊断转储、测量构建、备份与撤回实验不入库；认证信息不写入源码、文档或远程 URL。最终提交号与推送结果由本次交付消息给出。

---

## 最新接手重点：2026-12-12 进程级内存优化

用户要求整个进程尽可能低占用，保持现有功能且禁用 computer-use。详见 [进程级内存优化报告](docs/qa/2026-12-12-process-memory-optimization.md)。

- 保留：mpv 首次播放时初始化；所有状态轮询、停止、音量和未播放的设备偏好变更均不加载原生引擎。初始化失败回到原有播放错误状态，dispose 不创建/复活引擎。
- 保留：主程序 runtimeconfig 配置 System.GC.ConserveMemory=5；不硬限内存、不手动 GC、不裁剪工作集，不改音质、分辨率、动画或网络缓冲。
- **已撤回** FullPlay 原生像素直接写入实验：像素正确但 Release 配对基准显著变慢。FullPlayColorField.cs 已恢复原样。不要重新应用 artifacts/process-memory-20261212/DiscardedFrameExperiment.cs.txt 或该目录下 optimized-final/ 构建；process-comparison-final.csv 与 launch-final.csv 对应撤回实验，不是交付数据。
- 修正原生编解码连续加载测试探针的旧 EOF 污染：下一次 load 前 stop 并排空旧事件。产品解码器未改。
- 最终回归 Core 545/545、Avalonia 207/207（752/752）；证据 core-final.trx、avalonia-final.trx。进程采样只认 process-comparison-deliverable.csv；完整测量范围/限制看报告。
- 最终干净短时对照：Home 40秒 Working Set 244.47→197.71MiB、Private 287.11→247.16MiB；FullPlay 40秒 305.30→315.53MiB，未证实播放态显著下降。数据与限制见报告。
- 本批次将代码审查、组件内存、进程内存改动及三份 QA 报告一并提交至 origin/main；不创建 Release、tag 或安装包资产。artifacts 诊断转储、构建和备份仅保留在本机。

---

## 最新接手重点：2026-12-12 内存优化

本轮新增内存优化，保留之前代码审查修改。用户要求尽可能降低内存且仍不使用 computer-use。详见 [内存优化报告](docs/qa/2026-12-12-memory-optimization.md)。

- CoverBitmapCache 从 128MiB 降到 32MiB、最多 512 条，4 个共享加载 worker；缓存命中不排队。StableCoverImage 仅挂载后启动缓存未命中的加载，回收/切源取消消费者；无人需要且尚未开始的任务跳过，其他共享消费者受保护。已开始的共享加载仍可完成并缓存，淘汰不 Dispose 其他控件在用的位图。
- LyricsStage 不再预建全曲高亮布局，LyricsLinePresenter 绘制需要时创建。隐藏行释放可重建高亮、逐字几何和模糊图；卸载清理所有文字布局，重入恢复。基础布局保留以保证点击和滚动定位。延迟/预先布局逐字高亮像素一致测试通过。
- 已知长度封面响应直接读最终数组；音频磁盘缓存使用池化 64KiB buffer；在线搜索缓存限 128、地址缓存限 256，新增活动时清过期项；二维码刷新/关闭释放自有 Bitmap。
- 不降低封面解码尺寸、动画、字体、音频质量、缓存缓冲时长，不使用定时 GC 或裁剪工作集。32MiB 是缓存像素引用预算，不是整个进程内存上限；较旧列表可能从磁盘重解码。

可复现合成场景：96 张 512px 封面缓存持有 96MiB → 32MiB；24 请求峰值 worker 24 → 4；600 行初始高亮布局 600 → 0，歌词场景累计分配 27,937,152 → 20,359,712B，托管保留量仅小幅降低。4MiB 已知长度下载分配 4,194,568B。原始 TRX/备份在 artifacts/memory-optimization-20261212/，不进源码提交。

**本阶段全量：Core 540/540、Avalonia 207/207，合计 747/747，无跳过；最终交付为顶部 752/752。** 两工程顺序构建。本阶段改动纳入本批次源码提交，不创建 Release。尚未完成相同用户操作轨迹的长期 Working Set/GPU 对照与真实扫码登录验证，不能声称进程总内存下降 75%。完成构建测试后重新启动工作区 Debug 应用。

---

## 本轮接手重点：2026-12-12 代码审查

用户要求审查 bug 与性能，在保留现有功能的前提下修复；持续要求不使用 computer-use。本轮使用终端、可控异步服务、Avalonia Headless 和本机 CPU 基准。完整问题表、修复、性能与边界见 [代码审查报告](docs/qa/2026-12-12-code-audit.md)。

- 已修搜索保存历史前后的请求竞态、空提交卡忙碌、历史写盘失败中断搜索；统一音乐时长解析，03:00=180 秒，并覆盖长分钟/小时及无效元数据。
- 已修在线专辑旧响应覆盖和加载失败卡状态；重复添加在线曲目保留收藏，未配本地目录时恢复收藏顺序；专辑/歌手查询复用分组索引，曲库重排移除平方级查重。
- 凭据按路径共享异步锁、异步 IO 和临时文件替换；取消和损坏文件不覆盖原数据；仍沿用原 JSON 格式，锁只覆盖同进程。损坏 settings.json 在恢复默认/迁移配置前保留 .corrupt. 副本，读取权限异常不再当作空配置。
- 封面淡入结束后释放旧图，卸载控件清除位图强引用，重新挂载复用缓存；相同尺寸/圆角不再重复分配裁剪几何。保留现有 180ms 淡入和共享位图所有权。
- 测试修正：公共 512px logo 断言；资源测试显式初始化 Avalonia；队列动画用可控帧时间检查中间帧；Avalonia 测试集合串行，隔离共享 Dispatcher/资源/输入状态。

最终验证：Core **538/538**，Avalonia **197/197**，合计 **735/735**，无失败、无跳过。两个工程顺序构建，避免共享 Core obj 文件锁。最新 TRX 为 artifacts/code-audit-20261212/core-verified.trx、avalonia-serial.trx；同目录保留失败复现、修改前备份与 benchmark 源码/CSV，不随源码提交。

本机 20,000 首合成曲库：重排核心循环中位 1107.111ms → 2.519ms；100 次专辑查询 29.759ms → 0.009ms，分配 127,220,864 → 13,664 字节。基准范围与限制详见报告，不是端到端 UI 耗时或实际 FPS。

待测项目：远程封面每次写盘后的目录扫描/排序、FullPlay 实机 GPU/屏幕帧率与首开时间、重复预模糊缓存、大曲库批量更新、真实网络和音频设备。未把这些候选优化宣称为已修复 bug，也未扩大修改。

本阶段改动纳入本批次源码提交；此前提交 ba1d2a3 是上轮 FullPlay 修复。没有创建 Release。以上 735 项为代码审查阶段验证，747 项为组件内存阶段验证；最终交付以顶部 752 项结果为准，下文 2026-12-11 数据为历史记录。

---

## 0. 当前状态

| 项目 | 状态 |
|------|------|
| 工作目录 | `F:\Project\PrismWave`（当前 Codex 工作区；旧环境路径仍见下文） |
| 主分支 | `main`（Avalonia 版，唯一开发分支） |
| 开发版本 | `2.4.0`（2026-12-15 发布） |
| 共享服务层 | `src/PrismWave.Core/`（Infrastructure / Models / Services / ViewModels，UI 无关） |
| Avalonia UI | `src/PrismWave.Avalonia/`（Avalonia 11.3.12 + FluentAvalonia 2.5.1 + CommunityToolkit.Mvvm） |
| WinUI 对照版 | `src/PrismWave.WinUI/`（旧版实现，保留作行为对照，不再新增功能） |
| 测试工程 | 2026-12-16 Release 全量通过，Core/WinUI 667/667、Avalonia 359/359 |
| 播放后端 | `native/libmpv-winui/libmpv-2.dll`（完整解码版，支持 MPV 自动/WASAPI 共享/WASAPI 独占） |
| DSD 播放 | `native/windows_dsd/bass.dll` + `bassdsd.dll` + `bassasio.dll` |
| 推荐生成器 | 独立仓库 `shanbei2033/prismwave-hits`（schema 8 每日首页） |
| 重写方案文档 | `docs/superpowers/specs/2026-10-09-avalonia-crossplatform-ui-rewrite.md` |
| QA 记录 | `docs/qa/2026-10-10-avalonia-ui-test-findings.md` |
| GitHub Release | [`v2.4.0`](https://github.com/shanbei2033/PrismWave/releases/tag/v2.4.0) |

Avalonia 重写 Phase 0-7 已全部完成（最终代码提交 `7d62c82` 及其后的实测修复），具备完整本地曲库、在线搜索/播放、歌词舞台、HITS 电台、收藏管理和设置功能。最新回归结果见上表。下文各轮测试数量仅代表对应日期的结果。

2026-10-10 第五轮（P5 系列，见 QA 文档）完成性能与歌词体验专项：主路由页面实例缓存、专辑/搜索列表虚拟化（fa:ItemsRepeater）、封面解码位图 LRU（CoverBitmapCache 128MB）、全站封面按显示尺寸降采样、FullPlay 歌词延迟加载、歌词 42px Bold + 降采样管线真模糊（均匀晕开）+ RequestAnimationFrame vsync 帧循环。

2026-10-11 第六轮（歌词模糊重做 + FullPlay 功能补齐）：歌词模糊改为**原尺寸真高斯核分离卷积**（σ=1.9 对齐 WinUI BlurAmount 档位）+ 模糊底叠 18% 清晰文本（对齐 WinUI CrispOverlayOpacity），经历 σ=16（用户嫌"运动模糊"）→ σ=4（嫌太浓）→ σ=1.9 的多轮参数收敛，**但用户最终评价仍不如 WinUI 版观感，歌词模糊特性待继续修**（见"已知待优化项"）。修复歌词舞台无法滚动/点击（Background=null 不参与命中测试）；修复点击歌词跳转后浏览态卡死；修复卡拉OK双行同亮（Core duration≤0 行 progress 恒 0 + Avalonia 高亮白字透明度乘 activation 衰减）；歌词行距收紧（LineGap=2、MinimumLineHeight=52、行内余量 +4，比 WinUI 基线 28/68/+16 更紧凑，用户偏好）。补齐 FullPlay 封面功能：双击封面弹出在线封面搜索替换（新建 Avalonia 版 CoverSearchDialog，FluentAvalonia ContentDialog + Core CoverSearchViewModel，Apple/Deezer/MusicBrainz 三源）；封面播放/暂停缩放动效（0.93↔1.0，270ms SplineEasing(0.2,0.7,0.2,1)，对齐 WinUI HITS 页）。458 项测试全部通过。

2026-12-11 logo 与 Release 同步：使用 `D:\Backup\Project\PrismWave\1.png` 作为新软件 logo，清理透明边缘并生成 `assets/logo.png`（512×512 RGBA）与多尺寸 `assets/logo.ico`（16/24/32/48/64/128/256）。Avalonia 主窗口标题栏改用 PNG logo，窗口图标与应用 `ApplicationIcon` 改用 ICO，并通过 `LogoAssetTests` 校验嵌入资源头；旧 WinUI logo 资源保持不变。

同日更新 `tools/setup.iss`：安装器图标改为 `assets/logo.ico`，默认安装目录改为有 `D:` 盘时的 `D:\PrismWave`，没有 `D:` 盘时回退到 `C:\PrismWave`。使用 Inno Setup 6 与 .NET 10 发布了 Windows x64 自包含安装包，并用新构建覆盖 GitHub `v2.0.0` Release 的 `PrismWave-Setup-2.0.0.exe` 和 `.sha256` 资产。代码提交为 `9b9e8c3`，已推送到 `origin/main`；安装包 SHA-256 为 `066028F0F6EDC152161111461A892E9583E03E63A58317AC1095876A26C83E36`。

### 2026-12-11 FullPlay 与播放交互修复（本轮接手重点）

工作区为 `F:\Project\PrismWave`，分支 `main`。用户要求推送相关代码与本交接文档，**本轮不创建 Release、不打发布 tag、不更新安装包资产**。调试版已按要求通过终端启动并确认存活。用户明确要求**不要使用 computer-use**，后续使用 Headless/Skia 渲染、像素断言、分帧截图和终端验证。

- **收起时背景突然消失的根因。** `FullPlayColorField.cs` 自定义绘制直接使用 `lease.SkCanvas.DrawImage`，不会自动应用 Avalonia 画笔透明度；父级 opacity 已到 0.1 时，背景仍完全不透明，最终 `IsVisible=false` 才整块消失。现已在每次绘制时将 `lease.CurrentOpacity` 应用到 `SKPaint` alpha，缓存帧也能正常淡出。修复前两项像素回归稳定失败，修复后通过；半透明时红通道 142 → 71。
- **退场与快速反向。** `AnimatedReveal` 使用 `RequestAnimationFrame`，反向时保留上一显示帧并以 revision 丢弃旧回调，长帧间隔单次最多推进约 33ms；FullPlay 退出为 280ms smoothstep。`ShellPage.HideFullPlayAsync` 仅在这一次确切的退场任务完成后清理内容，处理快速开/关/开/关及内层交叉淡化。不可见 `PageTransitionHost` 直接落到目标状态，避免叠加进入动画。
- **背景与性能。** 新增 `FullPlayBackdrop`、`FullPlayArtworkProcessor`、`FullPlayColorField`：后台解码封面、提取颜色并预模糊，以 192px 宽 half-float 色场生成连续慢速混色，Skia 放大并抖色，避免圆形光晕与明显色阶。移除固定 30Hz timer，改为跟随窗口动画帧；后台最多一个生成任务，隐藏/卸载/禁用动效时停止并丢弃过期结果。RGB 共用采样坐标与权重，使用向量插值；immutable 位图减少转为 `SKImage` 的拷贝，引用计数保护仍在渲染队列中的帧。
- **前序会话的交互修复一并保留。** 新增 `PlaybackSeekSlider` 并用于底栏和 FullPlay：拖动预览不受播放采样覆盖，松开只提交一次 Seek，捕获丢失或切页取消预览，支持键盘并在切歌/超时后复位，防止乐观确认后迟到旧采样造成跳回。首页榜单移除每行多余“更多”按钮及废弃处理器，保留右键菜单。FullPlay 返回按钮保持透明并保留键盘焦点提示。
- **歌词模糊（历史）。** 2026-12-11 曾在 FullPlay 显式关闭非活动行模糊。2026-12-13 已重新启用，详见文首本次交接。

验证结果与局限：

- 2026-12-11 Avalonia Debug 构建成功，全量回归 **190 passed / 0 failed / 0 skipped**（约 53 秒）。Core/WinUI 458 项历史基线本轮未执行。
- 新增测试类：`FullPlayArtworkProcessorTests`、`FullPlayBackdropIntegrationTests`、`FullPlayBackdropLifecycleTests`、`FullPlayBackgroundPerformanceTests`、`FullPlayTransitionRegressionTests`、`SeekDragRegressionTests`、`TrendingSongListInteractionTests`。
- 真实 FullPlay 页在 980/1440 宽度采集 0/80/140/200/260/280ms 退场截图并断言背景像素；另有 1280/1440/1600/1920 四宽度背景与控件布局测试。真实页像素预期需计入 Grid 底色和背景逐层透明合成，不能只将最终 RGB 乘一次 alpha。
- 120Hz 时间戳回调测试覆盖逐帧请求、旧循环失效、隐藏/重新显示和禁用动效。**这是调度回归验证，不是实机 120 FPS 测量。** 尚未测量实机 GPU/屏幕 FPS，未完成本轮四宽度 × 侧栏双态的原生窗口截图矩阵；不要将 Headless 通过等同于这些检查已完成。
- 一次同条件 Debug CPU 基准（1440×900 目标区域，60 帧）：常态中位约 4.28ms → 3.57ms，P95 7.07ms → 3.69ms；封面过渡中位约 6.39ms → 5.92ms。这是帧生成成本，不代表实际屏幕刷新率。
- 本机证据：`artifacts/fullplay-followup/current-baseline/`、`artifacts/fullplay-followup/animation-fixed/`（像素 CSV、耗时 CSV、完整页面分帧与 `fullplay-exit-filmstrip.png`）；TRX 为 `artifacts/fullplay-followup/test-results/fullplay-followup.trx`。这些生成物及修改前备份仅留在本机，不纳入此次源码提交。

复现命令：

```powershell
$env:PRISMWAVE_UI_EVIDENCE = 'F:\Project\PrismWave\artifacts\fullplay-followup\animation-fixed'
dotnet test tests/PrismWave.Avalonia.Tests/PrismWave.Avalonia.Tests.csproj --no-restore --nologo -v minimal --logger 'trx;LogFileName=fullplay-followup.trx' --results-directory artifacts/fullplay-followup/test-results
```

### 环境准备（本机特殊配置，必读）

```powershell
# 当前工作区：F:\Project\PrismWave；PowerShell；.NET 10 SDK 10.0.301。
# 旧机器本机（d:\Project\PrismWave，用户 shanbei，非 Admin）：.NET 10 SDK 10.0.401 为用户级安装，
# 每次 shell 会话必须先设（shell 会话间不保留）：
# $env:DOTNET_ROOT = "$env:LOCALAPPDATA\Microsoft\dotnet"
# $env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
#
# git：系统 PATH 无 git，使用便携版 d:\Tools\PortableGit\cmd\git.exe（2026-10-11 为推送解压安装）。
# 提交身份：-c user.name=shanbei2033 -c user.email=shanbei2033@users.noreply.github.com
#
# 旧机器 shanbei 配置（对照保留）：
# 全局 dotnet 10.0.301；git 为便携版 C:\Users\shanbei\PortableGit\cmd\git.exe
# github.com 直连被阻断时 push 需临时代理（Clash）：
# git -c http.proxy=http://127.0.0.1:7897 push origin main
```

### 构建、测试和启动

```powershell
# 构建与全量回归，依次执行
dotnet build src\PrismWave.Avalonia\PrismWave.Avalonia.csproj -c Release
dotnet test tests\PrismWave.WinUI.Tests\PrismWave.WinUI.Tests.csproj -c Release
dotnet test tests\PrismWave.Avalonia.Tests\PrismWave.Avalonia.Tests.csproj -c Release

# 启动工作区构建
dotnet run --project src\PrismWave.Avalonia\PrismWave.Avalonia.csproj -c Release --no-build
```

**强制规则：每次代码改动后都必须启动最新构建版验证效果，并按文首长期要求保留窗口。** 若旧进程锁定输出目录，先核对可执行文件路径，只正常关闭本次工作区中需要替换的测试实例，或改用独立输出目录构建并启动。不要按进程名批量强制关闭其他实例。

**运行时日志**：`%LOCALAPPDATA%\PrismWave\WinUI\startup.log`
**崩溃排查**：Windows 事件查看器 Application 日志过滤 "PrismWave"（.NET unhandled exception 带完整堆栈）。

如需本地打包，运行 `.\tools\build_installer.ps1`。脚本从 Avalonia 项目读取版本号；当前安装器版本为 2.5.1。发布过的版本不要在原位置重新打包。

**历史记录**　v2.0.0 的 2026-12-11 验证结果：安装器构建成功，Avalonia Release 测试 `129 passed / 0 failed / 0 skipped`；GitHub Release 资产 digest 与本地安装包 SHA-256 一致。不要把 GitHub token 写入本文件或提交到仓库。

---

## 1. 架构

```
src/PrismWave.Core/            UI 无关服务层（WinUI 与 Avalonia 共用）
├── Infrastructure/            Audio(mpv P/Invoke)/Lyrics(LyricsSceneController)/Persistence/...
├── Models/ / Services/ / ViewModels/   PlaybackViewModel 等共享 VM

src/PrismWave.Avalonia/        Avalonia UI（主线）
├── Views/                     Shell/Home/Search/Library/Player(Hits/Settings 同层)
├── Controls/                  Lyrics(LyricsStage 自绘)/Media(StableCoverImage)/...
├── Infrastructure/            AppServices 组合根

src/PrismWave.WinUI/           旧版 WinUI 3（对照基线，不新增功能）
```

- MVVM：ViewModel 在 Core（CommunityToolkit.Mvvm），Avalonia View 仅 XAML + 少量 code-behind。
- `AppServices` 是手工组合根——不要把 mpv/文件系统/网络请求塞进页面 code-behind。
- 歌词舞台由 `LyricsStage` 通过 `TopLevel.RequestAnimationFrame` 逐帧更新各行 `LyricsLinePresenter`。Core 的 `LyricsSceneController` 管理滚动动画（0.32 秒 EaseInOutCubic）、卡拉 OK 进度和手动浏览。FullPlay 启用非当前行模糊，稳态只绘制缓存的高斯模糊位图，当前行直接绘制清晰文字。
- 封面统一走 `StableCoverImage`（自带 CornerRadius 圆角裁剪、DecodeMaxEdge 降采样、位图生命周期管理），解码结果进 `CoverBitmapCache`（进程级 LRU，32 MiB，最多 512 条，key=maxEdge|source）——列表滚动/页面重建不再重复下载解码。
- Shell 主路由页面实例缓存在 `ShellPage.axaml.cs`（Home/Search/Library/Albums/Artists/Favorites/Settings 七路由复用）；嵌套路由详情页与沉浸式路由不缓存。
- 专辑页/搜索结果用 `fa:ItemsRepeater` + `fa:UniformGridLayout`/`fa:StackLayout` 虚拟化（Avalonia 本体无 ItemsRepeater，由 FluentAvalonia 提供）。
- 动效原则：**从简，仅保留功能性过渡**（页面转场、覆盖层、悬停），不做装饰性动画。

---

## 2. 关键约束（硬性禁令）

- **libmpv 不可混用**：项目仅可用 `native/libmpv-winui/` 下的版本，不可引入其他 libmpv 实现。
- **Deezer、iTunes 的 30 秒预览绝不能作为正式播放源**。
- **bilibili、YouTube 仅可作为 HITS 电台的兜底播放源**，不得加回普通搜索。
- **schema 版本不得降级**（当前 schema 8）。
- `bin/`、`obj/`、`artifacts/` 不得提交。
- 不要提交 API key 等隐私文件。
- **不要**运行 `git clean`/`git reset --hard`/大范围 checkout。
- 每次修改 UI 后必须在 **1280/1440/1600/1920 四种宽度 × 侧栏展开/折叠**状态下验证显示效果。

---

## 3. 重要经验教训（避免踩坑）

| 坑 | 结论 |
|----|------|
| Avalonia RenderTransformOrigin 语法 | `"0.5,0.5"` 按**绝对像素**解析（≈左上角），相对中心必须写 `"50%,50%"`（与 WPF 0-1 惯例不同；曾致封面缩放朝左上角） |
| Animatable.Transitions 默认 null | 代码创建的 Transform 上 `Transitions` 属性默认 null，`.Transitions.Add()` 前必须 `??= new Transitions()`（曾致进 FullPlay 页 NRE 闪退） |
| XamlIl 对 Viewbox 内 x:Name | Viewbox 内元素的 x:Name 编译期生成字段但运行时不赋值（NRE），用 Loaded 期 `FindControl`/视觉树按 Name 兜底 |
| CubicBezierEasing 已过时 | Avalonia 11.3 中过时且无双 Point 构造，用 `new SplineEasing(0.2, 0.7, 0.2, 1)` 替代 |
| 200% DPI 环境 | 本机 AppliedDPI=192；位图/模糊类改动注意 DIP 语义（WinUI BlurAmount 是 DIP，D2D 按 DPI 缩放输出） |
| Avalonia Matrix 行向量约定 | `p' = p × M1 × M2`，M1 先作用。"关于锚点 c 缩放"必须写 `T(-c) × S × T(+c)`，顺序写反会把内容拉向窗口原点（曾导致歌词全部挤向顶部） |
| PrintWindow 截图 DPI 陷阱 | DPI-unaware PowerShell 的 `GetWindowRect` 返回虚拟化坐标（如 1368x872），但 `PrintWindow(PW_RENDERFULLCONTENT)` 输出 PMv2 进程的物理表面（2736x1744）；**位图必须按 w×2, h×2 分配**，否则只截到左上 1/4 |
| RenderTargetBitmap 自截图 | 对含自定义 DrawingContext 绘制的页面输出全黑，不可作为 UI 验证手段；用正确尺寸的 PrintWindow |
| Skia 网络流 | 无法直接对网络流 seek，直接解码抛异常；先缓冲到 MemoryStream 再解码 |
| FluentAvalonia 2.5.1 | 缺 ContextMenu ControlTheme，右键菜单打开但尺寸为零；改用 FAMenuFlyout + ContextFlyout |
| 命名空间遮蔽 | `PrismWave.Avalonia` 项目命名空间使 `Avalonia.Media.XXX` 解析失败，需 `global::` 前缀 |
| 后台线程读 StyledProperty | Avalonia 中会抛 "Call from invalid thread"；UI 线程先捕获值再传参 |
| Avalonia Border.CornerRadius | **不裁剪子内容**（与 WinUI 不同）；图片圆角需在控件内做 Clip（StableCoverImage 已内置） |
| Avalonia 无 BlurEffect | 11.3.12 只有 Effect/IEffect 基础设施、无公开实现；模糊用降采样管线（见架构节）或 RenderTargetBitmap 离屏 |
| RenderTransformOrigin 默认中心 | 与 WPF 的 (0,0) 不同！逐帧像素级定位的 RenderTransform 必须显式归零 origin，否则缩放叠加"中心×(1-scale)"平移（曾致歌词错位+重影） |
| 交叉淡化"运动模糊" | 清晰层与模糊层按 mix 叠加时，mix<1 的稳态行 = 锐核+雾晕 = 运动模糊观感；归一化基准必须取场景最小 blurAmount，保证稳态纯模糊；过渡期清晰层用平方衰减 |
| WriteableBitmap/AlphaFormat | 枚举名是 `AlphaFormat.Premul`（非 Premultiplied）；CopyPixels+Lock 可实现 CPU 像素级处理 |
| WinAppSDK（WinUI 对照版） | 未打包模式构建输出 `PrismWave.WinUI.pri`，MRT Core 只认 `resources.pri`，构建流程需自动复制 |
| WinUI 窗口宽度钳制 | WM_GETMINMAXINFO 钳制 MaxTrack，程序化 SetWindowPos 也被钳；四宽度验证需临时方案（见 QA 文档），验证完必须还原 |

---

## 4. 在线首页与 prismwave-hits

每日首页榜单与曲风数据由独立仓库 `https://github.com/shanbei2033/prismwave-hits` 的 GitHub Actions 每天北京时间 10:00 生成 schema 8 JSON。客户端拉取 `home/latest_home.json`，Avalonia 首页在此基础上结合本机偏好和在线候选生成个性化推荐。

缓存策略：当天缓存优先 → 无当天缓存拉远程 → 远程失败回退昨日缓存 → 无昨日缓存用内置 `Assets/HomeFallback/latest_home.json`。北京时间 00:00-10:00 期间 remote 可能仍是昨日 edition，属正常窗口期。

普通在线 provider：Audius、NetEase、Kuwo、Migu、QQ、Kugou、Taihe（多源竞速解析，netease/kuwo/migu/kugou/taihe 有 gdstudio 兜底）。
HITS 在此基础上增加 bilibili、bilivideo、YouTube（仅兜底，强制 WASAPI Shared）。

---

## 5. 已知待优化项（非阻塞）

| 问题 | 说明 |
|------|------|
| **FullPlay 歌词实机观感** | 2026-12-13 已恢复非当前行模糊，Headless 像素回归通过。待验证真实歌曲播放时的 GPU 显示效果。保留 96 DPI 位图与 DIP 坐标 1:1 对齐，曾因直接传入高 DPI 导致文字放大错位。 |
| 卡拉OK整行 clip | 进度揭示是整行裁剪，非逐字 |
| 封面双击搜封面 | ~~CoverSearchDialog 未做~~（2026-10-11 已完成：Avalonia 版 ContentDialog + Apple/Deezer/MusicBrainz 三源搜索替换） |
| `IWindowService`/`IDialogService`/`IUpdateService` | 仍为占位契约（WinUI 时代遗留，按需在 Core 补齐） |
| Avalonia 版 HITS 页封面暂停缩放 | WinUI HITS 页有 IsPaused 0.93 缩放动效，Avalonia 版 HitsStatusPage 尚未对齐（FullPlay 页已实现同款） |

HITS 封面已按显示尺寸降采样。

## 6. 验证与测试工作流

1. 改代码 → 构建 → 运行相关回归测试 → 主动启动最新 Avalonia 构建版 → 核对进程路径和窗口响应，保留窗口供用户体验。
2. **用户于 2026-12-11 明确要求不要使用 computer-use。** 使用 Avalonia Headless/Skia 渲染、像素断言、分帧截图和终端检查，不再沿用旧版“优先 computer-use”的偏好。
3. UI 问题先定位、记录到 `docs/qa/2026-10-10-avalonia-ui-test-findings.md`，再按文档逐一修复，修完更新文档。
4. Avalonia 改动运行 `tests/PrismWave.Avalonia.Tests/PrismWave.Avalonia.Tests.csproj`，涉及 Core/WinUI 时再运行 `tests/PrismWave.WinUI.Tests/PrismWave.WinUI.Tests.csproj`（注意：`OnlineProviderArchitectureTests` 中有一个 80ms 优雅期时序测试，机器高负载时会偶发失败，单独重跑或停掉应用进程后重跑即可）。
5. UI 布局类修改使用 Headless/Skia 验证四种宽度 × 侧栏展开与折叠。
6. 提交信息用中文一行说明"为什么"；提交身份用 `shanbei2033 <shanbei2033@users.noreply.github.com>`（可用 `-c user.name=... -c user.email=...` 一次性传入）。
