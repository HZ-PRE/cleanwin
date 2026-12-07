using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CleanOptimize.App.Windows;
using CleanOptimize.Core.Networking;

namespace CleanOptimize.App.Services;

internal static class NetworkWindowTests
{
    internal static void Verify()
    {
        string language = Loc.Current;
        var root = Path.Combine(Path.GetTempPath(), "CleanOptimizeDnsUi_" + Guid.NewGuid().ToString("N"));
        var main = new MainWindow();
        try
        {
            foreach (var theme in new[] { "light", "dark" })
            foreach (var (code, _) in Loc.Supported)
            {
                ThemeManager.Apply(theme); Loc.SetLanguage(code);
                var platform = new Fixture(); int probes = 0, confirmations = 0; bool approve = false;
                var service = new DnsOptimizer(platform, root, (_, server, _, _) =>
                { probes++; return Task.FromResult<double?>(server.StartsWith("223.", StringComparison.Ordinal) ? 10 : 50); });
                var window = new NetworkWindow(main, service, _ => { confirmations++; return approve; });
                try
                {
                    AppSelfTest.RunUiTask(window.RefreshAsync());
                    var test = (Button)window.FindName("TestButton");
                    var apply = (Button)window.FindName("ApplyButton");
                    var restore = (Button)window.FindName("RestoreButton");
                    Require(probes == 0 && platform.Writes == 0 && !apply.IsEnabled && test.IsEnabled, "Opening starts work");
                    AppSelfTest.RunUiTask(window.MeasureAsync());
                    Require(probes > 0 && apply.IsEnabled && platform.Writes == 0, "Testing changes settings or no recommendation");
                    var content = (FrameworkElement)window.Content;
                    foreach (int width in new[] { 440, 556 })
                    {
                        content.Measure(new System.Windows.Size(width, 536)); content.Arrange(new Rect(0, 0, width, 536)); content.UpdateLayout();
                        foreach (var button in new[] { test, apply, restore })
                        {
                            var position = button.TranslatePoint(new System.Windows.Point(), content);
                            Require(position.X >= -1 && position.X + button.ActualWidth <= width + 1 && position.Y + button.ActualHeight <= 537,
                                "Network action clipped: " + code);
                        }
                    }
                    Capture(content, "network-" + theme, code);
                    AppSelfTest.RunUiTask(window.ApplyAsync(false));
                    Require(confirmations == 1 && platform.Writes == 0, "Cancel modifies DNS");
                    approve = true;
                    AppSelfTest.RunUiTask(window.ApplyAsync(false));
                    Require(platform.Writes == 1 && restore.IsEnabled && !apply.IsEnabled && !window.OperationActive, "Apply lifecycle incorrect");
                    AppSelfTest.RunUiTask(window.ApplyAsync(true));
                    Require(platform.Writes == 2 && platform.Adapter.Configuration.Automatic && !restore.IsEnabled, "Restore lifecycle incorrect");
                    AppSelfTest.RunUiTask(window.MeasureAsync());
                    ((ComboBox)window.FindName("RegionBox")).SelectedIndex = 1 - ((ComboBox)window.FindName("RegionBox")).SelectedIndex;
                    Require(!apply.IsEnabled, "Region switch keeps stale results");
                }
                finally { window.Close(); }
            }
            var cancelPlatform = new Fixture();
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool observedCancellation = false;
            var cancelledService = new DnsOptimizer(cancelPlatform, root, async (_, _, _, ct) =>
            {
                waiting.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, ct); return 1; }
                catch (OperationCanceledException) { observedCancellation = true; throw; }
            });
            var closing = new NetworkWindow(main, cancelledService, _ => true);
            AppSelfTest.RunUiTask(closing.RefreshAsync());
            var running = closing.MeasureAsync(); AppSelfTest.RunUiTask(waiting.Task);
            closing.Close(); AppSelfTest.RunUiTask(running);
            Require(observedCancellation && cancelPlatform.Writes == 0, "Closing does not cancel DNS probes");
        }
        finally
        {
            main.ForceClose(); Loc.SetLanguage(language); ThemeManager.ApplyFromSettings();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Capture(FrameworkElement content, string name, string language)
    {
        var directory = Environment.GetEnvironmentVariable("CM_UI_SNAPSHOT_DIR");
        if (language != "zh-CN" || string.IsNullOrEmpty(directory)) return;
        Directory.CreateDirectory(directory);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen()) context.DrawRectangle((Brush)System.Windows.Application.Current.FindResource("CardBgBrush"), null, new Rect(0, 0, 556, 536));
        var bitmap = new RenderTargetBitmap(556, 536, 96, 96, PixelFormats.Pbgra32); bitmap.Render(drawing); bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, name + ".png")); encoder.Save(stream);
    }
    private sealed class Fixture : IDnsPlatform
    {
        internal DnsAdapter Adapter = new(Guid.NewGuid().ToString("D"), "Wi-Fi · Network adapter", 2, "192.168.1.10", "192.168.1.1", new(true, []), ["192.168.1.1"]);
        internal int Writes;
        public DnsAdapter[] GetAdapters() => [Adapter];
        public Task<DnsChangeResult> ChangeAsync(DnsChangeRequest request)
        { Writes++; Adapter = Adapter with { Configuration = request.Target }; return Task.FromResult(new DnsChangeResult(true)); }
    }
}
