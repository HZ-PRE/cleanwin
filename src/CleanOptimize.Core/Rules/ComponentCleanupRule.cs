using System.Diagnostics;
using CleanOptimize.Core.Models;
using CleanOptimize.Core.Store;

namespace CleanOptimize.Core.Rules;

/// <summary>Windows owns component-store servicing. Never enumerate WinSxS as deletable files.</summary>
public sealed class ComponentCleanupRule : RuleBase
{
    public override string Id => "component_cleanup";
    public override string Name => "Windows 旧组件维护";
    public override RuleGroup Group => RuleGroup.SystemJunk;
    public override RiskLevel Risk => RiskLevel.Confirm;
    public override bool DefaultSelected => false;
    public override bool CanRestore => false;
    public override string Reason => "由 Windows 官方维护工具清理已被替代的系统组件，空间由系统决定";
    public override string Impact => "需管理员授权，可能耗时数分钟或要求重启；开始后请等待完成，无法通过隔离区撤销";
    private readonly Func<Task<bool>> _run;
    public ComponentCleanupRule() : this(() => ElevatedService.RunTaskAsync("component-cleanup", "{}")) { }
    internal ComponentCleanupRule(Func<Task<bool>> run) => _run = run;

    public override Task<RuleResult> ScanAsync(ScanContext ctx)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        var result = new RuleResult { RuleId = Id, Name = Name, Group = Group, Risk = Risk, DefaultSelected = false,
            Reason = Reason, Impact = Impact, CanRestore = false, FileCount = 1 };
        result.Items.Add(new CleanItem { Path = "opt://windows-components", Note = CoreLocalizer.T("clean.component.note", "系统维护操作，不预估或虚报释放空间。") });
        return Task.FromResult(result);
    }

    public override async Task CleanAsync(CleanContext ctx)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        if (ctx.Selected.Count == 0) return;
        bool ok = await _run().ConfigureAwait(false);
        foreach (var item in ctx.Selected) ctx.Report(item, ok ? CleanItemStatus.Success : CleanItemStatus.Failed,
            ok ? "" : CoreLocalizer.T("clean.component.failed", "系统维护未完成。可能取消了管理员授权、Windows 正在更新或需要重启；请完成更新后重试。"));
    }

    internal static ProcessStartInfo Command()
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "dism.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "/Online", "/Cleanup-Image", "/StartComponentCleanup", "/NoRestart" }) start.ArgumentList.Add(arg);
        return start;
    }

    internal static bool ExecuteElevated()
    {
        using var process = Process.Start(Command()) ?? throw new IOException();
        // Drain to a null stream rather than retaining lengthy DISM output in memory.
        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        if (!process.WaitForExit(30 * 60 * 1000)) { process.Kill(entireProcessTree: true); return false; }
        Task.WhenAll(output, error).GetAwaiter().GetResult();
        return process.ExitCode is 0 or 3010;
    }
}
