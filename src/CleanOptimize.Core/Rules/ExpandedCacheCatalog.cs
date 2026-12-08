using CleanOptimize.Core.Models;

namespace CleanOptimize.Core.Rules;

/// <summary>Explicit version-specific cache leaves only. Missing layouts are skipped, never guessed by a global search.</summary>
internal static class ExpandedCacheCatalog
{
    internal static IEnumerable<IScanRule> Build()
    {
        yield return Web("dingtalk_cache", "钉钉网页缓存", @"%APPDATA%\DingTalk", "DingTalk");
        yield return Web("lark_cache", "飞书网页缓存", @"%APPDATA%\Lark", "Lark");
        yield return Logs("wecom_logs", "企业微信旧日志", ["WXWork"], @"%APPDATA%\Tencent\WXWork\Log", @"%LOCALAPPDATA%\Tencent\WXWork\Log");
        yield return Logs("meeting_logs", "腾讯会议 / Zoom 旧日志", ["WeMeet", "wemeetapp", "Zoom"], @"%APPDATA%\Tencent\WeMeet\logs", @"%APPDATA%\Zoom\logs");
        yield return Web("cursor_cache", "Cursor 缓存", @"%APPDATA%\Cursor", "Cursor");
        yield return Web("windsurf_cache", "Windsurf 缓存", @"%APPDATA%\Windsurf", "Windsurf");
        yield return Web("vscodium_cache", "VSCodium 缓存", @"%APPDATA%\VSCodium", "VSCodium");
        yield return new AppCacheRule("music_web_cache", "网易云音乐 / QQ 音乐网页缓存", RiskLevel.Low, true,
            "音乐客户端内嵌网页的代码与图片缓存", "页面需重新加载；不扫描下载歌曲、离线音乐和用户资料", ["cloudmusic", "QQMusic"],
            @"%LOCALAPPDATA%\NetEase\CloudMusic\webdata\Cache",
            @"%LOCALAPPDATA%\NetEase\CloudMusic\webdata\Code Cache",
            @"%APPDATA%\Tencent\QQMusic\Cache\Cache_Data");
        yield return new AppCacheRule("vlc_art_cache", "VLC 封面缓存", RiskLevel.Low, true,
            "播放器下载或生成的专辑封面", "封面可能需要重新获取；不清理视频、音乐和播放列表", ["vlc"], @"%APPDATA%\vlc\art");
        yield return new AppCacheRule("spotify_media_cache", "Spotify 媒体缓存", RiskLevel.Confirm, false,
            "Spotify 本地媒体存储", "可能失去离线播放能力并需要重新下载，确认不再需要后清理", ["Spotify"], @"%LOCALAPPDATA%\Spotify\Storage");
        yield return new AppCacheRule("launcher_web_cache", "游戏启动器网页缓存", RiskLevel.Low, true,
            "Battle.net / EA 启动器内嵌网页缓存", "网页首次打开可能略慢；不扫描游戏安装目录、下载与存档", ["Battle.net", "Agent", "EADesktop", "EABackgroundService"],
            @"%LOCALAPPDATA%\Battle.net\BrowserCache\Cache",
            @"%LOCALAPPDATA%\Battle.net\BrowserCache\GPUCache",
            @"%LOCALAPPDATA%\Electronic Arts\EA Desktop\CEF\Cache");
    }

    private static AppCacheRule Web(string id, string name, string root, string process) => new(id, name, RiskLevel.Low, true,
        "客户端内嵌网页的临时缓存", "下次打开需重建缓存；保留账号数据、文档、聊天记录与备份", [process],
        root + @"\Cache", root + @"\Code Cache", root + @"\GPUCache");

    private static AppCacheRule Logs(string id, string name, string[] processes, params string[] roots) => new(id, name, RiskLevel.Low, true,
        "软件七天以上的诊断日志", "旧排障日志将删除；保留会议录制、聊天记录与用户文件", processes, roots)
        { MinimumAgeDays = 7, FilePatterns = ["*.log", "*.log.*", "*.etl"] };
}
