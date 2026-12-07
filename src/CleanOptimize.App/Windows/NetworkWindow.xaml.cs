using System.IO;
using System.Windows;
using System.Windows.Controls;
using CleanOptimize.App.Services;
using CleanOptimize.Core.Networking;
using CleanOptimize.Core.Store;

namespace CleanOptimize.App.Windows;

public partial class NetworkWindow : Window
{
    private readonly DnsOptimizer _optimizer;
    private readonly Func<string, bool> _confirm;
    private CancellationTokenSource? _measurement;
    private DnsMeasurement? _recommendation;
    private DnsAdapter? _measuredAdapter;
    private DateTimeOffset _measuredAt;
    private bool _closed, _applying;
    public bool OperationActive { get; private set; }

    internal NetworkWindow(MainWindow main, DnsOptimizer? optimizer = null, Func<string, bool>? confirm = null)
    {
        InitializeComponent();
        _optimizer = optimizer ?? new DnsOptimizer(new WindowsDnsPlatform(), Path.Combine(SettingsService.DataDir, "DnsBackup"));
        _confirm = confirm ?? (text => DialogService.Confirm(this, Loc.T("net.title"), text, Loc.T("btn.ok")));
        if (main.IsLoaded) Owner = main;
        RegionBox.SelectedIndex = DnsOptimizer.MainlandHint ? 0 : 1;
        Loaded += async (_, _) => await RefreshAsync();
        Closing += (_, e) => { if (_applying) { e.Cancel = true; return; } _measurement?.Cancel(); };
        Closed += (_, _) => { _closed = true; _measurement?.Cancel(); };
    }

    private void Status(string key) => StatusText.Text = Loc.T(key);
    private void ResetResults()
    {
        _recommendation = null; _measuredAdapter = null; ResultsList.ItemsSource = null;
        ApplyButton.IsEnabled = false;
    }
    private void Selection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_optimizer == null || StatusText == null) return;
        ResetResults();
        ShowCurrent();
        Status("net.ready");
    }

    private void ShowCurrent()
    {
        var adapter = AdapterBox.SelectedItem as DnsAdapter;
        CurrentText.Text = adapter == null ? Loc.T("net.noadapter") : string.Format(Loc.T("net.current"),
            adapter.Configuration.Automatic ? Loc.T("net.automatic") : Loc.T("net.manual"), string.Join(", ", adapter.EffectiveServers));
        TestButton.IsEnabled = !OperationActive && adapter != null;
        RestoreButton.IsEnabled = !OperationActive && adapter != null && _optimizer.HasBackup(adapter.Id);
    }
    private void SetBusy(bool busy)
    {
        OperationActive = busy;
        AdapterBox.IsEnabled = RegionBox.IsEnabled = RefreshButton.IsEnabled = !busy;
        BusyProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BusyProgress.IsIndeterminate = busy;
        TestButton.IsEnabled = RestoreButton.IsEnabled = ApplyButton.IsEnabled = false;
        if (!busy) ShowCurrent();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    internal async Task RefreshAsync()
    {
        if (_closed || OperationActive) return;
        SetBusy(true); ResetResults();
        var selected = (AdapterBox.SelectedItem as DnsAdapter)?.Id;
        try
        {
            var adapters = await Task.Run(_optimizer.GetAdapters);
            if (_closed) return;
            AdapterBox.ItemsSource = adapters;
            AdapterBox.SelectedItem = adapters.FirstOrDefault(x => x.Id == selected) ?? adapters.FirstOrDefault();
            Status(adapters.Length == 0 ? "net.noadapter" : "net.ready");
        }
        catch { if (!_closed) Status("net.error.adapter"); }
        finally { if (!_closed) SetBusy(false); }
    }

    private async void Test_Click(object sender, RoutedEventArgs e) => await MeasureAsync();
    internal async Task MeasureAsync()
    {
        if (_closed || OperationActive || AdapterBox.SelectedItem is not DnsAdapter adapter) return;
        SetBusy(true); ResetResults(); Status("net.testing");
        using var ct = new CancellationTokenSource();
        _measurement = ct;
        bool mainland = RegionBox.SelectedIndex == 0;
        try
        {
            var results = await Task.Run(() => _optimizer.MeasureAsync(adapter, mainland, ct.Token));
            if (_closed) return;
            ResultsList.ItemsSource = results.Select(r => new
            {
                Title = $"{(r.Provider.Name == "current" ? Loc.T("net.current.name") : r.Provider.Name)} · " +
                    (r.Reliable ? $"{r.Milliseconds:F0} ms" : Loc.T("net.unreliable")),
                Detail = string.Join(" / ", r.Provider.Servers) + " · " + string.Format(Loc.T("net.samples"), r.Successes, r.Total)
            }).ToArray();
            _recommendation = DnsOptimizer.Recommend(results);
            _measuredAdapter = adapter; _measuredAt = DateTimeOffset.UtcNow;
            if (_recommendation == null) Status("net.none");
            else if (_recommendation.Provider.Name == "current") Status("net.keep");
            else StatusText.Text = string.Format(Loc.T("net.recommend"), _recommendation.Provider.Name);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_closed) Status(ex.Message == "net.error.changed" ? "net.error.changed" : "net.error.adapter"); }
        finally
        {
            _measurement = null;
            if (!_closed)
            {
                SetBusy(false);
                ApplyButton.IsEnabled = _recommendation is { Reliable: true } && _recommendation.Provider.Name != "current";
            }
        }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e) => await ApplyAsync(false);
    private async void Restore_Click(object sender, RoutedEventArgs e) => await ApplyAsync(true);
    internal async Task ApplyAsync(bool restore)
    {
        if (_closed || OperationActive || AdapterBox.SelectedItem is not DnsAdapter adapter) return;
        if (!restore && (_recommendation is not { Reliable: true } || _recommendation.Provider.Name == "current" ||
            _measuredAdapter != adapter || DateTimeOffset.UtcNow - _measuredAt > TimeSpan.FromMinutes(2)))
        { ResetResults(); Status("net.error.changed"); return; }
        var target = restore ? adapter.Configuration : new DnsConfiguration(false, _recommendation!.Provider.Servers);
        var text = restore ? string.Format(Loc.T("net.restore.confirm"), adapter.Name) :
            string.Format(Loc.T("net.confirm"), adapter.Name, string.Join(" / ", target.Servers));
        if (restore)
        {
            try
            {
                var backup = _optimizer.ReadBackup(adapter.Id);
                text += "\n\n" + (backup.Automatic ? Loc.T("net.automatic") : Loc.T("net.manual") + " · " + string.Join(" / ", backup.Servers));
            }
            catch { Status("net.error.backup"); return; }
        }
        if (!_confirm(text)) return;
        _applying = true; SetBusy(true); Status("net.applying");
        DnsChangeResult result;
        try { result = await _optimizer.ApplyAsync(adapter, target, restore); }
        catch { result = new(false, "net.error.elevation"); }
        finally { _applying = false; if (!_closed) SetBusy(false); }
        if (_closed) return;
        await RefreshAsync();
        Status(result.Ok ? restore ? "net.restored" : "net.applied" : ErrorKey(result.Error));
    }

    private static string ErrorKey(string error) => error switch
    {
        "net.error.changed" or "net.error.backup" or "net.error.write" or "net.error.rollback" or "net.error.busy" => error,
        _ => "net.error.elevation"
    };
}
