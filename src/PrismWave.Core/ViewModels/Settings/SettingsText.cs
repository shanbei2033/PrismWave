using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.ViewModels.Settings;

public sealed record LocalizedOnlineQualityOption(
    OnlineQualityPreference Value,
    string DisplayName);

public sealed record LocalizedAppearanceStyleOption(
    string Value,
    string DisplayName,
    string Description);

public sealed record LanguageOption(string Code, string DisplayName);

public sealed partial class SettingsText
{
    private readonly string _language;

    private SettingsText(string language)
    {
        _language = language;
    }

    public static SettingsText For(string language) => new(language);

    public string LyricsTab => T("歌词", "歌詞", "Lyrics");
    public string LyricsFontSize => T("歌词显示大小", "歌詞顯示大小", "Lyrics text size");
    public string LyricsFontSizeHint => T("调整 FullPlay 歌词字号，长歌词保持单行并随播放横向滚动。", "調整 FullPlay 歌詞字級，長歌詞保持單行並隨播放橫向捲動。", "Adjust FullPlay lyrics size. Long lines stay on one line and scroll with playback.");
    public string NoTrackSelected => T("未选择歌曲", "未選擇歌曲", "No track selected");
    public string SettingsTitle => T("设置", "設定", "Settings");
    public string BasicTab => T("基本", "基本", "Basic");
    public string SelectAndTest => T("选歌测试", "選歌測試", "Choose track");
    public string PickTestTrack => T("选择测试歌曲", "選擇測試歌曲", "Choose test track");
    public string TestCurrentTrack => T("当前歌曲", "目前歌曲", "Current track");
    public string TestSource => T("测试", "測試", "Test");
    public string TestingSource => T("正在读取音频…", "正在讀取音訊…", "Reading audio…");
    public string PlayingSource => T("当前播放来源", "目前播放來源", "Playback source");
    public string CachedSource => T("本地缓存", "本機快取", "Audio cache");
    public string SourceResult(string outcome) => outcome switch
    {
        "ready" => T("可读取音频", "可讀取音訊", "Audio readable"),
        "timeout" => T("请求超时", "請求逾時", "Request timed out"),
        "need-track" => T("请先选择该平台的歌曲", "請先選擇該平台歌曲", "Select a track from this platform first"),
        "title-mismatch" or "id-mismatch" => T("歌曲不匹配", "歌曲不符", "Track mismatch"),
        "short-clip" => T("疑似试听片段", "疑似試聽片段", "Possible preview"),
        "http" => T("请求失败", "請求失敗", "Request failed"),
        "ConnectionError" or "SecureConnectionError" or "NameResolutionError" or "HttpRequestException" => T("连接失败", "連線失敗", "Connection failed"),
        "no-url" or "invalid-url" => T("无有效播放地址", "無有效播放網址", "No playable URL"),
        _ => T("无法读取音频", "無法讀取音訊", "Cannot read audio")
    };
    public string MusicSources => T("备用音源", "備用音源", "Backup sources");
    public string ImportSource => T("导入 JS / JSON", "匯入 JS / JSON", "Import JS / JSON");
    public string SubscribeSource => T("添加订阅", "新增訂閱", "Subscribe");
    public string SubscriptionUrl => T("HTTPS 订阅链接", "HTTPS 訂閱連結", "HTTPS subscription URL");
    public string RefreshSource => T("更新", "更新", "Update");
    public string RemoveSource => T("移除", "移除", "Remove");
    public string SourceSaved => T("配置已保存", "設定已儲存", "Configuration saved");
    public string SourceError => T("未保存，请检查洛雪 JS 或 JSON 格式、重名或订阅地址。", "未儲存，請檢查洛雪 JS 或 JSON 格式、重名或訂閱網址。", "Not saved. Check LX JS or JSON, duplicate names or subscription URL.");
    public string SourcePrivacy => T("仅启用可信音源。洛雪脚本可使用歌曲信息发起网络请求。", "僅啟用可信音源。洛雪腳本可使用歌曲資訊發送網路請求。", "Enable trusted sources only. LX scripts can send track details over the network.");
    public string OnlineTab => T("在线", "線上", "Online");
    public string PlaybackTab => T("播放", "播放", "Playback");
    public string DeveloperTab => T("开发者", "開發者", "Developer");
    public string MusicFolders => T("音乐文件夹", "音樂資料夾", "Music folders");
    public string AddFolder => T("添加文件夹", "新增資料夾", "Add folder");
    public string Rescan => T("重新扫描", "重新掃描", "Rescan");
    public string LocalLibrary => T("本地曲库", "本機音樂庫", "Local library");
    public string LanguageAndTheme => T("语言与主题", "語言與主題", "Language and theme");
    public string PageMotion => T("页面动效", "頁面動效", "Page animations");
    public string FloatingDock => T("浮动播放栏", "浮動播放列", "Floating player dock");
    public string MotionEnabled => T("流畅转场（默认）", "流暢轉場（預設）", "Smooth transitions (default)");
    public string MotionFollowSystem => T("跟随系统", "跟隨系統", "Follow system");
    public string MotionOff => T("关闭动画", "關閉動畫", "Off");
    public string Language => T("语言", "語言", "Language");
    public string AppearanceStyle => T("外观样式", "外觀樣式", "Appearance style");
    public string SolidAppearance => T("经典纯色", "經典純色", "Classic solid");
    public string SolidAppearanceDescription => T("使用稳定的不透明深色背景。", "使用穩定的不透明深色背景。", "Use the stable opaque dark background.");
    public string MicaAppearance => T("Windows 11 云母", "Windows 11 雲母", "Windows 11 Mica");
    public string MicaAppearanceDescription => T("使用浅色 Windows 11 云母材质和半透明表面。", "使用淺色 Windows 11 雲母材質和半透明表面。", "Use light Windows 11 Mica with translucent surfaces.");
    public string AcrylicAppearance => T("亚克力", "壓克力", "Acrylic");
    public string AcrylicAppearanceDescription => T("使用深色、高通透度的桌面亚克力材质。", "使用深色、高通透度的桌面壓克力材質。", "Use dark, highly translucent desktop Acrylic.");
    public string On => T("开", "開", "On");
    public string Off => T("关", "關", "Off");
    public string ThemeName => T("Fluent 深色", "Fluent 深色", "Fluent Dark");
    public string StreamingAccounts => T("流媒体账号", "串流媒體帳號", "Streaming accounts");
    public string StreamingAccountsDescription => T(
        "使用网易云音乐或 QQ 音乐扫码登录，以使用账号已有的播放权限。",
        "使用網易雲音樂或 QQ 音樂掃碼登入，以使用帳號已有的播放權限。",
        "Scan with NetEase Cloud Music or QQ Music to use the playback rights available to your account.");
    public string ScanLogin => T("扫码登录", "掃碼登入", "Scan login");
    public string SignOut => T("退出登录", "登出", "Sign out");
    public string BetaOnlineMode => T("BETA / 在线模式", "BETA / 線上模式", "BETA / Online mode");
    public string ExperimentalFeatures => T("实验功能", "實驗功能", "Experimental features");
    public string OnlineMode => T("在线模式", "線上模式", "Online mode");
    public string PreferredStreamingQuality => T("首选流媒体音质", "偏好串流音質", "Preferred streaming quality");
    public string ThirdPartyProviders => T("第三方音源", "第三方音源", "Third-party providers");
    public string ThirdPartyProvidersMessage => T(
        "在线音源属于实验功能，提供商策略或接口变化可能导致暂时不可用。",
        "線上音源屬於實驗功能，提供商策略或介面變化可能導致暫時無法使用。",
        "Online sources are experimental and can become unavailable when provider policies or endpoints change.");
    public string OnlineCache => T("在线歌曲缓存", "線上歌曲快取", "Online song cache");
    public string OnlineCacheMaximum => T("缓存上限（GB）", "快取上限（GB）", "Cache limit (GB)");
    public string OnlineCacheDirectory => T("缓存目录", "快取目錄", "Cache directory");
    public string ChangeDirectory => T("更改目录", "更改目錄", "Change directory");
    public string ClearCache => T("清除所有缓存歌曲", "清除所有快取歌曲", "Clear all cached songs");
    public string CacheStatus(double current, double maximum, int files) => T(
        $"已缓存 {current:0.##} / {maximum:0.##} GB（{files} 首）",
        $"已快取 {current:0.##} / {maximum:0.##} GB（{files} 首）",
        $"Cached {current:0.##} / {maximum:0.##} GB ({files} songs)");
    public string AudioOutput => T("音频输出", "音訊輸出", "Audio output");
    public string OutputMode => T("输出模式", "輸出模式", "Output mode");
    public string ActiveOutput => T("当前输出", "目前輸出", "Active output");
    public string OutputDeviceId => T("输出设备 ID", "輸出裝置 ID", "Output device id");
    public string FadeInOut => T("淡入 / 淡出", "淡入 / 淡出", "Fade in / out");
    public string FadeDuration => T("淡化时长", "淡化時間", "Fade duration");
    public string DeveloperLogs => T("开发者日志", "開發者日誌", "Developer logs");
    public string Open => T("打开", "開啟", "Open");
    public string Entries => T("条记录", "筆記錄", "entries");
    public string Lossless => T("无损", "無損", "Lossless");
    public string HighQuality => T("高品质", "高音質", "High quality");
    public string StandardQuality => T("标准", "標準", "Standard");
    public string MpvName => T("MPV（自动）", "MPV（自動）", "MPV (automatic)");
    public string MpvDescription => T("由 MPV 自动选择可用的音频输出。", "由 MPV 自動選擇可用的音訊輸出。", "Let MPV select an available audio output automatically.");
    public string WasapiSharedName => T("WASAPI 共享", "WASAPI 共用", "WASAPI shared");
    public string WasapiSharedDescription => T("默认模式，可与其他应用同时播放。", "預設模式，可與其他應用程式同時播放。", "Default mode; other applications can play audio at the same time.");
    public string WasapiExclusiveName => T("WASAPI 独占", "WASAPI 獨佔", "WASAPI exclusive");
    public string WasapiExclusiveDescription => T("独占设备；失败后依次回退到共享和 MPV。", "獨佔裝置；失敗後依序回退到共用和 MPV。", "Use the device exclusively, then fall back to shared mode and MPV if needed.");

    public string SidebarToggle => T("展开或收起侧栏", "展開或收合側邊欄", "Expand or collapse sidebar");
    public string MusicHeader => T("音乐", "音樂", "Music");
    public string ExploreSection => T("探索", "探索", "Explore");
    public string HitsRadio => T("HITS 电台", "HITS 電台", "HITS Radio");
    public string LibrarySection => T("资料库", "資料庫", "Library");
    public string MyPlaylists => T("我的歌单", "我的歌單", "My playlists");
    public string SearchTitle => T("搜索", "搜尋", "Search");
    public string SearchOnlineLocalPlaceholder => T("搜索在线和本地音乐", "搜尋線上與本機音樂", "Search online and local music");
    public string SearchHistoryTitle => T("搜索历史", "搜尋記錄", "Search history");
    public string SearchInProgress => T("正在搜索…", "正在搜尋…", "Searching…");
    public string DeleteHistoryEntry => T("删除此记录", "刪除此筆記錄", "Delete this entry");
    public string NoSearchHistory => T("暂无搜索历史", "目前沒有搜尋記錄", "No search history yet");
    public string NoSearchResults => T("未找到相关歌曲、专辑或艺术家", "找不到相關歌曲、專輯或藝人", "No matching songs, albums, or artists found");
    public string PlaybackQueue => T("播放队列", "播放佇列", "Playback queue");
    public string PlaybackQueueEmpty => T("播放队列为空", "播放佇列是空的", "Your queue is empty");
    public string OpenNowPlaying => T("打开正在播放", "開啟目前播放內容", "Open now playing");
    public string PlaybackMode => T("切换播放模式", "切換播放模式", "Change playback mode");
    public string PreviousTrack => T("上一首", "上一首", "Previous track");
    public string PlayOrPause => T("播放或暂停", "播放或暫停", "Play or pause");
    public string NextTrack => T("下一首", "下一首", "Next track");
    public string FavoriteCurrentTrack => T("收藏当前歌曲", "收藏目前歌曲", "Favorite current track");
    public string PlaybackProgress => T("播放进度", "播放進度", "Playback progress");
    public string Volume => T("音量", "音量", "Volume");
    public string SearchOnlineLyrics => T("搜索在线歌词", "搜尋線上歌詞", "Search online lyrics");
    public string LyricsSearchPlaceholder => T("歌曲 / 歌手", "歌曲 / 歌手", "Song / artist");
    public string ActionSearch => T("搜索", "搜尋", "Search");
    public string AdjustLyricsOffset => T("调整歌词偏移", "調整歌詞偏移", "Adjust lyric offset");
    public string LyricsOffset => T("歌词偏移", "歌詞偏移", "Lyric offset");
    public string LyricsOffsetInputHint => T("请输入整数或一位小数，例如 +0.5 或 -1.0", "請輸入整數或一位小數，例如 +0.5 或 -1.0", "Enter an integer or one decimal place, such as +0.5 or -1.0");
    public string LyricsOffsetPositiveHint => T("正值会让歌词延后显示", "正值會讓歌詞延後顯示", "Positive values delay the lyrics");
    public string Apply => T("应用", "套用", "Apply");
    public string LyricsTools => T("歌词工具", "歌詞工具", "Lyric tools");
    public string Back => T("返回", "返回", "Back");
    public string HomeTitle => T("首页", "首頁", "Home");
    public string TodayTrending => T("今日趋势", "今日趨勢", "Today’s trends");
    public string TrendingDescription => T("汇集今天最受关注的作品，按全球趋势持续更新。", "收錄今日最受關注的作品，並持續更新全球趨勢。", "A daily selection of the most popular tracks worldwide.");
    public string PlayAll => T("播放全部", "播放全部", "Play all");
    public string ViewChart => T("查看榜单", "查看排行榜", "View chart");
    public string GlobalPopular => T("全球热门", "全球熱門", "Global hits");
    public string DiscoverSongs => T("发现好歌", "發現好歌", "Discover music");
    public string ForYou => T("为你推荐", "為你推薦", "For you");
    public string NextRecommendations => T("换一批", "換一批", "Show more");
    public string RecommendationLoading => T("正在挑选歌曲…", "正在挑選歌曲…", "Picking tracks…");
    public string RecommendationEmpty => T("暂时没有更多歌曲，请稍后刷新", "暫時沒有更多歌曲，請稍後重新整理", "No more tracks available. Try again later.");
    public string DailyAlbum => T("每日专辑", "每日專輯", "Album of the day");
    public string ViewAlbum => T("查看专辑", "查看專輯", "View album");
    public string RecommendationPrivacy => T("收听记录仅保存在本机。推荐时会用曲目 ID、歌名和歌手名在线查找相似歌曲。清除记录会保留收藏和歌单。",
        "收聽記錄僅保存在本機。推薦時會用曲目 ID、歌名和歌手名線上查找相似歌曲。清除記錄會保留收藏和歌單。",
        "Listening history stays on this device. Track IDs, song titles and artist names are used to find similar tracks online. Clearing history keeps favorites and playlists.");
    public string ClearRecommendations => T("清除听歌记录与推荐缓存", "清除聽歌記錄與推薦快取", "Clear listening history and recommendations");
    public string RecommendationsCleared => T("已清除听歌记录和推荐缓存", "已清除聽歌記錄和推薦快取", "History and recommendations cleared");
    public string RecommendationClearFailed => T("未能完全清除，请重试", "未能完全清除，請重試", "Could not clear all data. Try again.");
    public string PlayNow => T("立即播放", "立即播放", "Play now");
    public string Channels => T("频道", "頻道", "Channels");
    public string ExploreGenres => T("流派探索", "曲風探索", "Explore genres");
    public string AlbumUnavailable => T("专辑不可用", "專輯無法使用", "Album unavailable");
    public string LibraryTitle => T("库", "資料庫", "Library");
    public string RenameAlbum => T("重命名专辑", "重新命名專輯", "Rename album");
    public string ArtistPhoto => T("更换艺术家照片", "更換藝人照片", "Change artist photo");
    public string SearchPlaylists => T("搜索歌单", "搜尋歌單", "Search playlists");
    public string RenamePlaylist => T("重命名歌单", "重新命名歌單", "Rename playlist");
    public string ChangePlaylistCover => T("更改歌单封面", "變更歌單封面", "Change playlist cover");
    public string DeletePlaylist => T("删除歌单", "刪除歌單", "Delete playlist");
    public string DefaultPlaylistCover => T("默认封面", "預設封面", "Default cover");
    public string CollagePlaylistCover => T("拼接封面", "拼接封面", "Collage cover");
    public string PlaylistCoverAutoHint => T("按第一首歌的封面取色自动生成。", "依第一首歌的封面取色自動產生。", "Generated from the first song’s cover colours.");
    public string PlaylistCoverCollageHint => T("从歌单中选择 4 首歌，按 2×2 拼接。", "從歌單中選擇 4 首歌，按 2×2 拼接。", "Choose 4 songs from the playlist for a 2×2 collage.");
    public string PlaylistCoverRequiresFour => T("歌单至少需要 4 首歌才能使用拼接封面。", "歌單至少需要 4 首歌才能使用拼接封面。", "A playlist needs at least 4 songs for a collage cover.");
    public string PlaylistCoverRemaining(int count) => T($"还需选择 {count} 首歌", $"還需選擇 {count} 首歌", $"{count} more to select");
    public string PlaylistCoverReady => T("已选择 4 首歌", "已選擇 4 首歌", "4 songs selected");
    public string LocalMusic => T("本地音乐", "本機音樂", "Local music");
    public string SongCountUnit => T("首歌曲", "首歌曲", "songs");
    public string FolderCountUnit => T("个文件夹", "個資料夾", "folders");
    public string ManageFolders => T("管理文件夹", "管理資料夾", "Manage folders");
    public string LibrarySearchPlaceholder => T("搜索歌曲、艺术家或专辑", "搜尋歌曲、藝人或專輯", "Search songs, artists, or albums");
    public string LibraryScanFailed => T("曲库扫描失败", "音樂庫掃描失敗", "Library scan failed");
    public string SongsColumn => T("歌曲", "歌曲", "Song");
    public string ArtistsColumn => T("艺术家", "藝人", "Artist");
    public string AlbumsColumn => T("专辑", "專輯", "Album");
    public string DurationColumn => T("时长", "時長", "Duration");
    public string NoMusicFound => T("没有找到音乐", "找不到音樂", "No music found");
    public string AddMusicOrClearSearch => T("添加音乐文件夹，或清空当前搜索。", "新增音樂資料夾，或清除目前搜尋。", "Add a music folder or clear the current search.");
    public string FavoritesTitle => T("我最爱的", "我的最愛", "Favorites");
    public string FavoritesSearchPlaceholder => T("搜索收藏歌曲", "搜尋收藏歌曲", "Search favorite songs");
    public string NoMatchingFavorites => T("没有匹配的收藏歌曲", "找不到符合條件的收藏歌曲", "No matching favorite songs");
    public string FavoritesEmptyHint => T("收藏歌曲后会显示在这里", "收藏歌曲後會顯示在這裡", "Favorite songs will appear here");
    public string ArtistsTitle => T("艺术家", "藝人", "Artists");
    public string ArtistsSearchPlaceholder => T("搜索艺术家", "搜尋藝人", "Search artists");
    public string NoMatchingArtists => T("没有匹配的艺术家", "找不到符合條件的藝人", "No matching artists");
    public string AlbumsTitle => T("专辑", "專輯", "Albums");
    public string AlbumsSearchPlaceholder => T("搜索专辑 / 艺术家 / 歌名", "搜尋專輯 / 藝人 / 歌曲名稱", "Search albums / artists / songs");
    public string AddToQueue => T("添加到播放队列", "加入播放佇列", "Add to queue");
    public string FavoriteAlbumTracks => T("收藏专辑歌曲", "收藏專輯歌曲", "Favorite album tracks");
    public string ViewArtist => T("查看艺术家", "查看藝人", "View artist");
    public string TrackCountSeparator => T("首 ·", "首 ·", " tracks ·");
    public string NoMatchingAlbums => T("没有匹配的专辑", "找不到符合條件的專輯", "No matching albums");
    public string AddMusicOrAdjustSearch => T("添加音乐或调整搜索关键词", "新增音樂或調整搜尋關鍵字", "Add music or adjust your search");
    public string ReturnToAlbum => T("返回专辑", "返回專輯", "Back to album");
    public string CoverSearchPlaceholder => T("Track, artist or album", "歌曲、藝人或專輯", "Track, artist, or album");
    public string ServerCountUnit => T("台服务器", "台伺服器", "servers");
    public string NavidromeSectionTitle => T("Navidrome / Subsonic 音乐库", "Navidrome / Subsonic 音樂庫", "Navidrome / Subsonic Library");
    public string NavidromeSectionDescription => T(
        "连接自建 Navidrome 或兼容 Subsonic 的音乐服务器，与本地音乐混合浏览并直连播放。",
        "連線至自架 Navidrome 或相容 Subsonic 的音樂伺服器，與本機音樂混合瀏覽並直連播放。",
        "Connect a self-hosted Navidrome or Subsonic-compatible music server alongside your local library.");
    public string NavidromeManageServers => T("管理远程音乐库", "管理遠端音樂庫", "Manage remote library");
    public string NavidromeAddServer => T("添加服务器", "新增伺服器", "Add server");
    public string NavidromeEditServer => T("编辑服务器", "編輯伺服器", "Edit server");
    public string NavidromeSyncNow => T("立即同步", "立即同步", "Sync now");
    public string NavidromeSyncing => T("正在同步远程曲库…", "正在同步遠端曲庫…", "Syncing remote library…");
    public string NavidromeTestConnection => T("测试连接", "測試連線", "Test connection");
    public string NavidromeTestingConnection => T("正在测试连接…", "正在測試連線…", "Testing connection…");
    public string NavidromeConnectionSuccess => T("连接成功", "連線成功", "Connected");
    public string NavidromeSave => T("保存", "儲存", "Save");
    public string NavidromeCancel => T("取消", "取消", "Cancel");
    public string NavidromeEdit => T("编辑", "編輯", "Edit");
    public string NavidromeDelete => T("删除", "刪除", "Delete");
    public string NavidromeServerName => T("服务器名称", "伺服器名稱", "Server name");
    public string NavidromeServerNamePlaceholder => T("例如：家里 NAS", "例如：家中 NAS", "e.g. Home NAS");
    public string NavidromeServerUrl => T("服务器地址", "伺服器網址", "Server URL");
    public string NavidromeServerUrlPlaceholder => T(
        "例如：https://music.example.com 或 http://192.168.1.10:4533",
        "例如：https://music.example.com 或 http://192.168.1.10:4533",
        "e.g. https://music.example.com or http://192.168.1.10:4533");
    public string NavidromeUsername => T("用户名", "使用者名稱", "Username");
    public string NavidromePassword => T("密码", "密碼", "Password");
    public string NavidromePasswordEditHint => T("留空表示保持当前密码不变", "留空表示保持目前密碼不變", "Leave blank to keep the saved password");
    public string NavidromeSyncFavorites => T("双向同步红心收藏", "雙向同步紅心收藏", "Sync favorites (stars) with server");
    public string NavidromeCacheAudio => T("缓存已播放的远程音频到本地", "快取已播放的遠端音訊到本機", "Cache played remote audio locally");
    public string NavidromeNoServers => T("尚未添加远程音乐服务器", "尚未新增遠端音樂伺服器", "No remote music servers added");
    public string NavidromeAllDisabled => T("已添加的服务器均已停用", "已新增的伺服器均已停用", "All configured servers are disabled");
    public string NavidromeDisabled => T("已停用", "已停用", "Disabled");
    public string NavidromeWaitingSync => T("等待同步", "等待同步", "Waiting to sync");
    public string NavidromeConnected => T("已连接", "已連線", "Connected");
    public string NavidromeConnectionFailed => T("连接失败", "連線失敗", "Connection failed");
    public string NavidromeSummary(int enabledServers, int tracks) => T(
        $"已启用 {enabledServers} 台服务器 · {tracks} 首歌曲",
        $"已啟用 {enabledServers} 台伺服器 · {tracks} 首歌曲",
        $"{enabledServers} active server(s) · {tracks} songs");
    public string NavidromeSyncedTracks(int tracks) => T(
        $"已同步 · {tracks} 首歌曲",
        $"已同步 · {tracks} 首歌曲",
        $"Synced · {tracks} songs");
    public string NavidromeLastSynced(DateTimeOffset time) => T(
        $"最近同步 {time.ToLocalTime():HH:mm}",
        $"最近同步 {time.ToLocalTime():HH:mm}",
        $"Synced {time.ToLocalTime():HH:mm}");
    public string LibrarySummary(int tracks, int folders, int servers) => servers switch
    {
        > 0 when folders > 0 => T(
            $"{tracks} 首歌曲 · {folders} 个文件夹 · {servers} 台服务器",
            $"{tracks} 首歌曲 · {folders} 個資料夾 · {servers} 台伺服器",
            $"{tracks} songs · {folders} folders · {servers} servers"),
        > 0 => T(
            $"{tracks} 首歌曲 · {servers} 台服务器",
            $"{tracks} 首歌曲 · {servers} 台伺服器",
            $"{tracks} songs · {servers} servers"),
        _ => T(
            $"{tracks} 首歌曲 · {folders} 个文件夹",
            $"{tracks} 首歌曲 · {folders} 個資料夾",
            $"{tracks} songs · {folders} folders")
    };
    private string T(string simplified, string traditional, string english) => _language switch
    {
        "zh-TW" => traditional,
        "en-US" => english,
        _ => simplified
    };
}
