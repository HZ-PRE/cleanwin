using CleanOptimize.Core.Networking;

namespace CleanOptimize.Core.SelfTest;

internal static class DnsChecks
{
    internal static void Run(Action<string, bool, string> report)
    {
        void Check(string name, bool ok) => report(name, ok, "");
        var root = Path.Combine(Path.GetTempPath(), "CleanOptimizeDnsTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            Check("DNS 配置拒绝命令注入、非规范地址、重复项及空静态配置",
                !new DnsConfiguration(false, ["1.1.1.1 & whoami"]).IsValid && !DnsOptimizer.IsIpv4("0x01010101") &&
                !new DnsConfiguration(false, ["1.1.1.1", "1.1.1.1"]).IsValid && !new DnsConfiguration(false, []).IsValid &&
                !new DnsConfiguration(true, ["1.1.1.1"]).IsValid && !DnsOptimizer.IsIpv4("::1"));
            Check("地区仅改变顺序，不会漏掉其他地区候选", DnsOptimizer.Providers(true).Select(p => p.Name).Order().SequenceEqual(
                DnsOptimizer.Providers(false).Select(p => p.Name).Order()) && DnsOptimizer.Providers(true)[0].Name == "AliDNS");
            var query = DnsProbe.Query(DnsProbe.Domains[0], 1122);
            byte[] Answer() => query.Concat(new byte[] { 0xc0, 0x0c, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 8, 8, 8, 8 }).ToArray();
            var answer = Answer(); answer[2] = 0x81; answer[3] = 0x80; answer[7] = 1;
            Check("DNS 校验接受标准压缩 A 应答", DnsProbe.ValidResponse(query, answer));
            var wrongId = (byte[])answer.Clone(); wrongId[0] ^= 1;
            var wrongDomain = (byte[])answer.Clone(); wrongDomain[14] ^= 1;
            var truncated = (byte[])answer.Clone(); truncated[2] |= 2;
            var failure = (byte[])answer.Clone(); failure[3] |= 3;
            var loop = (byte[])answer.Clone(); loop[query.Length + 1] = (byte)query.Length;
            Check("DNS 拒绝伪造事务、错域名、截断、错误响应及循环指针", !DnsProbe.ValidResponse(query, wrongId) &&
                !DnsProbe.ValidResponse(query, wrongDomain) && !DnsProbe.ValidResponse(query, truncated) &&
                !DnsProbe.ValidResponse(query, failure) && !DnsProbe.ValidResponse(query, loop) && !DnsProbe.ValidResponse(query, answer[..^1]));
            var random = new Random(73); bool safe = true;
            try { for (int i = 0; i < 2000; i++) { var data = new byte[random.Next(0, 160)]; random.NextBytes(data); DnsProbe.ValidResponse(query, data); } }
            catch { safe = false; }
            Check("DNS 畸形报文解析有界且不抛出异常", safe);
            bool fixedOnly = false;
            try { DnsProbe.Query("private-user-name.invalid", 1); } catch (ArgumentException) { fixedOnly = true; }
            Check("DNS 拒绝发送非固定域名", fixedOnly);

            var platform = new Fixture();
            int active = 0, peak = 0, calls = 0;
            async Task<double?> Probe(DnsAdapter a, string server, string domain, CancellationToken ct)
            {
                int running = Interlocked.Increment(ref active);
                int previous; do { previous = peak; } while (running > previous && Interlocked.CompareExchange(ref peak, running, previous) != previous);
                Interlocked.Increment(ref calls);
                try { await Task.Delay(2, ct); return server == "1.0.0.1" ? null : server == "1.1.1.1" ? 1 : 25; }
                finally { Interlocked.Decrement(ref active); }
            }
            var service = new DnsOptimizer(platform, root, Probe);
            var results = service.MeasureAsync(platform.Adapter, true, CancellationToken.None).GetAwaiter().GetResult();
            Check("DNS 测试限制四并发、去重端点且不写系统", peak <= 4 && calls == 30 && platform.Writes == 0 && !Directory.Exists(root));
            Check("备用 DNS 失败时不能推荐该组合", !results.Single(x => x.Provider.Name == "Cloudflare").Reliable &&
                DnsOptimizer.Recommend(results)?.Provider.Name != "Cloudflare");
            Check("当前 DNS 最佳时建议保留", DnsOptimizer.Recommend(results)?.Provider.Name == "current");
            var none = new DnsOptimizer(platform, root, (_, _, _, _) => Task.FromResult<double?>(null));
            Check("无可用候选时不推荐更改", DnsOptimizer.Recommend(none.MeasureAsync(platform.Adapter, false, CancellationToken.None).GetAwaiter().GetResult()) == null);
            using var cancel = new CancellationTokenSource(); cancel.Cancel(); bool cancelled = false;
            try { service.MeasureAsync(platform.Adapter, true, cancel.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { cancelled = true; }
            Check("DNS 测速响应取消且不修改配置", cancelled && platform.Writes == 0);

            var original = platform.Adapter;
            var target = new DnsConfiguration(false, ["1.1.1.1", "1.0.0.1"]);
            Check("DNS 先备份再应用并校验", service.ApplyAsync(original, target).Result.Ok && service.HasBackup(original.Id) && platform.Adapter.Configuration.SameAs(target));
            var backupFile = Path.Combine(root, original.Id + ".json");
            var backup = File.ReadAllText(backupFile);
            Check("连续优化保留首次原配置", service.ApplyAsync(platform.Adapter, new(false, ["8.8.8.8"])).Result.Ok && File.ReadAllText(backupFile) == backup);
            Check("DNS 恢复 DHCP 模式并清除已使用备份", service.ApplyAsync(platform.Adapter, target, true).Result.Ok && platform.Adapter.Configuration.Automatic && !service.HasBackup(original.Id));
            platform.Adapter = platform.Adapter with { Configuration = new(false, ["192.168.1.1", "8.8.8.8"]) };
            var staticOriginal = platform.Adapter.Configuration;
            Check("DNS 恢复静态列表及顺序", service.ApplyAsync(platform.Adapter, target).Result.Ok &&
                service.ApplyAsync(platform.Adapter, target, true).Result.Ok && platform.Adapter.Configuration.SameAs(staticOriginal));
            int before = platform.Writes;
            Check("拒绝将旧测速结果应用到变化的网络", !service.ApplyAsync(original, target).Result.Ok && before == platform.Writes);
            platform.FailOnce = true;
            var failed = service.ApplyAsync(platform.Adapter, target).Result;
            Check("DNS 部分应用失败后自动回滚且保留备份", !failed.Ok && failed.Error == "net.error.write" &&
                platform.Adapter.Configuration.SameAs(staticOriginal) && service.HasBackup(original.Id));
            platform.FailAlways = true;
            var rollback = service.ApplyAsync(platform.Adapter, target).Result;
            Check("DNS 回滚失败明确报告且保留恢复记录", !rollback.Ok && rollback.Error == "net.error.rollback" && service.HasBackup(original.Id));
            platform.FailAlways = false;
            File.WriteAllText(backupFile, "invalid JSON"); before = platform.Writes;
            Check("损坏的备份阻止恢复写入", !service.ApplyAsync(platform.Adapter, target, true).Result.Ok && before == platform.Writes);
            var bad = new DnsChangeRequest(platform.Adapter, new(false, ["8.8.8.8;shutdown"]));
            Check("提权边界独立验证 DNS 参数", !WindowsDnsPlatform.ExecuteTransaction(bad, _ => platform.Adapter, (_, _) => platform.Writes++).Ok && before == platform.Writes);
        }
        catch (Exception ex) { report("DNS 回归测试异常", false, ex.ToString()); }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class Fixture : IDnsPlatform
    {
        internal DnsAdapter Adapter = new(Guid.NewGuid().ToString("D"), "Test adapter", 42, "192.168.1.2", "192.168.1.1", new(true, []), ["223.5.5.5", "223.6.6.6"]);
        internal int Writes;
        internal bool FailOnce, FailAlways;
        public DnsAdapter[] GetAdapters() => [Adapter];
        public Task<DnsChangeResult> ChangeAsync(DnsChangeRequest request) => Task.FromResult(WindowsDnsPlatform.ExecuteTransaction(request,
            _ => Adapter, (_, config) =>
            {
                Writes++;
                Adapter = Adapter with { Configuration = config };
                if (FailAlways || FailOnce) { FailOnce = false; throw new IOException(); }
            }));
    }
}
