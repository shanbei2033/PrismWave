namespace PrismWave_WinUI.ViewModels.Settings;

public sealed partial class SettingsText
{
    public string LyricsSourcesDisplayTitle => T("歌词源与显示", "歌詞來源與顯示", "Lyrics Sources & Display");
    public string LyricsSourcesSectionTitle => T("歌词源", "歌詞來源", "Lyrics sources");
    public string LyricsSourcesDescription => T(
        "控制自动匹配与手动搜索时启用的在线歌词源。关闭单个来源不影响本地歌词。",
        "控制自動配對與手動搜尋時啟用的線上歌詞來源。關閉單一來源不影響本機歌詞。",
        "Choose which online lyrics sources participate in automatic matching and manual search. Local lyrics remain unaffected.");

    public string LyricsSourceAmll => T("AMLL 社区逐字 (TTML)", "AMLL 社群逐字 (TTML)", "AMLL Word-Synced (TTML)");
    public string LyricsSourceLunaBeat => T("LunaBeat TTML Hub", "LunaBeat TTML Hub", "LunaBeat TTML Hub");
    public string LyricsSourceZennmn => T("Zennmn AM Lyrics (TTML)", "Zennmn AM Lyrics (TTML)", "Zennmn AM Lyrics (TTML)");
    public string LyricsSourceNetEase => T("网易云逐字 (YRC & LRC)", "網易雲逐字 (YRC & LRC)", "NetEase (YRC & LRC)");
    public string LyricsSourceQq => T("QQ 音乐 (QRC & LRC)", "QQ 音樂 (QRC & LRC)", "QQ Music (QRC & LRC)");
    public string LyricsSourceKugou => T("酷狗音乐 (LRC)", "酷狗音樂 (LRC)", "Kugou Music (LRC)");
    public string LyricsSourceLrcLib => T("LRCLIB (LRC)", "LRCLIB (LRC)", "LRCLIB (LRC)");
    public string LyricsSourceGdStudio => T("GDStudio（备用）", "GDStudio（備用）", "GDStudio (Fallback)");

    public string ManualSessionLogin => T("手动登录", "手動登入", "Manual token");
    public string NeteaseManualSessionTitle => T("网易云手动登录", "網易雲手動登入", "NetEase Manual Sign-In");
    public string NeteaseManualSessionHint => T(
        "粘贴 MUSIC_U 值或完整凭据字符串以验证并登录网易云音乐账号。",
        "貼上 MUSIC_U 值或完整憑證字串以驗證並登入網易雲音樂帳號。",
        "Paste your MUSIC_U value or session string to verify and connect your NetEase account.");
    public string NeteaseManualSessionPlaceholder => T("MUSIC_U=...", "MUSIC_U=...", "MUSIC_U=...");
    public string NeteaseManualSessionConnect => T("验证并登录", "驗證並登入", "Verify & Connect");
    public string NeteaseManualSessionCancel => T("取消", "取消", "Cancel");
    public string NeteaseManualSessionInvalid => T(
        "凭据无效或已过期，请检查 MUSIC_U 后重试。",
        "憑證無效或已過期，請檢查 MUSIC_U 後重試。",
        "Session token is invalid or expired. Check MUSIC_U and try again.");
}
