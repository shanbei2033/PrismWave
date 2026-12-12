# 2026-12-12 歌曲右键菜单与独立属性页

用户确认：右键直接显示收藏、我的歌单、添加到库和属性等操作，仅“我的歌单”展开下一层；属性进入独立页面并支持返回原列表。本轮修改保留既有未提交工作，未提交、推送或发布。

## 修复与实现

- 普通歌曲列表与播放队列共用 TrackContextInput；ContextRequested 改用 Bubble 并观察已处理事件，不再仅监听 Tunnel。鼠标请求按指针实际命中定位歌曲，键盘请求使用聚焦行或选中项，空白区域不回退操作旧选中项。右键按下阻止 ListBox 将当前播放高亮移到另一首歌。
- 使用受控的 ContextMenu 宿主与生命周期，关闭旧菜单、卸载关闭、关闭后解除宿主关联；支持 Escape、菜单键及 Shift+F10。歌单子菜单沿用原生 MenuItem 展开机制。
- 收藏文案统一为“添加到我最爱的/从我最爱的移除”，“我的歌单”列出已有歌单、新建并添加和查看入口；重复歌单项及已在库项禁用。收藏、入库与歌单继续调用现有服务。异步操作先关闭菜单，异常使用创建菜单时捕获的窗口显示错误。
- 新增 TrackProperties 嵌套路由、ShellViewModel.ShowTrackProperties(TrackModel)、PropertiesTrack、TrackPropertiesViewModel 和 TrackPropertiesPage。删除原属性弹窗内容路径。
- 属性页只读，绑定右键目标 TrackModel 快照，显示封面及十一项元数据；未知字段显示“未知”，文本可选择复制，长路径换行，内容可滚动。页面不会主动解析播放流或查询额外元数据；封面沿用共享缓存加载。
- Shell 暂存进入属性前的页面、沉浸页、队列开关、焦点和滚动偏移。返回恢复同一实例，焦点恢复后再次恢复滚动位置，避免 BringIntoView 改变原位置。属性页中进入 FullPlay 再返回仍保留原目标与入口状态；主导航离开和 Shell 卸载清理临时引用。

## 测试与视觉验收

新增 26 项 Avalonia 回归，使用实际生产页面和 TrackContextMenu.Create，注入隔离服务，避免修改真实用户配置。覆盖曲库、收藏、歌单、本地专辑、歌手详情、在线专辑、首页榜单、搜索虚拟列表与播放队列十类界面。检查一次右键只构建一次菜单、反复打开、右键目标不同于播放项、右键不播放或移动高亮、歌单悬停展开与重复禁用、实际收藏/入库服务调用、真实歌单文件保存、新建歌单创建/取消、操作异常弹窗、键盘菜单、Escape 和空白区域。

四宽度 1280/1440/1600/1920 × 侧栏展开/折叠八组合，使用实际 Shell 和专辑详情进入属性，验证目标信息不随切歌变化、字段可见与横向边界、点击返回后页面实例及滚动位置恢复。另覆盖超长本地路径与未知字段、队列/沉浸页恢复、属性→播放器→属性→原列表与主路由离开清理。Core 新增两项导航回归。

渲染检查已查看搜索菜单与展开子菜单、属性页及未知字段/长路径图，页面沿用当前实现的主题和控件。Impeccable detector 无结果。全程未使用 computer-use；Headless 输入与渲染不等同于原生 Windows 弹出窗口的手动验收。

## 最终验证

- Core/WinUI：553 passed / 0 failed / 0 skipped。
- Avalonia：264 passed / 0 failed / 0 skipped。
- 合计 817/817；两个工程顺序执行。
- Avalonia Release 构建：0 警告、0 错误。
- git diff --check 通过。

证据及改动前备份位于 artifacts/context-menu-properties-20261212/，不纳入源码提交。最终全量 TRX：test-results/core-full.trx、avalonia-full.trx；ui-evidence/ 含实际菜单、属性页尺寸矩阵及新建歌单对话框。中间失败测试结果保留；最终全量结果为验收依据。

~~~powershell
dotnet test tests/PrismWave.WinUI.Tests/PrismWave.WinUI.Tests.csproj --no-restore --nologo -v minimal
dotnet test tests/PrismWave.Avalonia.Tests/PrismWave.Avalonia.Tests.csproj --no-restore --nologo -v minimal
dotnet build src/PrismWave.Avalonia/PrismWave.Avalonia.csproj -c Release --no-restore --nologo -v minimal
~~~
