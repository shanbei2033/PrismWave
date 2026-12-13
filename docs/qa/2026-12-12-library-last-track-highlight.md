# 曲库末尾播放高亮身份冲突修复

用户报告：曲库最后一首正在播放时，点击倒数第二首，音频播放正确但当前行高亮跑到倒数第七首；多轮调整后，倒数第二和倒数第七行都高亮。

## 已确认根因

本机 `C:\Users\Admin\AppData\Local\PrismWave\WinUI\settings.json` 中，倒数第七首 `Lost Weekend` 与倒数第二首 `Flower In A Hurricane` 都没有 `providerTrackId`，但各自有不同的 `online://...` 来源路径。旧 `LibraryService.FromEntry` 把两首歌都映射为 `TrackModel.Id == "Online:"`。`FindCurrentIndex` 优先按 ID 返回第一个匹配项，因此总会落到更靠前的 `Lost Weekend`；`IsCurrentItem` 再把所有同 ID 容器都加上 `playback-current`，导致双高亮。此前数轮修改只处理 ListBox selection 与绘制状态，没有修复曲目身份。

## 修复

- 对没有 provider track ID 的在线库条目，`LibraryService.FromEntry` 现在用来源路径构造稳定且区分歌曲的 `TrackModel.Id`；真实 `OnlineProviderTrackId` 仍保持空值，避免污染歌词或在线解析的服务端 ID。
- `PlaybackRowSelection.FindCurrentIndex` 先按唯一来源路径匹配，ID 仅在列表中唯一时作回退；行样式更新不再仅因 ID 相等而把多行都标为当前播放。
- 曲库保留 `PlaybackOnly` 的 selection 清理逻辑，避免原生选择背景与播放高亮叠加。

## 构建与运行状态

- Release build 成功，0 警告、0 错误，输出目录：`src/PrismWave.Avalonia/artifacts/library-highlight-root-fix-20261212/build/`。
- 新版本进程已启动，PID 23768。旧进程已停止，避免继续运行旧 DLL。
- 未运行测试；未提交、推送或替换安装包。
- 最新代码和文档修改前快照位于 `%TEMP%/PrismWave-library-highlight-before-fix-20261212/` 与 `%TEMP%/PrismWave-library-highlight-docs-before-root-fix-20261212/`。
