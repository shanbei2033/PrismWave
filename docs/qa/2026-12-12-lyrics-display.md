# 2026-12-12 FullPlay 歌词显示调整

FullPlay 默认歌词字号从 42px 提升为 48px；设置 → 歌词 → 歌词显示大小提供 32–72px 整数滑块，立即生效并保存。旧配置缺少字段时采用 48px，加载异常数值时归一化。高亮歌词锚点最初上移 76 DIP，按用户最终反馈下移 20 DIP，最终相对原位置上移 56 DIP。同时修正点击命中坐标，小视口中限制偏移避免移出可视区。

长歌词不换行，内嵌换行符合并为空格；按照逐行/逐字播放进度水平移动，开头短暂保持，结束前露出句末。暂停保持位置，跳转重新计算，短句不移动。文本、高亮和模糊层使用同一水平变换，舞台边界裁剪。通用 LyricsStage 保留原有默认换行与 42px 字号，FullPlay 单独启用新行为。

验证时发现 Avalonia 11.3.12 的 FormattedText.MaxTextWidth=0 实际产生空布局，与 XML 文档描述不符；实现使用 double.PositiveInfinity，并通过真实布局宽高回归防止空白歌词。

## 验证

- Core 全量：559 passed，0 failed，0 skipped。
- Avalonia 全量：277 passed，0 failed，0 skipped。
- Release 构建：0 警告，0 错误；git diff --check 通过。
- 新增持久化测试验证旧 JSON 默认、保存重启恢复、越界与非有限数值。
- 新增渲染/交互测试验证中英混合及 emoji 长句、内嵌换行、逐字播放驱动、末尾显示、暂停保持、跳转归零、短句静止、字号重建不丢失当前行、56px 锚点与点击/滚轮定位。
- 使用真实 ShellPage、FullPlayPage、SettingsPage 和生产 FluentAvalonia/MacControls 样式进行 Headless 渲染；1280/1440/1600/1920 × 侧栏展开/收起各检查设置页及 FullPlay 的 32/48/72px，共 32 张矩阵截图。FullPlay 按既有设计全屏覆盖侧栏，两种侧栏状态均覆盖。截图采用隔离测试歌词/服务，不播放真实曲目、不写用户配置。
- 人工查看 1280px 设置页、1280px 的 32/48px 歌词、1920px 的 72px 歌词渲染，控件和单行布局符合要求。未执行真实歌曲的长时间播放或 computer-use。

初轮证据：artifacts/lyrics-display-20261212/test-results/core-final.trx、avalonia-final.trx；截图在同目录 screenshots/，对应最初 76 DIP 版本。最终 56 DIP 版本在提交前重跑 Avalonia 全量：277 passed / 0 failed / 0 skipped，Release 0 警告/错误；重新采集页面矩阵截图并查看 1280px 默认字号渲染，证据在 artifacts/github-handoff-20261212/final-test-results/ 与 final-screenshots/。Core 在位置微调后未变，沿用 559/559 结果。原样备份仅保留本机。本轮源码提交至 origin/main，不创建 Release、tag 或安装包。
