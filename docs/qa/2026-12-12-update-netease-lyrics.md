# 更新检查与网易云歌词验证

日期：2026-12-12；基线：05d7c084（最初发布 v2.1.0）。用户已要求将本次修复同步 GitHub 并替换 v2.1.0 setup，保持版本号及资产名。按修复提交构建自包含安装器，同时同步 release 标签、安装器校验文件与发布说明；最终提交号及校验结果见交付消息和本机发布验证记录。

## 更新检查

原实现仅调用 api.github.com 的 latest release API，任意 HTTP 失败、超时或响应异常均显示同一网络错误，未记录具体原因。真实 curl API 响应成功，匿名额度 50/60 已用；实际生产 UpdateService 的 .NET 请求也成功识别当前版本 2.1.0。本次未复现用户此前失败，未将限流或本地代理问题断言为唯一根因。

增加官方 GitHub release latest 页面重定向回退。仅接受 HTTPS、github.com、本仓库 /releases/tag/ 下的稳定数字版本；回退下载入口为已验证的 release 页面。API 失败及回退结果写入现有 StartupLog。API 请求预算 8 秒，回退 10 秒，调用者取消向上传递。未添加镜像、代理地址或凭据。

验证：通过 delegating handler 仅将 API 请求固定为 403，回退实际连接公网 GitHub，得到 UpdateAvailable、2.1.0 与正确 release URL。回归覆盖 API 拒绝/网络异常、恶意域名、HTTP、其他仓库、预发布 tag 和未跳转页面。

## 网易云歌词

原实现只搜索歌曲标题，忽略手动关键词；搜索结果要求标题与歌手完全相同；不使用已有网易云歌曲 ID；只读取有效 YRC，没有 YRC 时丢弃 LRC。

修复后已知网易云 ID 直接取得原曲歌词，有效 YRC 优先、LRC 回退；音频来自本地缓存也可按 provider ID 取歌词。手动搜索使用 cloudsearch 与实际输入，允许用户选择其他版本；自动搜索继续严格匹配标题、歌手，并验证已知时长差不超过 10 秒。自动行级回退包含网易云，与 LRCLIB 并发。

生产 LyricsService 真实公网探针结果：

| 歌曲 ID | 返回来源 | 行数 | 逐字片段数 |
| --- | --- | ---: | ---: |
| 185809 | netease-yrc | 43 | 420 |
| 33894312 | netease-yrc | 47 | 394 |
| 1824045033 | netease-yrc | 71 | 659 |
| 3451456590 | netease / LRC | 46 | 0 |
| 3453809889 | netease / LRC | 46 | 0 |

最后两个样本来自实际播放日志中的“病懨懨”两个版本，源站目前未返回 YRC。编辑关键词为“晴天 周杰伦”、当前歌曲元数据故意设为无关内容时，真实聚合搜索仍返回网易云候选。

回归覆盖四种歌曲 ID 来源、直接请求不依赖搜索、YRC 优于 LRC、逐字起止时间、无 YRC 回退 LRC、手动关键词和候选放宽，以及自动匹配拒绝其他歌手/时长不同版本。

## 检查结果

- Release Core 全量 574/574，通过，无跳过。
- Release Avalonia 全量 277/277，通过，无跳过；两套测试顺序执行。
- git diff --check 通过。
- 原文件备份和网络探针位于 artifacts/update-lyrics-fix-20261212/；未使用 computer-use。
- 发布替换沿用 tools/build_installer.ps1，旧安装器及 release 元数据备份在 artifacts/release-v2.1.0-replacement-20261212/previous-release/。同版本替换需手动下载安装，不会触发 2.1.0 到 2.1.0 的新版本提示。
