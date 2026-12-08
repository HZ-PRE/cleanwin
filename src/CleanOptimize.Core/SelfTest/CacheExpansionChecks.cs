using System.Diagnostics;
using System.Reflection;
using CleanOptimize.Core.Models;
using CleanOptimize.Core.Rules;
using CleanOptimize.Core.Security;
using CleanOptimize.Core.Store;
using CleanOptimize.Core.Utils;

namespace CleanOptimize.Core.SelfTest;

internal static class CacheExpansionChecks
{
    internal static void Run(Action<string, bool, string> report)
    {
        void Check(string name, Action<Fixture> action)
        {
            try { using var fixture = new Fixture(); action(fixture); report(name, true, ""); }
            catch (Exception ex) { report(name, false, ex.ToString()); }
        }
        Check("浏览器发现 Profile 6/42 及根级缓存，保留账号与离线内容", f =>
        {
            var expected = new[] { f.File(@"Default\Cache\Cache_Data\a"), f.File(@"Profile 6\Code Cache\b"),
                f.File(@"Profile 42\GPUCache\c"), f.File(@"Cache\root") };
            var keep = new[] { f.File(@"Profile 42\Login Data"), f.File(@"Profile 42\Cookies"), f.File(@"Profile 42\Bookmarks"),
                f.File(@"Profile 42\Service Worker\CacheStorage\offline"), f.File(@"Profile secrets\Cache\private") };
            var rule = new BrowserCacheRule("test_cache", "Test", f.Root);
            var scan = rule.ScanAsync(new ScanContext()).Result;
            Require(scan.Items.Select(x => x.Path).Order().SequenceEqual(expected.Order()) && scan.Items.All(x => !x.IsDirectory));
            var result = Clean(rule, scan);
            Require(result.SuccessCount == 4 && expected.All(p => !System.IO.File.Exists(p)) && keep.All(System.IO.File.Exists));
            Require(Directory.Exists(Path.Combine(f.Root, "Default", "Cache")));
        });
        Check("离线网页缓存独立确认，常规缓存和登录数据不混入", f =>
        {
            f.File(@"Profile 20\Cache\a"); f.File(@"Profile 20\Service Worker\CacheStorage\offline");
            f.File(@"Profile 20\Local Storage\data");
            var rule = new BrowserCacheRule("test_cache", "Test", f.Root).OfflineCache();
            var scan = rule.ScanAsync(new ScanContext()).Result;
            Require(rule.Risk == RiskLevel.Confirm && !rule.DefaultSelected && scan.Items.Count == 1 && scan.Items[0].Path.EndsWith("offline"));
        });
        Check("多段通配展开仅授权缓存叶目录，拒绝兄弟配置目录", f =>
        {
            var a = f.File(@"vendor\v1\profiles\p1\cache\a");
            var b = f.File(@"vendor\v2\profiles\p2\cache\b");
            var keep = f.File(@"vendor\v1\profiles\p1\config\settings");
            var rule = Rule(Path.Combine(f.Root, @"vendor\*\profiles\*\cache"));
            var scan = rule.ScanAsync(new ScanContext()).Result;
            Require(scan.Items.Count == 2 && scan.TotalSize == 8 && rule.AllowedRoots().Count() == 2);
            Require(SafetyGuard.ValidateForClean(keep, rule.AllowedRoots()) != null);
            var outcome = Clean(rule, scan);
            Require(outcome.SuccessCount == 2 && !System.IO.File.Exists(a) && !System.IO.File.Exists(b) && System.IO.File.Exists(keep));
        });
        Check("缓存逐文件保留近期、白名单及排除目录", f =>
        {
            var old = f.File(@"Cache\old");
            var recent = f.File(@"Cache\recent", days: 0);
            var keep = f.File(@"Cache\keep");
            var excluded = f.File(@"Cache\excluded\file");
            var rule = Rule(Path.Combine(f.Root, "Cache"));
            var scan = rule.ScanAsync(new ScanContext { Whitelist = new(StringComparer.OrdinalIgnoreCase) { keep }, ExcludedPaths = [Path.GetDirectoryName(excluded)!] }).Result;
            Require(scan.Items.Count == 1 && scan.Items[0].Path == old);
            var outcome = Clean(rule, scan);
            Require(outcome.SuccessCount == 1 && new[] { recent, keep, excluded }.All(System.IO.File.Exists));
        });
        Check("清理保留扫描后新增/修改文件以及新加入排除项", f =>
        {
            var change = f.File(@"Cache\change"); var excluded = f.File(@"Cache\excluded"); var remove = f.File(@"Cache\remove");
            var rule = Rule(Path.Combine(f.Root, "Cache")); var scan = rule.ScanAsync(new ScanContext()).Result;
            System.IO.File.WriteAllText(change, "new-content"); var added = f.File(@"Cache\added");
            SettingsService.Current.ExcludedPaths.Add(excluded);
            var result = Clean(rule, scan);
            Require(result.SuccessCount == 1 && result.SkipCount == 2 && !System.IO.File.Exists(remove));
            Require(new[] { change, excluded, added }.All(System.IO.File.Exists));
        });
        Check("跨规则与父子缓存路径去重，重新扫描不复用旧覆盖记录", f =>
        {
            f.File(@"cache\child\a"); f.File(@"cache\b");
            var child = Rule(Path.Combine(f.Root, @"cache\child")); var parent = Rule(Path.Combine(f.Root, "cache"));
            var scanner = new ScannerService(); var context = new ScanContext();
            foreach (var rules in new[] { new[] { child, parent }, new[] { parent, child }, new[] { parent, parent } })
            {
                var results = scanner.ScanAsync(rules, context, null).Result;
                Require(results.Sum(r => r.FileCount) == 2 && results.Sum(r => r.TotalSize) == 8);
            }
        });
        Check("不同文件模式和保留期限重叠时不重复统计", f =>
        {
            f.File(@"cache\old.log", days: 14); f.File(@"cache\fresh.log", days: 2); f.File(@"cache\other.bin", days: 14);
            var root = Path.Combine(f.Root, "cache");
            var oldLogs = new AppCacheRule("old", "old", RiskLevel.Low, true, "", "", null, root) { MinimumAgeDays = 7, FilePatterns = ["*.log"] };
            var all = Rule(root);
            foreach (var rules in new[] { new[] { oldLogs, all }, new[] { all, oldLogs } })
            {
                var results = new ScannerService().ScanAsync(rules, new ScanContext(), null).Result;
                Require(results.Sum(r => r.FileCount) == 3 && results.Sum(r => r.TotalSize) == 12);
            }
        });
        Check("深层缓存扫描不把未遍历层误判为已覆盖", f =>
        {
            var nested = string.Join(Path.DirectorySeparatorChar, Enumerable.Repeat("child", 14));
            f.File(Path.Combine("cache", nested, "deep"));
            var rules = new[] { Rule(Path.Combine(f.Root, "cache")), Rule(Path.Combine(f.Root, "cache", "child", "child")) };
            Require(new ScannerService().ScanAsync(rules, new ScanContext(), null).Result.Sum(r => r.FileCount) == 1);
        });
        Check("通配缓存跳过目录链接，不读取或清理链接目标", f =>
        {
            var outside = f.File(@"outside\cache\keep");
            Directory.CreateDirectory(Path.Combine(f.Root, "vendor"));
            Directory.CreateSymbolicLink(Path.Combine(f.Root, "vendor", "link"), Path.Combine(f.Root, "outside"));
            var rule = Rule(Path.Combine(f.Root, @"vendor\*\cache"));
            Require(rule.ScanAsync(new ScanContext()).Result.Items.Count == 0 && !rule.AllowedRoots().Any() && System.IO.File.Exists(outside));
        });
        Check("缓存和通配枚举响应取消", f =>
        {
            f.File(@"cache\file");
            using var cts = new CancellationTokenSource(); cts.Cancel();
            bool cancelled = false;
            try { Rule(Path.Combine(f.Root, "*")).ScanAsync(new ScanContext { Ct = cts.Token }).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { cancelled = true; }
            Require(cancelled);
        });
        Check("大量缓存按有界批次隔离，减少清单写入并可恢复", f =>
        {
            for (int i = 0; i < 1025; i++) f.File(@"cache\item" + i);
            var rule = Rule(Path.Combine(f.Root, "cache"));
            var scan = rule.ScanAsync(new ScanContext()).Result;
            SettingsService.Current.QuarantineEnabled = true;
            var quarantine = QuarantineService.Instance;
            _ = quarantine.Entries;
            int before = quarantine.ManifestWriteCount;
            var result = Clean(rule, scan);
            Require(result.QuarantineCount == 1025 && result.FreedBytes == 0 && result.QuarantinedBytes == 4100);
            Require(quarantine.ManifestWriteCount - before == 6 && Directory.Exists(Path.Combine(f.Root, "cache")));
            var recovered = new QuarantineService();
            Require(recovered.Entries.Count == 1025);
            var entry = recovered.Entries.First();
            Require(recovered.Restore(entry.Id) == null && System.IO.File.ReadAllText(entry.OriginalPath) == "test");
        });
        Check("软件仍运行时阻止缓存清理并说明原因", f =>
        {
            var file = f.File(@"cache\file");
            using var process = Process.GetCurrentProcess();
            var rule = new AppCacheRule("busy", "busy", RiskLevel.Low, true, "", "", [process.ProcessName], Path.GetDirectoryName(file)!);
            var result = Clean(rule, rule.ScanAsync(new ScanContext()).Result);
            Require(result.SkipCount == 1 && result.SuccessCount == 0 && result.Details[0].Status == CleanItemStatus.SkippedBusy && System.IO.File.Exists(file));
        });
        Check("更新运行或状态未知时拒绝清理，不停止任何服务", f =>
        {
            Require(WindowsUpdateSafety.StateAllowsCleanup(1) && Enumerable.Range(0, 9).Where(x => x != 1).All(x => !WindowsUpdateSafety.StateAllowsCleanup((uint)x)));
            var file = f.File("update.tmp");
            var rule = new UpdateCacheRule(() => "blocked-update");
            var scan = new RuleResult(); scan.Items.Add(new CleanItem { Path = file });
            var result = Clean(rule, scan);
            Require(result.SkipCount == 1 && result.Details[0].Note == "blocked-update" && System.IO.File.Exists(file));
        });
        Check("Office 文档缓存/编辑器本地历史/聊天凭证没有纳入新增目标", f =>
        {
            var apps = AppCacheCatalog.Build().OfType<AppCacheRule>().ToArray();
            string[] Targets(string id) => (string[])typeof(AppCacheRule).GetField("_targets", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(apps.Single(r => r.Id == id))!;
            Require(Targets("office_cache").All(p => !p.Contains("FileCache")) && apps.Single(r => r.Id == "office_cache").Risk == RiskLevel.Confirm);
            Require(Targets("jetbrains_cache").All(p => !p.Contains("LocalHistory")) && Targets("telegram_cache").All(p => p.EndsWith("cache")));
            Require(Targets("vscode_cache").All(p => !p.Contains('*') && !p.Contains("Service Worker")));
        });
        Check("所有离线媒体、开发缓存和系统组件维护均需确认", f =>
        {
            var rules = new RuleCatalog().Rules;
            Require(rules.Select(r => r.Id).Distinct().Count() == rules.Count);
            Require(rules.Where(r => r.Id.Contains("offline_cache") || new[] { "office_cache", "spotify_media_cache", "dev_caches", "component_cleanup" }.Contains(r.Id))
                .All(r => !r.DefaultSelected && r.Risk >= RiskLevel.Confirm));
            Require(rules.OfType<BrowserCacheRule>().Count() == 16 && ExpandedCacheCatalog.Build().Count() == 11);
        });
        Check("组件维护只调用官方入口，不启用不可逆基础重置或虚报空间", f =>
        {
            var command = ComponentCleanupRule.Command();
            Require(command.FileName == Path.Combine(Environment.SystemDirectory, "dism.exe") && !command.UseShellExecute &&
                command.ArgumentList.Contains("/NoRestart") && !command.ArgumentList.Any(a => a.Contains("ResetBase", StringComparison.OrdinalIgnoreCase)));
            int calls = 0; var rule = new ComponentCleanupRule(() => { calls++; return Task.FromResult(true); });
            var result = Clean(rule, rule.ScanAsync(new ScanContext()).Result);
            Require(calls == 1 && result.SuccessCount == 1 && result.FreedBytes == 0 && !rule.AllowedRoots().Any());
        });
    }

    private static AppCacheRule Rule(string root) => new("fixture", "fixture", RiskLevel.Low, true, "", "", null, root);
    private static CleanSummary Clean(IScanRule rule, RuleResult scan) => new CleanService().CleanAsync(
        [new CleanRequestRule { Rule = rule, Result = scan, Selected = scan.Items }], CancellationToken.None, null).GetAwaiter().GetResult();
    private static void Require(bool condition) { if (!condition) throw new InvalidOperationException("Cache expansion invariant failed"); }
    private sealed class Fixture : IDisposable
    {
        private readonly string _prior = SettingsService.DataDir;
        private readonly AppSettings _settings = SettingsService.Current;
        internal string Root { get; }
        internal Fixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "CleanOptimizeCacheTests_" + Guid.NewGuid().ToString("N"));
            SettingsService.InitializeSelfTest(Path.Combine(Root, "settings"));
            SettingsService.Current.QuarantineEnabled = false;
        }
        internal string File(string relative, int days = 14)
        {
            var file = Path.Combine(Root, relative); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            System.IO.File.WriteAllText(file, "test"); System.IO.File.SetLastWriteTime(file, DateTime.Now.AddDays(-days)); return file;
        }
        public void Dispose() { SettingsService.InitializeSelfTest(_prior, _settings); FileUtil.DeleteDirectoryTree(Root); }
    }
}
