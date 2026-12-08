using CleanOptimize.Core.Models;
using CleanOptimize.Core.Store;
using CleanOptimize.Core.Utils;

namespace CleanOptimize.Core.Rules;

public sealed class RuleCatalog
{
    public List<IScanRule> Rules { get; }

    public RuleCatalog() => Rules = BuildBuiltinRules();

    public static List<IScanRule> BuildBuiltinRules()
    {
        var list = new List<IScanRule>
        {
            new UserTempRule(),
            new WindowsTempRule(),
            new ErrorReportsRule(),
            new ThumbnailCacheRule(),
            new ShaderCacheRule(),
            new WindowsLogsRule(),
            new ComponentCleanupRule(),
            new UpdateCacheRule(),
            new DeliveryOptimizationRule(),
            new RecycleBinRule(),
            new BrowserCacheRule("edge_cache", "Microsoft Edge",
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data", "msedge.exe"),
            new BrowserCacheRule("chrome_cache", "Google Chrome",
                @"%LOCALAPPDATA%\Google\Chrome\User Data", "chrome.exe"),
            new BrowserCacheRule("brave_cache", "Brave",
                @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data", "brave.exe"),
            new BrowserCacheRule("opera_cache", "Opera",
                @"%LOCALAPPDATA%\Opera Software\Opera Stable", "opera.exe"),
            new BrowserCacheRule("opera_roaming_cache", "Opera (Roaming)",
                @"%APPDATA%\Opera Software\Opera Stable", "opera.exe"),
            new BrowserCacheRule("opera_gx_cache", "Opera GX",
                @"%APPDATA%\Opera Software\Opera GX Stable", "opera.exe"),
            new BrowserCacheRule("vivaldi_cache", "Vivaldi",
                @"%LOCALAPPDATA%\Vivaldi\User Data", "vivaldi.exe"),
            new BrowserCacheRule("chromium_cache", "Chromium",
                @"%LOCALAPPDATA%\Chromium\User Data", "chrome.exe", "chromium.exe"),
            new FirefoxCacheRule(),
            new RecentFilesRule(),
            new JumpListRule(),
            new RunMruRule(),
            new SearchHistoryRule(),
            new DnsCacheRule(),
            new ClipboardRule(),
            new BrowserPrivacyRule("edge_history", "Microsoft Edge",
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data", ["msedge.exe"], cookies: false),
            new BrowserPrivacyRule("chrome_history", "Google Chrome",
                @"%LOCALAPPDATA%\Google\Chrome\User Data", ["chrome.exe"], cookies: false),
            new BrowserPrivacyRule("edge_cookies", "Microsoft Edge",
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data", ["msedge.exe"], cookies: true),
            new BrowserPrivacyRule("chrome_cookies", "Google Chrome",
                @"%LOCALAPPDATA%\Google\Chrome\User Data", ["chrome.exe"], cookies: true),
        };
        list.AddRange(AppCacheCatalog.Build());
        list.AddRange(ExpandedCacheCatalog.Build());
        list.AddRange(list.OfType<BrowserCacheRule>().Select(r => r.OfflineCache()).ToArray());
        list.Add(new CustomFoldersRule()); // General user folders follow narrowly scoped built-in rules.
        return list;
    }
}

/// <summary>扫描编排：按组顺序执行所有规则，汇报进度。</summary>
public sealed class ScannerService
{
    private readonly RuleCatalog _catalog;

    public ScannerService(RuleCatalog? catalog = null)
        => _catalog = catalog ?? new RuleCatalog();

    public IReadOnlyList<IScanRule> Rules => _catalog.Rules;

    public ScanContext BuildContext(CancellationToken ct, Action<string>? detail = null)
    {
        var s = SettingsService.Current;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long lastDetail = -100;
        return new ScanContext
        {
            Ct = ct,
            Detail = detail == null ? null : path =>
            {
                var elapsed = clock.ElapsedMilliseconds;
                if (elapsed - lastDetail < 100) return;
                lastDetail = elapsed;
                detail(path);
            },
            SkipRecentMinutes = s.SkipRecentMinutes,
            Whitelist = new HashSet<string>(s.Whitelist, StringComparer.OrdinalIgnoreCase),
            ExcludedPaths = s.ExcludedPaths.ToList(),
        };
    }

    /// <summary>扫描指定规则集合（null = 全部）。</summary>
    public async Task<List<RuleResult>> ScanAsync(
        IEnumerable<IScanRule>? rules,
        ScanContext ctx,
        IProgress<ScanProgress>? progress)
    {
        var targets = (rules ?? _catalog.Rules).ToList();
        ctx.ResetCoverage();
        var results = new List<RuleResult>(targets.Count);
        int index = 0;
        long foundBytes = 0;
        int foundFiles = 0;
        foreach (var rule in targets)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgress
            {
                Stage = rule.Name,
                Detail = "",
                RuleIndex = ++index,
                RuleTotal = targets.Count,
                FoundBytes = foundBytes,
                FoundFiles = foundFiles,
            });
            RuleResult res;
            int checkpoint = ctx.CoverageCheckpoint;
            try
            {
                // 多数规则同步枚举文件后返回已完成任务，必须离开 UI 线程执行。
                res = await Task.Run(() => rule.ScanAsync(ctx), ctx.Ct);
            }
            catch (OperationCanceledException)
            {
                ctx.RollbackCoverage(checkpoint);
                throw;
            }
            catch (Exception ex)
            {
                // A discarded partial result must not hide files from subsequent rules.
                ctx.RollbackCoverage(checkpoint);
                res = new RuleResult
                {
                    RuleId = rule.Id, Name = rule.Name, Group = rule.Group, Risk = rule.Risk,
                    Reason = rule.Reason, Impact = rule.Impact, Error = ex.Message,
                };
            }
            res.DefaultSelected = rule.DefaultSelected && rule.Risk <= RiskLevel.Low &&
                rule.Group != RuleGroup.Privacy && res.Error == null;
            foundBytes += res.TotalSize;
            foundFiles += res.FileCount;
            results.Add(res);
            progress?.Report(new ScanProgress
            {
                Stage = rule.Name,
                Detail = "完成",
                RuleIndex = index,
                RuleTotal = targets.Count,
                FoundBytes = foundBytes,
                FoundFiles = foundFiles,
            });
        }
        return results;
    }

}
