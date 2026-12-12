# 2026-12-12 原生右键菜单不可见修复

用户在前次修复后仍报告右键菜单不出现。本轮用生产 App 主题与原生 Windows 窗口复现：ContextMenu.IsOpen=true，但 Template=null、Bounds=0，菜单项没有可视根。因此前次“测试通过”并未证明生产环境可显示菜单，前次 QA 的相关结论应以本报告修正为准。

## 根因

生产 App.axaml 只加载 FluentAvaloniaTheme，未加载 Avalonia.Themes.Fluent.FluentTheme。FluentAvalonia 提供其自有 MenuFlyout 的样式，不能自动为这里创建的 Avalonia ContextMenu/MenuItem 提供完整模板。之前 Headless 的 TestApp 初始化了 FluentTheme，所以掩盖了生产缺失模板的问题。

检查 Avalonia 11.3.12 Control 的实际实现还确认：Control.OnPointerReleased 仅在 Source 恰为当前控件、事件未处理且右键释放时生成 ContextRequested。仅改变事件监听阶段不足以保证复杂原生控件树的触发。

## 修改

- TrackContextMenu.Build 为单个菜单局部加载 FluentTheme，提供 ContextMenu/MenuItem 和子菜单模板，不全局改变应用主题。
- TrackContextInput 直接在 Tunnel 捕获右键按下/释放，即使事件已被其他控件处理也能接收；按下与释放必须命中同一歌曲且位移不超过 8px。
- 在释放分发结束后于 Input 优先级打开菜单，避免原生鼠标释放与轻触关闭交错；同次手势阻止重复 ContextRequested。保留键盘菜单、长按上下文请求、空白忽略、右键不播放和播放高亮不变。

## 证据与验证

原生探针使用实际 PrismWave App 的生产主题、原生透明扩展标题栏窗口、Shell、曲库和搜索页面，注入隔离测试歌曲/服务，未触碰真实用户曲库配置。通过 WM_RBUTTONDOWN/UP 经过 Windows 平台输入管线打开菜单，确认实际 PopupRoot/HWND、非零尺寸、菜单项可视根与目标歌曲；通过原生左键消息点击属性，确认进入目标歌曲属性路由。原生子菜单通过 IsSubMenuOpen 打开后检查可视根及尺寸并采集渲染图；自动悬停展开由 Headless 输入回归覆盖，未将程序化展开称为原生悬停验证。

- 修改前原生失败：IsOpen=true / Template=null / Bounds=0；failure.txt 保留。
- 新增缺失全局 FluentTheme 的回归，临时恢复无模板实现后稳定失败于 Assert.NotNull(menu.Template)；失败 TRX 为 missing-template-baseline.trx。随后已恢复修复源码并重建。
- 新增已处理释放事件回归，确保仍只构建一个菜单。
- 最终 Avalonia 全量：266 passed / 0 failed / 0 skipped。
- Release 构建：0 警告、0 错误；git diff --check 通过。
- Core 本轮未修改，未重复全量测试；前轮 Core 553/553 保留为历史结果。

证据位于 artifacts/context-menu-native-fix-20261212/，仅本机保留；native-probe/result.json 和原生菜单/子菜单渲染图、test-results/avalonia-full.trx 为本轮主要证据。未使用 computer-use。尚未提交、推送或发布；最终启动当前工作区 Debug 应用供用户手动操作。
