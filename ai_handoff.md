# PrismWave AI 接手文档

更新于 2026-12-15（PrismWave 2.4.0，`main`）

**语言要求：接手 AI 必须全程使用中文与用户沟通。**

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
| 测试工程 | 2026-12-15 Release 全量通过，Core/WinUI 642/642、Avalonia 349/349 |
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

**强制规则：每次代码改动后都必须打开 demo 验证效果。若 demo 正在运行，先 `Get-Process PrismWave.Avalonia | Stop-Process -Force` 再重新构建启动**（旧 exe 被锁定会导致构建失败或看到旧界面）。

**运行时日志**：`%LOCALAPPDATA%\PrismWave\WinUI\startup.log`
**崩溃排查**：Windows 事件查看器 Application 日志过滤 "PrismWave"（.NET unhandled exception 带完整堆栈）。

如需本地打包，运行 `.\tools\build_installer.ps1`。脚本从 Avalonia 项目读取版本号；当前安装器版本为 2.4.0。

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

1. 改代码 → 构建 → 运行相关回归测试；用户要求启动应用时通过终端启动当前调试版。
2. **用户于 2026-12-11 明确要求不要使用 computer-use。** 使用 Avalonia Headless/Skia 渲染、像素断言、分帧截图和终端检查，不再沿用旧版“优先 computer-use”的偏好。
3. UI 问题先定位、记录到 `docs/qa/2026-10-10-avalonia-ui-test-findings.md`，再按文档逐一修复，修完更新文档。
4. Avalonia 改动运行 `tests/PrismWave.Avalonia.Tests/PrismWave.Avalonia.Tests.csproj`，涉及 Core/WinUI 时再运行 `tests/PrismWave.WinUI.Tests/PrismWave.WinUI.Tests.csproj`（注意：`OnlineProviderArchitectureTests` 中有一个 80ms 优雅期时序测试，机器高负载时会偶发失败，单独重跑或停掉应用进程后重跑即可）。
5. UI 布局类修改使用 Headless/Skia 验证四种宽度 × 侧栏展开与折叠。
6. 提交信息用中文一行说明"为什么"；提交身份用 `shanbei2033 <shanbei2033@users.noreply.github.com>`（可用 `-c user.name=... -c user.email=...` 一次性传入）。
