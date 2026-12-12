# 2026-12-12 进程级内存优化

## 保留的改动

- PlaybackService 使用延迟初始化的 MpvPlaybackEngineHost。启动、调音量、停止、输出偏好切换、状态轮询和未播放时退出均不会创建 libmpv 上下文；第一次真正 Load 才创建。已创建的引擎保持原有输出切换、设备回退、事件世代隔离和 Hits 会话恢复逻辑。
- 首次原生初始化全部失败时，错误进入原有 Load 失败路径，不从 UI 操作抛出；失败后的轮询不反复创建引擎。
- Avalonia 主程序 runtimeconfig 使用 System.GC.ConserveMemory=5，允许运行时更积极控制托管堆空间。不设置硬内存上限，不手动 GC、不裁剪工作集，不改音频缓存秒数、音质、图像解码尺寸、动画帧率或渲染器缓存预算。该策略可能增加收集频率，实际效果依赖场景。
- 连续音轨编解码测试的旧 EOF 事件会被误认为下一首失败；测试探针在下一次 Load 前先 stop 并排空旧事件。未修改生产解码器。

## 验证

Core 545/545、Avalonia 207/207，合计 752 项通过，无失败/跳过。证据：artifacts/process-memory-20261212/core-final.trx、avalonia-final.trx。Release 构建 0 警告、0 错误。新增 5 项延迟引擎测试覆盖首次创建、设置不加载、关闭不复活、首次 Load 参数/事件和原生初始化失败。

## 测量方法与限制

同一份现有用户设置和 40 首本地曲库，1600×900 启动窗口，Release x64，同版本运行时。基线为本轮修改前快照（已经包含上一轮组件缓存优化），与交付版本分别放在 artifacts/process-memory-20261212/baseline 和 deliverable。脚本 measure-deliverable.ps1 顺序启动 Home、FullPlay --play，每进程 10/20/30/40 秒采样，前一进程退出后再开下一进程。采样期间不运行测试、不附加诊断器、不强制 GC，Responding 和 libmpv 模块加载状态同时记录。

Working Set 是驻留物理页，Private 是私有提交量；两者都不等同于托管存活对象。FullPlay 随动画、网络更新、GC 和驱动缓存有较大波动，短时样本不代表长期上限。真实 GPU 屏幕帧率、10 万首曲库和长时间网络播放未在本轮验证。

## 最终进程样本

以下为同一轮各 40 秒的短时对照，单位 MiB。原始数据 process-comparison-deliverable.csv，未附加诊断器：

| 场景/指标 | 基线 | 交付版 |
| --- | ---: | ---: |
| Home 40秒 Working Set | 244.47 | 197.71 |
| Home 40秒 Private | 287.11 | 247.16 |
| Home 4次采样 Working Set 中位数 | 258.73 | 204.95 |
| Home 4次采样 Private 中位数 | 301.70 | 254.49 |
| FullPlay播放 40秒 Working Set | 305.30 | 315.53 |
| FullPlay播放 40秒 Private | 648.83 | 649.97 |
| FullPlay 4次采样 Working Set 中位数 | 345.95 | 317.63 |
| FullPlay 4次采样 Private 中位数 | 667.06 | 655.50 |

Home 40秒样本减少约 46.76MiB 驻留和 39.95MiB 私有提交；不同启动样本差异较大，不承诺固定百分比。FullPlay 40秒并未下降，4次中位数略低，不能宣称播放态显著改善。全部采样窗口可响应；Home 的交付版未加载 libmpv，开始实际播放后正常加载并有 playback.mpv.started 日志。基线和交付版均播放同一首本地音轨。40秒累计 CPU：Home 4.375→3.969秒；FullPlay 38.953→37.547秒，仅供此轨迹参考，不是屏幕 FPS。

## 排除的实验与污染数据

曾尝试直接写 Skia 原生像素以去掉每帧池化 Half[] 和拷贝。逐像素一致测试通过，但同进程交替 Release 基准显示明显回归：稳态旧版中位 1.359ms、新版 6.223ms，换封面旧版 1.562ms、新版 9.522ms（本机单次样本）。因此已完整撤回，FullPlayColorField.cs 与本轮快照一致；相关临时测试仅保存在 artifacts，不进入产品。

paired-frame-release.trx 是撤回依据，不能作为交付版本性能。optimized-final/ 是已撤回实验构建，内有 EXPERIMENT-DISCARDED 提示；process-comparison-final.csv、launch-final.csv 同样对应已撤回实验，不用于最终收益结论。process-comparison.csv 是早期并行测试时采样，也不用于最终结论。

dotnet-gcdump 采集会触发 GC，dotnet-dump 会读入大量页面；最早受诊断影响的进程达到数百 MiB，不可作为优化前基线。before-heapstat.txt 仅支持诊断时托管存活量约 42MiB，不支持进程内存下降比例。

所有源文件修改前备份在 artifacts/process-memory-20261212/backup/。本阶段改动纳入 2026-12-12 本批次源码提交，未发布 Release；未使用 computer-use。

## 本批次交付

本报告与代码审查、组件及进程内存优化代码、回归测试一并提交至 origin/main，不创建 Release。最终跨阶段回归为 Core 545/545、Avalonia 207/207，合计 752/752；上文阶段性数据及未验证边界保留。原始 artifacts 证据仅在本机，不纳入 Git。
