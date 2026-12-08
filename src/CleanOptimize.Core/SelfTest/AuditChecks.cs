using System.Text.Json;
using CleanOptimize.Core.Models;
using CleanOptimize.Core.Rules;
using CleanOptimize.Core.Security;
using CleanOptimize.Core.Store;
using CleanOptimize.Core.Utils;

namespace CleanOptimize.Core.SelfTest;

internal static class AuditChecks
{
    internal static void Run(Action<string, bool, string> report)
    {
        void Check(string name, Action<Fixture> action)
        {
            try { using var fixture = new Fixture(); action(fixture); report(name, true, ""); }
            catch (Exception ex) { report(name, false, ex.ToString()); }
        }

        Check("磁盘根规范化保持绝对路径、子路径匹配和根目录删除保护", f =>
        {
            var root = Path.GetPathRoot(f.Root)!;
            Require(PathUtil.Normalize(root) == root && PathUtil.IsLocalPath(PathUtil.Normalize(root)));
            Require(PathUtil.IsUnder(f.Root, root) && PathUtil.IsUnder(root, root));
            Require(!PathUtil.IsUnder(f.Root + "2", f.Root) && !PathUtil.IsUnder(f.Root, ""));
            Require(SafetyGuard.FindDenyReason(root) != null);
            Require(PathUtil.Normalize(f.Root + "\\") == f.Root);
        });
        Check("失败规则的部分扫描不会遮蔽后续重叠规则", f =>
        {
            f.File("cache/a.log"); f.File("cache/b.LOG");
            var catalog = new RuleCatalog(); catalog.Rules.Clear();
            catalog.Rules.Add(new ProbeRule(f.Cache, fail: true));
            catalog.Rules.Add(new ProbeRule(f.Cache));
            var results = new ScannerService(catalog).ScanAsync(null, new ScanContext { SkipRecentMinutes = 0 }, null).Result;
            Require(results[0].Error != null && results[1].FileCount == 2 && results[1].TotalSize == 8);
        });
        Check("取消规则回滚扫描覆盖且保留更早规则的去重信息", f =>
        {
            f.File("cache/a.log");
            using var cancel = new CancellationTokenSource();
            var context = new ScanContext { Ct = cancel.Token, SkipRecentMinutes = 0 };
            var catalog = new RuleCatalog(); catalog.Rules.Clear();
            catalog.Rules.Add(new ProbeRule(f.Cache, cancel: cancel));
            try
            {
                new ScannerService(catalog).ScanAsync(null, context, null).GetAwaiter().GetResult();
                throw new InvalidOperationException("Cancellation was lost");
            }
            catch (OperationCanceledException) { }
            Require(!context.MayOverlap(f.Cache));
            context.Cover(f.Cache, "*", true, 0, 0, DateTime.MaxValue);
            var checkpoint = context.CoverageCheckpoint;
            context.Cover(f.Cache, "*.log", true, 0, 0, DateTime.MaxValue);
            context.Cover(Path.Combine(f.Cache, "child"), "*", true, 0, 0, DateTime.MaxValue);
            context.RollbackCoverage(checkpoint);
            Require(context.CoverageCheckpoint == 1 && context.Covered(f.Cache, "*", true, 0, 0));
        });
        Check("通配扫描与覆盖去重使用相同大小写和问号语义", f =>
        {
            f.File("cache/a.LOG"); f.File("cache/b.log"); f.File("cache/long.log"); f.File("cache/keep.txt");
            var context = new ScanContext { SkipRecentMinutes = 0 };
            var first = new ProbeRule(f.Cache, pattern: "?.log").ScanAsync(context).Result;
            var second = new ProbeRule(f.Cache, pattern: "*").ScanAsync(context).Result;
            Require(first.FileCount == 2 && second.FileCount == 2 &&
                first.Items.Concat(second.Items).Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 4);
        });
        Check("隔离区统计不复制清单，批量清空保留占用项和顺序", f =>
        {
            var items = Enumerable.Range(0, 512).Select(i => new CleanItem { Path = f.File($"cache/{i}.tmp") }).ToArray();
            var q = new QuarantineService();
            q.MoveBatchIntoQuarantine(items, "audit", CancellationToken.None, null, (_, ok, error) => Require(ok));
            var entries = q.Entries;
            Require(q.TotalBytes == 2048);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) Require(q.TotalBytes == 2048);
            Require(GC.GetAllocatedBytesForCurrentThread() - allocated < 4096);
            using (var held = new FileStream(Path.Combine(SettingsService.QuarantineDir, entries[256].StoredName), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var result = q.PurgeAllDetailed();
                Require(result.DeletedCount == 511 && result.Failures.Count == 1 && q.TotalBytes == 4);
                Require(new QuarantineService().Entries.Single().Id == entries[256].Id);
            }
            Require(q.PurgeAll() == 1 && q.TotalBytes == 0);
        });
        Check("过期隔离清理保留未到期和占用记录，空操作不重写清单", f =>
        {
            var q = new QuarantineService();
            foreach (var name in new[] { "expired", "locked", "future" }) Require(q.MoveIntoQuarantine(f.File("cache/" + name), "audit", out _));
            var entries = q.Entries;
            entries[0].ExpireAt = entries[1].ExpireAt = DateTime.Now.AddDays(-1);
            // Persist a fixture representing an existing manifest from an earlier run.
            System.IO.File.WriteAllText(Path.Combine(SettingsService.DataDir, "quarantine.json"), JsonSerializer.Serialize(entries));
            q = new QuarantineService();
            using (var held = new FileStream(Path.Combine(SettingsService.QuarantineDir, entries[1].StoredName), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                q.PurgeExpired();
                Require(q.Entries.Select(e => e.Id).SequenceEqual(entries.Skip(1).Select(e => e.Id)));
                int writes = q.ManifestWriteCount;
                q.PurgeExpired(); Require(q.ManifestWriteCount == writes);
            }
            q.PurgeExpired(); Require(q.Entries.Single().Id == entries[2].Id);
        });
        Check("配置序列化和替换失败保留原文件且不遗留临时文件", f =>
        {
            SettingsService.Current.Theme = "dark"; SettingsService.Save();
            var path = Path.Combine(SettingsService.DataDir, "settings.json");
            var original = System.IO.File.ReadAllText(path);
            SettingsService.Current.WindowW = double.NaN; SettingsService.Save();
            Require(System.IO.File.ReadAllText(path) == original);
            SettingsService.Current.WindowW = 900;
            using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) SettingsService.Save();
            Require(System.IO.File.ReadAllText(path) == original && !Directory.EnumerateFiles(SettingsService.DataDir, "*.tmp").Any());
            SettingsService.Save(); SettingsService.Load();
            Require(SettingsService.Current.Theme == "dark" && SettingsService.Current.WindowW == 900);
        });
        Check("历史写入失败不破坏原记录，解锁后可继续保存", f =>
        {
            HistoryService.Add("test", "first");
            var path = Path.Combine(SettingsService.DataDir, "history.json");
            using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) HistoryService.Add("test", "blocked");
            Require(HistoryService.LoadAll().Single().Title == "first");
            HistoryService.Add("test", "second");
            Require(HistoryService.LoadAll().Select(h => h.Title).SequenceEqual(new[] { "second", "first" }));
        });
        Check("磁盘分析规范化末尾分隔符并按整个父目录计算占比", f =>
        {
            f.File("cache/direct.bin"); f.File("cache/child/a.bin"); f.File("cache/child/b.bin");
            var analysis = new Analysis.SpaceAnalysisService().AnalyzeAsync(f.Cache + "\\", 0, CancellationToken.None, null).Result;
            Require(analysis.ScannedBytes == 12 && analysis.Root.Size == 12 && analysis.Root.FileCount == 3);
            Require(Math.Abs(analysis.Root.Children.Single().PercentOfParent - 200.0 / 3) < 0.001);
            Require(analysis.GetChildren(f.Cache.ToUpperInvariant()).Single().Size == 8);
        });
    }

    private static void Require(bool condition) { if (!condition) throw new InvalidOperationException("Audit regression failed"); }
    private sealed class ProbeRule(string root, bool fail = false, CancellationTokenSource? cancel = null, string pattern = "*.log") : RuleBase
    {
        public override string Id => "audit";
        public override string Name => Id;
        public override RuleGroup Group => RuleGroup.AppCache;
        public override RiskLevel Risk => RiskLevel.Low;
        public override Task<RuleResult> ScanAsync(ScanContext ctx)
        {
            var result = new RuleResult(); AddDirFiles(result, ctx, root, pattern, true);
            if (fail) throw new IOException("Simulated rule failure after enumeration");
            cancel?.Cancel(); ctx.Ct.ThrowIfCancellationRequested();
            return Task.FromResult(result);
        }
    }
    private sealed class Fixture : IDisposable
    {
        private readonly string _previous = SettingsService.DataDir;
        private readonly AppSettings _settings = SettingsService.Current;
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "CleanOptimizeAudit_" + Guid.NewGuid().ToString("N"));
        internal string Cache => Path.Combine(Root, "cache");
        internal Fixture() => SettingsService.InitializeSelfTest(Path.Combine(Root, "settings"));
        internal string File(string relative)
        {
            var path = Path.Combine(Root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path, "test"); return path;
        }
        public void Dispose() { SettingsService.InitializeSelfTest(_previous, _settings); FileUtil.DeleteDirectoryTree(Root); }
    }
}
