using System.Diagnostics;
using CleanOptimize.Core.Store;

namespace CleanOptimize.App.Services;

/// <summary>命令面板 / 工具箱共用的快捷动作。</summary>
public static class QuickActions
{
    public static async void FlushDns(MainWindow main)
    {
        try
        {
            var psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "ipconfig"), "/flushdns")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi) ?? throw new InvalidOperationException(Loc.T("dns.err.flush"));
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { p.Kill(entireProcessTree: true); } catch { } throw new InvalidOperationException(Loc.T("dns.err.flush")); }
            await Task.WhenAll(output, error);
            if (p.ExitCode != 0) throw new InvalidOperationException(Loc.T("dns.err.flush"));
            if (main.IsClosed) return;
            main.ShowToast(Loc.T("tool.win.dns.ok"), ToastType.Success);
        }
        catch (Exception ex)
        {
            if (!main.IsClosed) main.ShowToast(Loc.T("tool.win.dns.fail") + ex.Message, ToastType.Warning);
        }
    }

    public static void CheckUpdate(MainWindow main)
    {
        _ = main.CheckForUpdatesAsync(forceRefresh: true);
    }

    /// <summary>浅色 ↔ 深色互切(system 视为浅色)。</summary>
    public static void ToggleTheme(MainWindow main)
    {
        var s = SettingsService.Current;
        s.Theme = s.Theme == "dark" ? "light" : "dark";
        SettingsService.Save();
        ThemeManager.ApplyFromSettings();
        main.ShowToast(Loc.T("toast.themeapplied"), ToastType.Info);
    }
}
