using CleanOptimize.Core.Utils;

namespace CleanOptimize.Core.Rules;

/// <summary>Bounded directory-only expansion. Every wildcard segment is resolved before granting cleanup roots.</summary>
internal static class CachePaths
{
    internal static IEnumerable<string> Expand(string template, ScanContext context)
    {
        var path = Environment.ExpandEnvironmentVariables(template);
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root) || !PathUtil.IsLocalPath(root)) yield break;
        var parts = path[root.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 32 || parts.Any(p => p is "." or "..")) yield break;
        int visited = 0;
        foreach (var result in Walk(root, 0)) yield return result;

        IEnumerable<string> Walk(string current, int index)
        {
            context.Ct.ThrowIfCancellationRequested();
            if (++visited > 4096) throw new IOException(Store.CoreLocalizer.T("clean.scan.limit", "缓存目录数量过多，请缩小扫描范围。"));
            if (!Directory.Exists(current) || PathUtil.HasReparseAncestor(current) || context.IsExcluded(current)) yield break;
            if (index == parts.Length) { yield return PathUtil.Normalize(current); yield break; }
            var part = parts[index];
            if (!part.Contains('*') && !part.Contains('?'))
            {
                foreach (var result in Walk(Path.Combine(current, part), index + 1)) yield return result;
                yield break;
            }
            foreach (var child in Directories(current, part, context))
                foreach (var result in Walk(child, index + 1)) yield return result;
        }
    }

    internal static IEnumerable<string> Directories(string directory, string pattern, ScanContext context)
    {
        context.Ct.ThrowIfCancellationRequested();
        if (PathUtil.HasReparseAncestor(directory) || context.IsExcluded(directory)) yield break;
        IEnumerator<string> iterator;
        try { iterator = Directory.EnumerateDirectories(directory, pattern).GetEnumerator(); }
        catch { yield break; }
        using (iterator)
        {
            while (true)
            {
                context.Ct.ThrowIfCancellationRequested();
                bool more;
                try { more = iterator.MoveNext(); } catch { yield break; }
                if (!more) yield break;
                if (!PathUtil.HasReparseAncestor(iterator.Current) && !context.IsExcluded(iterator.Current)) yield return iterator.Current;
            }
        }
    }

    internal static IEnumerable<string> BrowserProfiles(string root, ScanContext context)
    {
        // Root is a profile in Opera and some portable Chromium layouts.
        foreach (var path in Expand(root, context)) yield return path;
        int count = 0;
        foreach (var child in Directories(root, "*", context))
        {
            if (++count > 4096) throw new IOException(Store.CoreLocalizer.T("clean.scan.limit", "缓存目录数量过多，请缩小扫描范围。"));
            var name = Path.GetFileName(child);
            if (name is "Default" or "Guest Profile" or "System Profile" ||
                (name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) && int.TryParse(name[8..], out var number) && number >= 0))
                yield return child;
        }
    }
}
