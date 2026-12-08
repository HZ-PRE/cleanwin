using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using CleanOptimize.Core.Models;
using CleanOptimize.Core.Rules;
using CleanOptimize.Core.Utils;

namespace CleanOptimize.App.Pages;

public partial class CleanSpacePage : Page, IParamPage
{
    private readonly MainWindow _main;
    private readonly ScannerService _scanner;
    private int _tab;
    internal int SelectedTab => _tab;
    private CancellationTokenSource? _scanCts;
    private bool _mutating;
    private Services.CleanupIssueReport? _issues;
    internal bool OperationActive => _scanCts != null || _mutating;

    /// <summary>tab -> 已扫描的行。</summary>
    private readonly Dictionary<int, List<ScanRowVM>> _tabRows = new();

    private static string[] TabNotes() => new[]
    {
        Services.Loc.T("clean.tabnote.0"),
        Services.Loc.T("clean.tabnote.1"),
        Services.Loc.T("clean.tabnote.2"),
        Services.Loc.T("clean.tabnote.3"),
        Services.Loc.T("clean.tabnote.4"),
    };

    public CleanSpacePage(MainWindow main, ScannerService? scanner = null)
    {
        InitializeComponent();
        _main = main;
        _scanner = scanner ?? new ScannerService();
    }

    public void OnNavigated(object? param)
    {
        if (param is int t) SetTab(t);
        else if (!_tabRows.ContainsKey(_tab)) SetTab(_tab);
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && int.TryParse((string)rb.Tag, out var t) && IsLoaded)
            SetTab(t);
    }

    private int _settingsRevision = -1;

    private async void SetTab(int tab) => await SelectTabAsync(tab);

    internal async Task SelectTabAsync(int tab)
    {
        if (tab < 0 || tab > 4) return;
        _scanCts?.Cancel();
        _tab = tab;
        // 设置在扫描后发生过变化(如新增自定义目录)→ 已缓存结果作废,重扫当前组
        if (_settingsRevision != CleanOptimize.Core.Store.SettingsService.Revision)
        {
            _tabRows.Clear();
        }
        _settingsRevision = CleanOptimize.Core.Store.SettingsService.Revision;
        PrivacyBanner.Visibility = tab == 3 ? Visibility.Visible : Visibility.Collapsed;
        RecycleCard.Visibility = tab == 4 ? Visibility.Visible : Visibility.Collapsed;
        RulesHost.Visibility = tab == 4 ? Visibility.Collapsed : Visibility.Visible;
        FooterBar.Visibility = tab == 4 ? Visibility.Collapsed : Visibility.Visible;
        TabNoteText.Text = TabNotes()[tab];

        if (tab == 4)
        {
            await RefreshRecycleAsync();
            return;
        }
        if (!_tabRows.ContainsKey(tab) && !_mutating)
        {
            await ScanGroupAsync(tab);
        }
        else
        {
            RenderRows(tab);
        }
    }

    private IEnumerable<IScanRule> RulesOfTab(int tab) => tab switch
    {
        0 => _scanner.Rules.Where(r => r.Group == RuleGroup.SystemJunk),
        1 => _scanner.Rules.Where(r => r.Group == RuleGroup.AppCache),
        2 => _scanner.Rules.Where(r => r.Group == RuleGroup.BrowserCache),
        3 => _scanner.Rules.Where(r => r.Group == RuleGroup.Privacy),
        _ => Enumerable.Empty<IScanRule>(),
    };

    internal async Task ScanGroupAsync(int tab)
    {
        _scanCts?.Cancel();
        var scanCts = new CancellationTokenSource();
        _scanCts = scanCts;
        var ct = scanCts.Token;
        GroupScanPanel.Visibility = Visibility.Visible;
        RulesHost.Visibility = Visibility.Collapsed;
        GroupScanBar.Value = 0;
        GroupScanText.Text = Services.Loc.T("common.scanning");
        GroupScanDetailText.Text = "";
        try
        {
            var rules = RulesOfTab(tab).ToList();
            var ctx = _scanner.BuildContext(ct);
            var lastBytes = -1L;
            var progress = new Progress<ScanProgress>(p =>
            {
                if (!ReferenceEquals(_scanCts, scanCts) || ct.IsCancellationRequested) return;
                GroupScanBar.Value = p.RuleTotal > 0 ? p.RuleIndex * 100.0 / p.RuleTotal : 0;
                GroupScanText.Text = string.Format(Services.Loc.T("clean.scan.detail"), p.RuleIndex, p.RuleTotal);
                GroupScanDetailText.Text = string.IsNullOrEmpty(p.Detail) ? "" : p.Detail;
                if (p.FoundBytes != lastBytes)
                {
                    lastBytes = p.FoundBytes;
                    GroupScanDetailText.Text = string.Format(Services.Loc.T("clean.scan.detail.f"),
                        string.IsNullOrEmpty(p.Detail) ? "" : p.Detail + " · ", CleanOptimize.Core.Utils.SizeText.OfBytes(p.FoundBytes));
                }
            });
            var results = await _scanner.ScanAsync(rules, ctx, progress);
            ct.ThrowIfCancellationRequested();
            var pairs = rules.Zip(results, (rule, res) => (rule, res))
                             .Where(p => p.res.Error == null && (p.res.TotalSize > 0 || p.res.Items.Count > 0))
                             .ToList();
            _tabRows[tab] = pairs.Select(p => new ScanRowVM(p.res, p.rule)).ToList();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _main.ShowToast(Services.Loc.T("toast.scanfailed") + ex.Message, ToastType.Warning);
        }
        finally
        {
            if (ReferenceEquals(_scanCts, scanCts))
            {
                _scanCts = null;
                GroupScanPanel.Visibility = Visibility.Collapsed;
                RulesHost.Visibility = _tab == 4 ? Visibility.Collapsed : Visibility.Visible;
                if (_tab == tab) RenderRows(tab);
            }
            scanCts.Dispose();
        }
    }

    /// <summary>全局 Esc:取消进行中的分组扫描。</summary>
    public void TryCancelCurrent() => _scanCts?.Cancel();

    private void BtnStopGroupScan_Click(object sender, RoutedEventArgs e) => _scanCts?.Cancel();

    private void RenderRows(int tab)
    {
        RuleList.Children.Clear();
        var rows = _tabRows.GetValueOrDefault(tab) ?? new();
        bool found = rows.Count > 0;
        foreach (var vm in rows)
        {
            var handle = RuleRowFactory.Create(vm, this, UpdateSelectionSummary);
            RuleList.Children.Add(handle.Row);
        }
        EmptyGroupText.Visibility = found ? Visibility.Collapsed : Visibility.Visible;
        EmptyGroupText.Text = _tabRows.ContainsKey(tab)
            ? Services.Loc.T("clean.empty.clean")
            : Services.Loc.T("clean.empty.group");
        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        var rows = _tabRows.GetValueOrDefault(_tab) ?? new();
        int count = rows.Count(r => r.Selected);
        long bytes = rows.Where(r => r.Selected).Sum(r => r.Res.TotalSize);
        SelCountText.Text = count.ToString();
        SelSizeText.Text = SizeText.OfBytes(bytes);
    }

    private async void BtnScanGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_mutating) return;
        await ScanGroupAsync(_tab);
    }

    private async void BtnCleanSel_Click(object sender, RoutedEventArgs e) => await CleanSelectedAsync();

    internal async Task CleanSelectedAsync(Func<string, bool>? confirm = null)
    {
        if (OperationActive || !_main.CanInteract) return;
        var rows = (_tabRows.GetValueOrDefault(_tab) ?? new()).Where(r => r.Selected).ToList();
        if (rows.Count == 0)
        {
            _main.ShowToast(Services.Loc.T("toast.noselect"), ToastType.Info);
            return;
        }
        string confirmMsg = string.Format(Services.Loc.T("dlg.clean.nrules"), rows.Count, SizeText.OfBytes(rows.Sum(r => r.Res.TotalSize)));
        if (_tab == 3) confirmMsg += "\n\n" + Services.Loc.T("clean.privacy.warn");
        confirmMsg += "\n" + Services.Loc.T("dlg.clean.quarantinehint");
        if (!(confirm?.Invoke(confirmMsg) ?? Services.DialogService.Confirm(_main, Services.Loc.T("dlg.clean.selected.title"), confirmMsg, Services.Loc.T("btn.clean.start"))))
            return;

        BtnCleanSel.IsEnabled = BtnScanGroup.IsEnabled = false;
        _mutating = true;
        try
        {
            var svc = new CleanService();
            var requests = rows.Select(r => new CleanRequestRule
            {
                Rule = r.Rule,
                Result = r.Res,
                Selected = r.Res.Items,
            }).ToList();
            var summary = await svc.CleanAsync(requests, CancellationToken.None, null);
            ApplyCleanOutcome(summary);
            _main.ShowToast(string.Format(Services.Loc.T("toast.cleandone"), SizeText.OfBytes(summary.FreedBytes)) +
                            (summary.QuarantineCount > 0 ? "\n" + string.Format(Services.Loc.T("ui.clean.quarantined"), SizeText.OfBytes(summary.QuarantinedBytes)) : "") +
                            (_issues is { Total: > 0 } ? "\n" + _issues.Summary : ""),
                            summary.FailCount > 0 || summary.SkipCount > 0 ? ToastType.Warning : ToastType.Success);
            if (_main.CanInteract) _issues?.Show(_main);
            // Rules in different tabs can share cache roots. Invalidate every old snapshot.
            _tabRows.Clear();
            if (_main.CanInteract && _tab != 4) await ScanGroupAsync(_tab);
        }
        catch (Exception ex)
        {
            _main.ShowToast(Services.Loc.T("toast.cleanfailed") + ex.Message, ToastType.Warning);
        }
        finally
        {
            BtnCleanSel.IsEnabled = BtnScanGroup.IsEnabled = true;
            _mutating = false;
        }
    }

    internal void ApplyCleanOutcome(CleanSummary summary)
    {
        _issues = new Services.CleanupIssueReport(summary);
        CleanupIssueText.Text = _issues.Total > 0 ? _issues.Summary : "";
        CleanupIssueText.Visibility = BtnCleanupIssues.Visibility = _issues.Total > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CleanupIssues_Click(object sender, RoutedEventArgs e) => _issues?.Show(_main);

    private async Task RefreshRecycleAsync()
    {
        RecycleInfoText.Text = Services.Loc.T("common.loading");
        var (size, count) = await Task.Run(() => Core.Utils.ShellUtil.QueryRecycleBin());
        RecycleInfoText.Text = count > 0
            ? string.Format(Services.Loc.T("recycle.info"), count, SizeText.OfBytes(size))
            : Services.Loc.T("recycle.empty");
        BtnEmptyBin.IsEnabled = count > 0;
    }

    private async void BtnEmptyBin_Click(object sender, RoutedEventArgs e)
    {
        if (OperationActive || !_main.CanInteract) return;
        var (size, count) = Core.Utils.ShellUtil.QueryRecycleBin();
        if (count == 0) return;
        if (!Services.DialogService.Confirm(_main, Services.Loc.T("recycle.confirm.title"),
            string.Format(Services.Loc.T("recycle.confirm.msg"), count, SizeText.OfBytes(size)), Services.Loc.T("btn.deleteperm"), Services.Loc.T("btn.cancel"), danger: true))
            return;
        BtnEmptyBin.IsEnabled = false;
        _mutating = true;
        try
        {
        var ok = await Task.Run(() => Core.Utils.ShellUtil.EmptyRecycleBin());
        if (ok) Core.Store.HistoryService.Add("Clean", string.Format(Services.Loc.T("clean.recyclebin.cleared"), count), "", size);
        _main.ShowToast(ok ? Services.Loc.T("toast.binemptied") : Services.Loc.T("toast.failed"), ok ? ToastType.Success : ToastType.Warning);
        await RefreshRecycleAsync();
        }
        finally { _mutating = false; }
    }

    private void BtnOpenBin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start("explorer.exe", "shell:RecycleBinFolder");
        }
        catch { }
    }
}
