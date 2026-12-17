namespace PrismWave_WinUI.ViewModels.Settings;

public sealed partial class SettingsText
{
    public string AboutTab => T("关于", "關於", "About");
    public string AboutDescription => T("让音乐，自在流淌。", "讓音樂，自在流淌。", "Let the music flow.");
    public string CurrentVersionLabel => T("当前版本", "目前版本", "Current version");
    public string CheckForUpdates => T("检查更新", "檢查更新", "Check for updates");
    public string CheckingForUpdates => T("正在检查…", "正在檢查…", "Checking…");
    public string AutoCheckUpdate => T("自动检测更新", "自動檢查更新", "Automatically check for updates");
    public string AutoCheckUpdateDescription => T("应用启动后检查新版本，并在右上角提醒。", "應用程式啟動後檢查新版本，並在右上角提醒。", "Check after startup and notify you in the upper-right corner.");
    public string UpdateDismissDescription => T("关闭更新提醒后，该版本将不再自动提示。你仍可在此手动检查。", "關閉更新提醒後，將不再自動提示該版本。你仍可在此手動檢查。", "Dismissing an update hides automatic reminders for that version. You can still check manually here.");
    public string UpdateReminderDismissDescription => T("关闭后将不再自动提示此版本，仍可在关于页面手动检查。", "關閉後將不再自動提示此版本，仍可在關於頁面手動檢查。", "Dismiss to stop reminders for this version. You can still check for updates in About.");
    public string UpdateReady => T("发现新版本", "發現新版本", "Update available");
    public string UpdateNotChecked => T("尚未检查更新", "尚未檢查更新", "Updates have not been checked yet");
    public string UpdateCheckingStatus => T("正在连接更新服务器…", "正在連線至更新伺服器…", "Connecting to the update server…");
    public string UpdateUpToDate => T("当前已是最新版本。", "目前已是最新版本。", "You’re up to date.");
    public string UpdateFailed => T("检查失败，请确认网络连接后重试。", "檢查失敗，請確認網路連線後重試。", "Couldn’t check for updates. Check your connection and try again.");
    public string UpdateOpenFailed => T("未能打开下载链接，请重试。", "未能開啟下載連結，請重試。", "Couldn’t open the download link. Please try again.");
    public string DownloadUpdate => T("下载更新", "下載更新", "Download update");
    public string DownloadPatch(long size)
    {
        var amount = $"{Math.Max(0.1, size / 1048576d):0.0} MiB";
        return T($"增量更新 · {amount}", $"增量更新 · {amount}", $"Patch · {amount}");
    }
    public string DownloadingPatch(int percent) => T($"正在下载 {percent}%", $"正在下載 {percent}%", $"Downloading {percent}%");
    public string CancelPatch => T("取消下载", "取消下載", "Cancel download");
    public string RestartUpdate => T("重启并更新", "重新啟動並更新", "Restart and update");
    public string StartingUpdate => T("正在启动更新…", "正在啟動更新…", "Starting update…");
    public string FullUpdate => T("完整安装包", "完整安裝檔", "Full installer");
    public string PatchFailed => T("增量更新失败，请重试或下载完整安装包。", "增量更新失敗，請重試或下載完整安裝檔。", "Patch failed. Retry or download the full installer.");
    public string DismissUpdate => T("不再提示此版本", "不再提示此版本", "Dismiss this version");
    public string WindowMinimize => T("最小化", "最小化", "Minimize");
    public string WindowMaximize => T("最大化", "最大化", "Maximize");
    public string WindowRestore => T("还原", "還原", "Restore");
    public string WindowClose => T("关闭", "關閉", "Close");
    public string NewVersionAvailable(string version) => T($"版本 {version} 已发布。", $"版本 {version} 已發佈。", $"Version {version} is available.");
    public string UpdateVersionSummary(string latest, string current) => T($"新版本 {latest} 已发布，当前版本 {current}。", $"新版本 {latest} 已發佈，目前版本 {current}。", $"Version {latest} is available. You’re using {current}.");
}
