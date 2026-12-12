# 2026-12-12 播放交互、账号资料与启动动画修复

用户要求派出 8 个子代理处理 8 项缺陷，主代理实现启动动画并统一整合验证。全程没有使用 computer-use；使用终端、Avalonia Headless/Skia、原生窗口截图与真实 HTTP/libmpv 验证。未提交、推送或发布 Release。

## 修改与对应证据

| 需求 | 修复 | 验证 |
| --- | --- | --- |
| 当前播放歌曲整行高亮 | 本地库、收藏、专辑详情、歌手详情与自建歌单绑定当前播放状态；ID 不同时按稳定来源 Path 匹配，适配首页/在线专辑的队列 occurrence ID；停止后清除高亮 | SongInteractionTests 真实详情页覆盖外部切歌、初始播放、停止、同 Path 不同 ID 及同名不同来源 |
| FullPlay 两条进度底色淡化 | 页内 Slider.filledProgress 使用 #40FFFFFF 半透明白色，保留填充色、底栏样式和拖动行为 | FullPlay 回归、四宽度页面渲染 |
| 左上角移除 logo/名称 | 删除标题栏装饰内容，保留透明拖动、双击最大化、任务栏 Icon/Title 和三个系统按钮 | XML/事件检查、真实窗口截图 |
| 封面搜索长元数据错位 | 固定 158×210 卡片与封面/文字行尺寸；标题、艺人、来源显式单行省略；tooltip 保留全文 | CoverSearchLayoutTests 8 个尺寸组合，长艺人列表与标题的实际 TextLayout 截断及卡片位置断言 |
| 歌词搜索小弹窗 | 与封面同款居中 ContentDialog，移除 Flyout；自动填当前歌曲名并搜索；选择应用；关闭、切歌或卸载取消并丢弃旧响应 | LyricsSearchDialogTests 4 项，覆盖默认搜索词、请求竞态、取消及应用；与封面相同的应用内模态层，不是独立 OS 窗口 |
| 在线歌曲加载失败 | 取消跨来源共享的三个候选名额，保留每源最多两个、4 秒候选超时和 12 秒总体预算；失败 pinned ID 排除后再挑选候选；保留账号优先 | OnlineProviderArchitectureTests 新增 4 项及既有解析/认证回归；生产路径网络/原生解码 smoke |
| 网易云缺头像/昵称 | QR 成功后最多 3 秒补取 profile，资料失败不丢登录；恢复会话保留昵称头像；设置页真实头像绑定与长昵称截断 | OnlineAccountServiceTests、SettingsPageUiTests 头像位图/昵称更新及登出清空 |
| 侧栏显示 PrismWave | 仅替换侧栏收起按钮上的品牌文字，保留全局“音乐”词条及辅助名称 | 真实窗口截图、Shell XAML 检查 |
| 完整启动动画 | Prism 从左进入，Wave 延迟 120ms 从上进入；约 900ms 合字，1120ms 后整体向右飞出，1600ms 结束；退出后创建真实 Shell，更新检测等待启动完成 | StartupIntroTests 10 项：四宽度×两种底层侧栏宽度的逐帧方向/基线/中心/退出断言、长帧与关闭、关闭动效；真实窗口起止图与帧回调诊断 |

## 启动实现与性能边界

StartupIntro 使用 RequestAnimationFrame 驱动两个文字与一个共享父级 TranslateTransform，不做逐帧布局、图片解码或离屏模糊。关闭后旧回调失效；只播放一次；动效关闭时直接显示主页。单次长帧最多推进约 33ms，避免跳过合字段落。

实际启动采样发现主页同时创建会干扰动效，因此 MainWindow 延迟到启动动画完成后创建 Shell，并在主页准备后再进行启动更新检测。最后一次未截图干扰的 Debug 原生启动回调：252 个间隔，中位 5.58ms、P95 15.94ms，最大 81.43ms 位于时间轴 0ms、文字尚未进入画面前；时间轴完成于 1605ms。该数据是动画回调间隔，**不是屏幕/GPU FPS**，不承诺不同机器无任何系统调度停顿。截图采集本身会产生额外开销，其数据不作为无干扰性能结论。

原生窗口截图确认真实首页显示、左上装饰移除、侧栏品牌正确，程序响应正常。用户需要的最终手动检查由运行中的当前 Debug 应用完成。

另用独立 Headless 程序加载当前生产 App、MainWindow、Shell（未替换 AppServices），在启动动画自然完成后检查 1280/1440/1600/1920 四宽度 × 侧栏展开/收起 × Shell/FullPlay，共 16 个变体。全部通过，完整截图与 matrix.json 保存在 headless-matrix/。断言左上拖动区不含 Image/TextBlock、侧栏品牌与折叠可见性、三个窗口按钮的边界，以及两滑条和实际模板 ProgressRail 的 #40FFFFFF 底色继承；未播放或改变音量。独立复核确认入场/合字/右出分帧及真实主页接续证据完整。

## 在线日志与真实网络

原日志同一歌曲失败后仅尝试网易相同 ID、酷狗、咪咕即结束。全局三个候选名额由先返回的不可用来源耗尽，后返回的健康来源没有解析机会；恢复中已排除的候选也会消耗预算。修复后测试确保较慢健康来源仍可尝试、失败 pinned 不重复、排除项不占排名位置，每源依然最多两个候选。

使用当前 Debug Core DLL 的生产 OnlineProviderService → OnlinePlaybackResolver → MpvPlaybackEngine，真实 WASAPI Shared、音量 0：

- 网易 522320058：解析成功，Started 事件触发，时间推进到 0.560 秒，完整时长 271.915 秒，总耗时 986ms。
- 网易 355992（GALA 原版）：匹配来源均未提供可用完整流，4735ms 返回 unavailable。官方网易返回 code=-110/null URL，酷狗返回付费限制；没有把其他歌手/Live/预览曲冒作原曲。

没有量化整体线上成功率，也未完成真实重新扫码登录；账号修复用受控 HTTP 和真实控件验证。付费、下架、地区限制与源站 429/503 仍可能导致不可用。保留普通搜索排除 B站/YouTube、预览不得用于正式播放的约束。

## 构建与回归

- Core/WinUI 全量：551 passed / 0 failed / 0 skipped。
- Avalonia 全量：231 passed / 0 failed / 0 skipped。合计 782 项。
- 随后仅调整 MainWindow 启动时序与启动诊断，启动/更新/动效定向 17 项再次通过；Core 未再修改。
- 最终 Release 构建：0 警告、0 错误。
- git diff --check 通过，Impeccable 检测无结果。

证据与修改前备份在 artifacts/bugfix-20261212/，仅本机保留。TRX 为 test-results/core-full.trx、avalonia-full.trx、startup-final.trx；ui-evidence 包含封面长元数据和启动分帧；online-production-smoke.json 与 sanitized.log 不包含签名 URL 或凭据。

```powershell
dotnet test tests/PrismWave.WinUI.Tests/PrismWave.WinUI.Tests.csproj --no-restore --nologo -v minimal
dotnet test tests/PrismWave.Avalonia.Tests/PrismWave.Avalonia.Tests.csproj --no-restore --nologo -v minimal
dotnet build src/PrismWave.Avalonia/PrismWave.Avalonia.csproj -c Release --no-restore --nologo -v minimal
```

测试工程依次构建，避免共享 Core obj 冲突；构建前关闭正在运行的 Debug 应用，构建完成后重新启动供用户检查。

## 用户澄清后的整行高亮修正（2026-12-12）

用户指的是整行外层背景和左侧指示条，歌名保持正常颜色。移除歌名字色转换器，库、收藏、专辑/歌手详情及歌单通过 PlaybackRowSelection 同步现有选中行样式。外部切歌、同 Path 不同 ID、列表重建及停止均重新同步，不由选中变化触发播放。

续接修复了附加属性处理器的编译错误。歌曲交互定向 14/14 通过，包含 1280/1440/1600/1920 四宽度×侧栏展开/折叠；Avalonia 全量 238/238 通过，Release 构建 0 警告/0 错误。Core 本次未修改、未重新执行其全量测试。TRX 与八张行高亮渲染图保存在 artifacts/row-highlight-correction/，未使用 computer-use，尚未提交或发布。
