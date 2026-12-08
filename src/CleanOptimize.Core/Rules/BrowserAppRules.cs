using System.IO;
using CleanOptimize.Core.Models;
using CleanOptimize.Core.Utils;

namespace CleanOptimize.Core.Rules;

// ————————————————————————— 浏览器缓存 —————————————————————————

/// <summary>Chromium 系浏览器的用户数据目录布局一致，统一处理。</summary>
public sealed class BrowserCacheRule : RuleBase
{
    private readonly string _userDataDir;
    private readonly string[] _exes;
    private readonly string _browserName;
    private bool _offline;
    protected override string[] ProcessesToProtect => _exes;

    public override string Id { get; }
    public override string Name => _offline ? $"{_browserName} 离线网页缓存" : $"{_browserName} 缓存";
    public override RuleGroup Group => RuleGroup.BrowserCache;
    public override RiskLevel Risk => _offline ? RiskLevel.Confirm : RiskLevel.Low;
    public override string Reason => "浏览器为加速网页加载生成的缓存文件";
    public override string Impact => _offline ? "离线网页及网页应用可能需要联网重新加载；不清理登录信息和密码" : "网页首次打开可能略慢；不影响登录状态、密码与历史记录";
    public override bool CanRestore => false;

    public BrowserCacheRule(string id, string browserName, string userDataDir, params string[] exes)
    {
        Id = id;
        _browserName = browserName;
        _userDataDir = Environment.ExpandEnvironmentVariables(userDataDir);
        _exes = exes;
    }

    public override IEnumerable<string> AllowedRoots()
    {
        foreach (var profile in CachePaths.BrowserProfiles(_userDataDir, new ScanContext()))
            foreach (var sub in _offline ? OfflineSubDirs : CacheSubDirs)
                yield return PathUtil.Normalize(Path.Combine(profile, sub));
    }

    public BrowserCacheRule OfflineCache() => new BrowserCacheRule(Id.Replace("_cache", "_offline_cache"), _browserName, _userDataDir, _exes) { _offline = true };
    private static readonly string[] OfflineSubDirs = [@"Service Worker\CacheStorage", @"Service Worker\ScriptCache"];

    private static readonly string[] CacheSubDirs =
    [
        @"Cache",
        @"Code Cache",
        @"GPUCache",
        @"Media Cache",
        @"DawnCache",
        @"GrShaderCache",
        @"ShaderCache",
        @"GraphiteDawnCache",
        @"Crashpad\completed",
        @"Crashpad\reports",
        @"Crashpad\pending",
    ];

    public override Task<RuleResult> ScanAsync(ScanContext ctx)
    {
        var res = new RuleResult
        {
            RuleId = Id, Name = Name, Group = Group, Risk = Risk,
            Reason = Reason, Impact = Impact, CanRestore = false, VerifyFileSnapshot = true,
        };
        if (ProcRunning(_exes.Select(e => System.IO.Path.GetFileNameWithoutExtension(e)).ToArray()))
            res.RunningProcesses.AddRange(_exes);

        if (!Directory.Exists(_userDataDir)) return Task.FromResult(res);

        foreach (var pdir in CachePaths.BrowserProfiles(_userDataDir, ctx))
        {
            foreach (var sub in _offline ? OfflineSubDirs : CacheSubDirs)
            {
                var cdir = System.IO.Path.Combine(pdir, sub);
                AddDirFiles(res, ctx, cdir, "*", recursive: true);
            }
        }
        return Task.FromResult(res);
    }
}

public sealed class FirefoxCacheRule : RuleBase
{
    protected override string[] ProcessesToProtect => ["firefox"];
    public override string Id => "firefox_cache";
    public override string Name => "Firefox 缓存";
    public override RuleGroup Group => RuleGroup.BrowserCache;
    public override RiskLevel Risk => RiskLevel.Low;
    public override bool CanRestore => false;
    public override string Reason => "浏览器为加速网页加载生成的缓存文件";
    public override string Impact => "网页首次打开可能略慢；不影响登录状态、密码与历史记录";

    public override IEnumerable<string> AllowedRoots()
    {
        yield return PathUtil.Normalize(Exp(@"%LOCALAPPDATA%\Mozilla\Firefox"));
    }

    public override Task<RuleResult> ScanAsync(ScanContext ctx)
    {
        var res = new RuleResult
        {
            RuleId = Id, Name = Name, Group = Group, Risk = Risk,
            Reason = Reason, Impact = Impact, CanRestore = false,
        };
        if (ProcRunning("firefox")) res.RunningProcesses.Add("firefox.exe");

        var profilesRoot = Exp(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles");
        if (Directory.Exists(profilesRoot))
        {
            foreach (var profile in CachePaths.Directories(profilesRoot, "*", ctx))
            {
                foreach (var sub in new[] { "cache2", "startupCache", "shader-cache", "thumbnails", "crashes", "minidumps" })
                    AddDirFiles(res, ctx, System.IO.Path.Combine(profile, sub), "*", recursive: true);
            }
        }
        res.VerifyFileSnapshot = true;
        AddDirFiles(res, ctx, Exp(@"%LOCALAPPDATA%\Mozilla\Firefox\Crash Reports"), "*", recursive: true);
        return Task.FromResult(res);
    }

}

// ————————————————————————— 应用缓存 —————————————————————————

/// <summary>
/// 通用应用缓存规则：只枚举明确缓存根内的文件，保留目录、近期文件、白名单与排除项。
/// </summary>
public sealed class AppCacheRule : RuleBase
{
    private readonly string[] _targets;
    private readonly string[]? _processes;
    private readonly string _id, _name, _reason, _impact;
    protected override string[] ProcessesToProtect => _processes ?? [];
    public double MinimumAgeDays { get; init; }
    public string[] FilePatterns { get; init; } = ["*"];

    public override string Id => _id;
    public override string Name => _name;
    public override RuleGroup Group => RuleGroup.AppCache;
    public override RiskLevel Risk { get; }
    public override bool DefaultSelected { get; }
    public override bool CanRestore { get; }
    public override string Reason => _reason;
    public override string Impact => _impact;

    public AppCacheRule(string id, string name, RiskLevel risk, bool defaultSelected,
        string reason, string impact, string[]? processes, params string[] targets)
    {
        _id = id; _name = name; Risk = risk; DefaultSelected = defaultSelected;
        CanRestore = risk <= RiskLevel.Confirm;
        _reason = reason; _impact = impact; _processes = processes; _targets = targets;
    }

    public override IEnumerable<string> AllowedRoots()
    {
        foreach (var raw in _targets)
            foreach (var path in CachePaths.Expand(raw, new ScanContext())) yield return path;
    }

    public override Task<RuleResult> ScanAsync(ScanContext ctx)
    {
        var res = new RuleResult
        {
            RuleId = Id, Name = Name, Group = Group, Risk = Risk,
            Reason = Reason, Impact = Impact, CanRestore = CanRestore, VerifyFileSnapshot = true,
        };
        if (_processes != null && ProcRunning(_processes.Select(p => System.IO.Path.GetFileNameWithoutExtension(p)).ToArray()))
            res.RunningProcesses.AddRange(_processes);

        foreach (var raw in _targets)
            foreach (var path in CachePaths.Expand(raw, ctx))
                foreach (var pattern in FilePatterns)
                    AddDirFiles(res, ctx, path, pattern, recursive: true, minimumAgeDays: MinimumAgeDays);
        return Task.FromResult(res);
    }

}

public static class AppCacheCatalog
{
    /// <summary>构建内置应用缓存规则。数据布局按主流版本维护，路径只含缓存/日志，绝不含用户聊天内容与存档。</summary>
    public static List<IScanRule> Build() => new()
    {
        new AppCacheRule("wechat_cache", "微信 (缓存/日志)", RiskLevel.Low, true,
            "微信客户端的运行日志与网页缓存",
            "不影响聊天记录；聊天文件保存在用户目录中，本规则不会触碰",
            ["WeChat", "Weixin"],
            @"%APPDATA%\Tencent\WeChat\log",
            @"%APPDATA%\Tencent\xwechat\logs") { MinimumAgeDays = 7 },
        new AppCacheRule("qq_cache", "QQ (缓存/日志)", RiskLevel.Low, true,
            "QQ 客户端的运行日志与组件缓存",
            "不影响聊天记录；聊天文件保存在用户目录中，本规则不会触碰",
            ["QQ"],
            @"%APPDATA%\Tencent\QQ\Logs",
            @"%APPDATA%\Tencent\QQ\Temp",
            @"%APPDATA%\Tencent\QQ\nr\versions\*\cache"),
        new AppCacheRule("discord_cache", "Discord 缓存", RiskLevel.Low, true,
            "Discord 桌面客户端的网页缓存",
            "应用内图片/视频需要重新加载；不影响账号与消息",
            ["Discord"],
            @"%APPDATA%\discord\Cache",
            @"%APPDATA%\discord\Code Cache",
            @"%APPDATA%\discord\GPUCache",
            @"%APPDATA%\discord\Crashpad"),
        new AppCacheRule("telegram_cache", "Telegram 媒体缓存", RiskLevel.Confirm, false,
            "Telegram 已下载媒体的本地缓存",
            "聊天记录在云端不受影响，但离线可看的图片/视频需要重新下载",
            ["Telegram"],
            @"%APPDATA%\Telegram Desktop\tdata\user_data\cache",
            @"%APPDATA%\Telegram Desktop\tdata\user_data\media_cache"),
        new AppCacheRule("teams_cache", "Microsoft Teams 缓存", RiskLevel.Low, true,
            "Teams 桌面客户端的网页与组件缓存",
            "下次启动 Teams 需要重新加载；不影响账号与聊天",
            ["ms-teams", "Teams"],
            @"%APPDATA%\Microsoft\Teams\Cache",
            @"%APPDATA%\Microsoft\Teams\GPUCache",
            @"%APPDATA%\Microsoft\Teams\logs",
            @"%LOCALAPPDATA%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\Code Cache",
            @"%LOCALAPPDATA%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\Cache"),
        new AppCacheRule("office_cache", "Office 旧诊断日志", RiskLevel.Confirm, false,
            "Office 七天以上的诊断日志，不包括文档上传缓存",
            "旧排障日志将删除；保留未同步文档、自动恢复文件与 OfficeFileCache",
            ["WINWORD", "EXCEL", "POWERPNT", "OUTLOOK", "MSOSYNC"],
            @"%LOCALAPPDATA%\Microsoft\Office\OTele") { MinimumAgeDays = 7, FilePatterns = ["*.log", "*.etl"] },
        new AppCacheRule("onedrive_logs", "OneDrive 日志", RiskLevel.Safe, true,
            "OneDrive 同步产生的诊断日志",
            "不影响同步与文件",
            null,
            @"%LOCALAPPDATA%\Microsoft\OneDrive\logs",
            @"%LOCALAPPDATA%\Microsoft\OneDrive\setup\logs"),
        new AppCacheRule("nvidia_cache", "NVIDIA / AMD 图形缓存", RiskLevel.Low, true,
            "显卡驱动生成的着色器与材质编译缓存",
            "游戏首次启动需重新编译，可能略微变慢",
            null,
            @"%LOCALAPPDATA%\NVIDIA Corporation\NV_Cache"),
        new AppCacheRule("steam_htmlcache", "Steam 网页缓存", RiskLevel.Low, true,
            "Steam 内置浏览器（商店/社区页面）的缓存",
            "商店页面首次打开略慢；不影响游戏本体、存档与库存",
            ["steam"],
            @"%LOCALAPPDATA%\Steam\htmlcache"),
        new AppCacheRule("epic_cache", "Epic Games 启动器缓存", RiskLevel.Low, true,
            "Epic 启动器网页视图的缓存与日志",
            "不影响已安装游戏与账号",
            ["EpicGamesLauncher"],
            @"%LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache*",
            @"%LOCALAPPDATA%\EpicGamesLauncher\Saved\Logs"),
        new AppCacheRule("vscode_cache", "VS Code 缓存", RiskLevel.Low, true,
            "VS Code 的界面缓存与崩溃日志",
            "下次启动需重建索引，窗口布局与扩展不受影响",
            ["Code"],
            @"%APPDATA%\Code\Cache",
            @"%APPDATA%\Code\CachedData",
            @"%APPDATA%\Code\Code Cache",
            @"%APPDATA%\Code\GPUCache",
            @"%APPDATA%\Code\logs"),
        new AppCacheRule("dev_caches", "开发工具缓存 (npm/pip/NuGet/Gradle)", RiskLevel.Confirm, false,
            "包管理器下载的依赖缓存与构建产物",
            "下次构建/安装需重新下载依赖或重建索引，消耗额外网络流量",
            ["node", "python", "dotnet", "java", "uv"],
            @"%LOCALAPPDATA%\npm-cache",
            @"%LOCALAPPDATA%\pip\cache",
            @"%USERPROFILE%\.nuget\packages",
            @"%USERPROFILE%\.gradle\caches",
            @"%USERPROFILE%\.m2\repository",
            @"%LOCALAPPDATA%\Yarn\Cache",
            @"%LOCALAPPDATA%\pnpm-cache",
            @"%LOCALAPPDATA%\uv\cache") { MinimumAgeDays = 7 },
        new AppCacheRule("jetbrains_cache", "JetBrains IDE 缓存", RiskLevel.Confirm, false,
            "JetBrains 系列 IDE 的索引缓存与旧日志",
            "下次打开项目需重建索引；保留 LocalHistory、配置与项目文件",
            ["idea64", "pycharm64", "webstorm64", "rider64", "clion64", "goland64", "datagrip64"],
            @"%LOCALAPPDATA%\JetBrains\*\caches",
            @"%LOCALAPPDATA%\JetBrains\*\log"),
    };
}
