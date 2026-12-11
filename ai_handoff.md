# PrismWave AI 接手文档

更新时间：2026-12-11（FullPlay 退场、背景刷新与进度拖动修复；本轮仅推送代码与文档，不发布 Release）

**语言要求：接手 AI 必须全程使用中文与用户沟通。**

本文档帮助其他 AI 快速接手 `F:\Project\PrismWave` 开发（旧路径 `d:\Backup\Project\PrismWave_Next`、`c:\Project\PrismWave`）。项目主线为 **Avalonia 11 + Skia 跨平台音乐播放器**（由 WinUI 3 版本重写而来），服务层复用 `PrismWave.Core`。

---

## 0. 当前状态

| 项目 | 状态 |
|------|------|
| 工作目录 | `F:\Project\PrismWave`（当前 Codex 工作区；旧环境路径仍见下文） |
| 主分支 | `main`（Avalonia 版本，唯一活跃开发分支） |
| 共享服务层 | `src/PrismWave.Core/`（Infrastructure / Models / Services / ViewModels，UI 无关） |
| Avalonia UI | `src/PrismWave.Avalonia/`（Avalonia 11.3.12 + FluentAvalonia 2.5.1 + CommunityToolkit.Mvvm） |
| WinUI 对照版 | `src/PrismWave.WinUI/`（旧版实现，保留作行为对照，不再新增功能） |
| 测试工程 | `tests/PrismWave.WinUI.Tests/`（Core/WinUI 458 项历史基线）；`tests/PrismWave.Avalonia.Tests/`（Avalonia 资源与回归测试，当前 190 项，全部通过） |
| 播放后端 | `native/libmpv-winui/libmpv-2.dll`（完整解码版，支持 MPV 自动/WASAPI 共享/WASAPI 独占） |
| DSD 播放 | `native/windows_dsd/bass.dll` + `bassdsd.dll` + `bassasio.dll` |
| 推荐生成器 | 独立仓库 `shanbei2033/prismwave-hits`（schema 8 每日首页） |
| 重写方案文档 | `docs/superpowers/specs/2026-10-09-avalonia-crossplatform-ui-rewrite.md` |
| QA 记录 | `docs/qa/2026-10-10-avalonia-ui-test-findings.md` |
| GitHub Release | [`v2.0.0`](https://github.com/shanbei2033/PrismWave/releases/tag/v2.0.0)（安装器资产已更新） |

Avalonia 重写 Phase 0-7 已全部完成（最终代码提交 `7d62c82` 及其后的实测修复），具备完整本地曲库、在线搜索/播放、歌词舞台、HITS 电台、收藏管理和设置功能。458 项历史基线测试仍保留；当前 Avalonia Debug 回归测试为 190 项（190 passed / 0 failed / 0 skipped）。历史 v2.0.0 Release 的 129 项结果见下文，本轮没有重跑 Core/WinUI 基线。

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
- **歌词模糊。** `LyricsStage.InactiveLineBlurEnabled` 默认 true，但 FullPlay 显式设为 false。当前 FullPlay 不模糊非活动行；下文高斯模糊观感问题为保留实现的历史记录。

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
# 先按上节设置 DOTNET_ROOT/PATH（本机）

# 测试（基线 458 项）
dotnet test tests\PrismWave.WinUI.Tests\PrismWave.WinUI.Tests.csproj --nologo -v q

# 构建 + 启动 Avalonia 版
dotnet build src\PrismWave.Avalonia\PrismWave.Avalonia.csproj
Start-Process "src\PrismWave.Avalonia\bin\Debug\net10.0\PrismWave.Avalonia.exe"

# Release 安装器（当前机器 Inno Setup 6 路径）
.\tools\build_installer.ps1 -Version 2.0.0 -IsccPath "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"

# 发布前 Avalonia 测试
dotnet test .\tests\PrismWave.Avalonia.Tests\PrismWave.Avalonia.Tests.csproj --configuration Release --no-restore
```

**强制规则：每次代码改动后都必须打开 demo 验证效果。若 demo 正在运行，先 `Get-Process PrismWave.Avalonia | Stop-Process -Force` 再重新构建启动**（旧 exe 被锁定会导致构建失败或看到旧界面）。

**运行时日志**：`%LOCALAPPDATA%\PrismWave\WinUI\startup.log`
**崩溃排查**：Windows 事件查看器 Application 日志过滤 "PrismWave"（.NET unhandled exception 带完整堆栈）。

Release 构建输出在 `artifacts/release-v2.0.0/`（该目录被 `.gitignore` 忽略）。2026-12-11 验证结果：安装器构建成功，Avalonia Release 测试 `129 passed / 0 failed / 0 skipped`；GitHub Release 资产 digest 与本地安装包 SHA-256 一致。不要把 GitHub token 写入本文件或提交到仓库。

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
- 歌词舞台：`LyricsStage`（Panel，`TopLevel.RequestAnimationFrame` vsync 帧循环）持有每行一个 `LyricsLinePresenter` 子视觉；FullPlay 自 2026-12-11 起显式关闭非活动行模糊（`InactiveLineBlurEnabled=false`）。历史非活动行模糊说明：**降采样管线**（渲染→缩小4x→小图盒式模糊→双线性放大，各向同性均匀晕开；Avalonia 11.3 无 BlurEffect，见教训表）。复用 Core 的 `LyricsSceneController` 场景状态机（滚动动画 0.32s EaseInOutCubic、卡拉OK进度、手动浏览）。
- 封面统一走 `StableCoverImage`（自带 CornerRadius 圆角裁剪、DecodeMaxEdge 降采样、位图生命周期管理），解码结果进 `CoverBitmapCache`（进程级 LRU，128MB，key=maxEdge|source）——列表滚动/页面重建不再重复下载解码。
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

每日推荐由独立仓库 `https://github.com/shanbei2033/prismwave-hits` 的 GitHub Actions 每天北京时间 10:00 生成 schema 8 JSON。客户端不生成推荐，只拉取 `home/latest_home.json`。

缓存策略：当天缓存优先 → 无当天缓存拉远程 → 远程失败回退昨日缓存 → 无昨日缓存用内置 `Assets/HomeFallback/latest_home.json`。北京时间 00:00-10:00 期间 remote 可能仍是昨日 edition，属正常窗口期。

普通在线 provider：Audius、NetEase、Kuwo、Migu、QQ、Kugou、Taihe（多源竞速解析，netease/kuwo/migu/kugou/taihe 有 gdstudio 兜底）。
HITS 在此基础上增加 bilibili、bilivideo、YouTube（仅兜底，强制 WASAPI Shared）。

---

## 5. 已知待优化项（非阻塞）

| 问题 | 说明 |
|------|------|
| **歌词模糊特性仍需修；FullPlay 当前关闭** | 2026-12-11 增加 `InactiveLineBlurEnabled`（默认 true），FullPlay 显式设为 false。保留的模糊实现为原尺寸真高斯核分离卷积（σ=1.9 DIP）+ 模糊底叠 18% 清晰文本 + 96DPI 位图 1:1 blit，无方向性拖影、对位正确，但用户评价**观感不如 WinUI 版（Win2D GaussianBlurEffect GPU 实时模糊）**。可行方向：Avalonia Skia 层 GPU 高斯（ISkiaSharpApiLeaseFeature + SKImageFilter.CreateBlur）、按 blurAmount 分档多张预渲染位图（邻近 1.0/远行 1.9）、或调大 σ 与清晰顶配比；注意 96DPI 位图路径（RenderTargetBitmap 传 dpi 的 DPI 感知方案曾致文字放大错位，勿用） |
| 卡拉OK整行 clip | 进度揭示是整行裁剪，非逐字 |
| 封面双击搜封面 | ~~CoverSearchDialog 未做~~（2026-10-11 已完成：Avalonia 版 ContentDialog + Apple/Deezer/MusicBrainz 三源搜索替换） |
| `IWindowService`/`IDialogService`/`IUpdateService` | 仍为占位契约（WinUI 时代遗留，按需在 Core 补齐） |
| Avalonia 版 HITS 页封面暂停缩放 | WinUI HITS 页有 IsPaused 0.93 缩放动效，Avalonia 版 HitsStatusPage 尚未对齐（FullPlay 页已实现同款） |

注：~~非活动歌词行无模糊~~（2026-10-10 P5 系列完成降采样管线；2026-10-11 第六轮改为真高斯核，观感待进一步打磨）、~~HITS 封面加载慢~~（已按显示尺寸降采样）。

## 6. 验证与测试工作流

1. 改代码 → 构建 → 运行相关回归测试；用户要求启动应用时通过终端启动当前调试版。
2. **用户于 2026-12-11 明确要求不要使用 computer-use。** 使用 Avalonia Headless/Skia 渲染、像素断言、分帧截图和终端检查，不再沿用旧版“优先 computer-use”的偏好。
3. UI 问题先定位、记录到 `docs/qa/2026-10-10-avalonia-ui-test-findings.md`，再按文档逐一修复，修完更新文档。
4. Avalonia 改动运行 `tests/PrismWave.Avalonia.Tests/PrismWave.Avalonia.Tests.csproj`（当前 190 项）；涉及 Core/WinUI 时再运行 458 项历史基线（注意：`OnlineProviderArchitectureTests` 中有一个 80ms 优雅期时序测试，机器高负载时会偶发失败，单独重跑或停掉应用进程后重跑即可）。
5. UI 布局类修改按四宽度 × 侧栏两态矩阵验证（截图方案见 QA 文档 P4-2：物理尺寸 PrintWindow）。
6. 提交信息用中文一行说明"为什么"；提交身份用 `shanbei2033 <shanbei2033@users.noreply.github.com>`（可用 `-c user.name=... -c user.email=...` 一次性传入）。
