using System.Diagnostics;
using System.IO;
using CleanOptimize.Core.Models;
using CleanOptimize.Core.Security;
using CleanOptimize.Core.Store;
using CleanOptimize.Core.Utils;

namespace CleanOptimize.Core.Rules;

public sealed class ScanContext
{
    // Directory coverage avoids a per-file HashSet. One context belongs to one sequential scan.
    private readonly Dictionary<string, List<(string Pattern, bool Recursive, long MinimumSize, double Age, DateTime Cutoff)>> _coverage = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _coverageChanges = new();
    internal int CoverageCheckpoint => _coverageChanges.Count;
    internal void ResetCoverage() { _coverage.Clear(); _coverageChanges.Clear(); }
    internal void RollbackCoverage(int checkpoint)
    {
        for (int i = _coverageChanges.Count - 1; i >= checkpoint; i--)
        {
            var root = _coverageChanges[i];
            var entries = _coverage[root];
            entries.RemoveAt(entries.Count - 1);
            if (entries.Count == 0) _coverage.Remove(root);
        }
        _coverageChanges.RemoveRange(checkpoint, _coverageChanges.Count - checkpoint);
    }
    internal bool MayOverlap(string path)
    {
        foreach (var root in _coverage.Keys) if (PathUtil.IsUnder(path, root) || PathUtil.IsUnder(root, path)) return true;
        return false;
    }
    internal bool Covered(string path, string pattern, bool recursive, long minimumSize, double age)
    {
        var current = PathUtil.Normalize(path);
        for (int depth = 0; current != null && depth <= 12; depth++, current = Path.GetDirectoryName(current))
        {
            if (_coverage.TryGetValue(current, out var entries))
                foreach (var c in entries)
                    if (c.Pattern == pattern && c.MinimumSize <= minimumSize && c.Age <= age &&
                        (depth == 0 ? c.Recursive || !recursive : c.Recursive && !recursive)) return true;
            if (recursive) break;
        }
        return false;
    }
    internal bool CoveredFile(string path, long size, DateTime modified)
    {
        var name = Path.GetFileName(path);
        var current = PathUtil.Normalize(Path.GetDirectoryName(path)!);
        for (int depth = 0; current != null && depth <= 12; depth++, current = Path.GetDirectoryName(current))
            if (_coverage.TryGetValue(current, out var entries))
                foreach (var c in entries)
                    if ((depth == 0 || c.Recursive) && size >= c.MinimumSize && modified <= c.Cutoff &&
                        System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(c.Pattern, name, ignoreCase: true)) return true;
        return false;
    }
    internal void Cover(string path, string pattern, bool recursive, long minimumSize, double age, DateTime cutoff)
    {
        var root = PathUtil.Normalize(path);
        if (!_coverage.TryGetValue(root, out var entries))
        {
            if (_coverage.Count >= 4096) throw new IOException(CoreLocalizer.T("clean.scan.limit", "缓存目录数量过多，请缩小扫描范围。"));
            _coverage[root] = entries = new();
        }
        entries.Add((pattern, recursive, minimumSize, age, cutoff));
        _coverageChanges.Add(root);
    }
    internal bool IsExcluded(string path)
    {
        foreach (var p in Whitelist) if (!string.IsNullOrWhiteSpace(p) && PathUtil.IsUnder(path, p)) return true;
        foreach (var p in ExcludedPaths) if (!string.IsNullOrWhiteSpace(p) && PathUtil.IsUnder(path, p)) return true;
        return false;
    }
    public CancellationToken Ct { get; init; }
    /// <summary>扫描明细回调（当前扫描路径）。</summary>
    public Action<string>? Detail { get; init; }
    public int SkipRecentMinutes { get; init; } = 10;
    public HashSet<string> Whitelist { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ExcludedPaths { get; init; } = new();
}

public sealed class CleanContext
{
    public IReadOnlyList<string> ExcludedPaths { get; init; } = Array.Empty<string>();
    public required RuleResult Result { get; init; }
    public required IReadOnlyList<CleanItem> Selected { get; init; }
    public required bool UseQuarantine { get; init; }
    public required CancellationToken Ct { get; init; }
    public required Action<CleanItem, CleanItemStatus, string> Report { get; init; }
    public required ISet<string> Whitelist { get; init; }
    public List<string> AllowedRoots { get; } = new();
}

public interface IScanRule
{
    string Id { get; }
    string Name { get; }
    RuleGroup Group { get; }
    RiskLevel Risk { get; }
    bool DefaultSelected { get; }
    bool CanRestore { get; }
    /// <summary>为什么可以清理（展示给用户）。</summary>
    string Reason { get; }
    /// <summary>清理后的影响（展示给用户）。</summary>
    string Impact { get; }
    /// <summary>允许清理的根目录（SafetyGuard 白名单约束）。</summary>
    IEnumerable<string> AllowedRoots();
    Task<RuleResult> ScanAsync(ScanContext ctx);
    Task CleanAsync(CleanContext ctx);
}

public abstract class RuleBase : IScanRule
{
    protected virtual string[] ProcessesToProtect => [];
    protected virtual string? CleanBlockReason() => ProcessesToProtect.Length > 0 && ProcRunning(ProcessesToProtect)
        ? CoreLocalizer.T("clean.app.running", "相关软件仍在运行，请完全退出后重新扫描清理。") : null;
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract RuleGroup Group { get; }
    public abstract RiskLevel Risk { get; }
    public virtual bool DefaultSelected => Risk <= RiskLevel.Low;
    public virtual bool CanRestore => Risk <= RiskLevel.Confirm;
    public virtual string Reason => "";
    public virtual string Impact => "";
    public virtual IEnumerable<string> AllowedRoots() { yield break; }

    public abstract Task<RuleResult> ScanAsync(ScanContext ctx);

    public virtual async Task CleanAsync(CleanContext ctx)
    {
        await Task.Run(() =>
        {
            var blocked = CleanBlockReason();
            if (blocked != null)
            {
                foreach (var item in ctx.Selected) { ctx.Ct.ThrowIfCancellationRequested(); ctx.Report(item, CleanItemStatus.SkippedBusy, blocked); }
                return;
            }
            // Cache scans can contain many small files. Keep a bounded batch and amortize journal rewrites.
            const int batchSize = 512;
            var batch = new List<CleanItem>(ctx.UseQuarantine ? batchSize : 0);
            var guardClock = Stopwatch.StartNew();
            string? Validate(CleanItem item)
            {
                if (guardClock.ElapsedMilliseconds >= 1000) { blocked = CleanBlockReason(); guardClock.Restart(); }
                if (blocked != null) return blocked;
                var denied = SafetyGuard.ValidateForClean(item.Path, ctx.AllowedRoots, ctx.Whitelist);
                if (denied != null) return denied;
                if (ctx.ExcludedPaths.Any(p => !string.IsNullOrWhiteSpace(p) && (PathUtil.IsUnder(item.Path, p) || item.IsDirectory && PathUtil.IsUnder(p, item.Path))))
                    return CoreLocalizer.T("clean.reason.protected", "已跳过受保护的文件。");
                if (ctx.Result.VerifyFileSnapshot && !item.IsDirectory)
                {
                    try
                    {
                        var current = new FileInfo(item.Path);
                        if (!current.Exists || current.Length != item.Size || current.LastWriteTime != item.ModifiedTime)
                            return CoreLocalizer.T("clean.cache.changed", "文件在扫描后发生变化，已跳过，请重新扫描。");
                    }
                    catch (Exception ex) { return CleanFailure.Describe(ex); }
                }
                return null;
            }
            void FlushQuarantine()
            {
                if (batch.Count == 0) return;
                QuarantineService.Instance.MoveBatchIntoQuarantine(batch, Id, ctx.Ct,
                    Validate,
                    (item, moved, error) => ctx.Report(item, moved ? CleanItemStatus.Quarantined : CleanItemStatus.Failed, error ?? ""));
                batch.Clear();
            }
            foreach (var item in ctx.Selected)
            {
                ctx.Ct.ThrowIfCancellationRequested();
                var deny = Validate(item);
                if (deny != null)
                {
                    ctx.Report(item, CleanItemStatus.SkippedWhitelist, deny);
                }
                else if (ctx.UseQuarantine)
                {
                    batch.Add(item);
                    if (batch.Count == batchSize) FlushQuarantine();
                }
                else if (item.IsDirectory)
                {
                    string? firstFailure = null;
                    var (ok, fail, bytes) = FileUtil.DeleteDirectoryTree(item.Path, (path, reason) => firstFailure ??= path + "\n" + reason);
                    item.Size = bytes;
                    item.DeletedBytes = bytes;
                    ctx.Report(item, fail == 0 ? CleanItemStatus.Success : CleanItemStatus.Failed,
                        fail > 0 ? string.Format(Store.CoreLocalizer.T("clean.skip.subitems", "{0} 个子项被跳过"), fail) + "\n" + firstFailure : "");
                }
                else
                {
                    // Refresh the logical length: a cache file may have changed since scanning.
                    try { item.Size = new FileInfo(item.Path).Length; }
                    catch (Exception ex)
                    {
                        ctx.Report(item, ex is FileNotFoundException or DirectoryNotFoundException ? CleanItemStatus.NotFound : CleanItemStatus.Failed, CleanFailure.Describe(ex));
                        continue;
                    }
                    var (ok, kind, reason) = FileUtil.DeleteFileEx(item.Path);
                    ctx.Report(item, ok ? CleanItemStatus.Success
                        : kind == FileUtil.DeleteFailReason.Locked ? CleanItemStatus.SkippedLocked
                        : CleanItemStatus.Failed, reason);
                }
            }
            FlushQuarantine();
        }, ctx.Ct);
    }

    // ————— 扫描辅助 —————

    protected static void AddDirFiles(RuleResult res, ScanContext ctx, string dir, string pattern, bool recursive, long minSize = 0, double minimumAgeDays = 0)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        if (!PathUtil.IsLocalPath(dir) || !Directory.Exists(dir) || PathUtil.HasReparseAncestor(dir) ||
            ctx.IsExcluded(dir)) return;
        double age = Math.Max(minimumAgeDays * 1440, ctx.SkipRecentMinutes);
        bool overlap = ctx.MayOverlap(dir);
        if (overlap && ctx.Covered(dir, pattern, recursive, minSize, age)) return;
        ctx.Detail?.Invoke(dir);
        var files = recursive ? SafeWalk(dir, ctx, skipDirectory: overlap ? p => ctx.Covered(p, pattern, true, minSize, age) : null) : SafeFiles(dir, pattern, ctx);
        var cutoff = DateTime.Now.AddMinutes(-age);
        foreach (var f in files)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            try
            {
                if (ctx.IsExcluded(f) || overlap && ctx.Covered(Path.GetDirectoryName(f)!, pattern, false, minSize, age)) continue;
                if (pattern != "*")
                {
                    var name = System.IO.Path.GetFileName(f);
                    if (!LikeMatch(name, pattern)) continue;
                }
                var fi = new FileInfo(f);
                // FileInfo caches attributes, length and timestamp from one metadata lookup.
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (minSize > 0 && fi.Length < minSize) continue;
                if (age > 0 && fi.LastWriteTime > cutoff) continue;
                if (overlap && ctx.CoveredFile(f, fi.Length, fi.LastWriteTime)) continue;
                res.Items.Add(f, fi.Length, fi.LastWriteTime);
                res.FileCount++;
                res.TotalSize += fi.Length;
            }
            catch { }
        }
        ctx.Cover(dir, pattern, recursive, minSize, age, age > 0 ? cutoff : DateTime.MaxValue);
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern, ScanContext ctx)
    {
        return SafeEntries(dir, pattern, directories: false, ctx);
    }

    private static IEnumerable<string> SafeEntries(string dir, string pattern, bool directories, ScanContext ctx)
    {
        IEnumerator<string> iterator;
        try { iterator = (directories ? Directory.EnumerateDirectories(dir) : Directory.EnumerateFiles(dir, pattern)).GetEnumerator(); }
        catch { yield break; }
        using (iterator)
        {
            while (true)
            {
                ctx.Ct.ThrowIfCancellationRequested();
                bool next;
                try { next = iterator.MoveNext(); }
                catch { yield break; }
                if (!next) yield break;
                yield return iterator.Current;
            }
        }
    }

    /// <summary>安全递归遍历：不进入 Reparse Point、排除目录、深度限制。</summary>
    protected static IEnumerable<string> SafeWalk(string root, ScanContext ctx, int maxDepth = 12, Func<string, bool>? skipDirectory = null)
    {
        return Walk(root, 0);
        IEnumerable<string> Walk(string dir, int depth)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            if (PathUtil.IsReparsePoint(dir) || ctx.IsExcluded(dir) || skipDirectory?.Invoke(dir) == true) yield break;
            ctx.Detail?.Invoke(dir);
            foreach (var f in SafeFiles(dir, "*", ctx)) yield return f;
            if (depth >= Math.Clamp(maxDepth, 0, 64)) yield break;
            foreach (var d in SafeEntries(dir, "*", directories: true, ctx))
                foreach (var file in Walk(d, depth + 1)) yield return file;
        }
    }

    protected static bool LikeMatch(string text, string pattern)
        => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, text, ignoreCase: true);

    protected static string Exp(params string[] parts)
    {
        var p = System.IO.Path.Combine(parts);
        return Environment.ExpandEnvironmentVariables(p);
    }

    protected static bool ProcRunning(params string[] names) => ProcessUtil.AnyRunning(names);
}

public static class ProcessUtil
{
    public static bool AnyRunning(params string[] names)
        => AnyRunning(out _, names);

    public static bool AnyRunning(out List<string> found, params string[] names)
    {
        found = new List<string>();
        try
        {
            var set = names.Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                using var process = p;
                try
                {
                    if (set.Contains(p.ProcessName) && !found.Contains(p.ProcessName + ".exe"))
                        found.Add(p.ProcessName + ".exe");
                }
                catch { }
            }
        }
        catch { }
        return found.Count > 0;
    }
}
