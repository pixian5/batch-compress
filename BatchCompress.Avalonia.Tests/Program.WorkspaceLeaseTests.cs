using BatchCompress.Avalonia.Core.Services;
using System.Diagnostics;
using System.Text.Json.Nodes;

internal static partial class Program
{
    private static Task TestWorkspaceLeaseCleanup()
    {
        var root = CreateBoundaryRoot();
        try
        {
            string Reference() => Path.Combine(root, $"workspace-{Guid.NewGuid():N}.json");
            var stale = Reference();
            var active = Reference();
            var registered = Reference();
            var nonempty = Reference();
            var unknown = Path.Combine(root, "workspace-not-a-guid.json.lock");
            var outputLock = Path.Combine(root, "a.7z.batchcompress-transaction.json.lock");
            File.WriteAllBytes(stale + ".lock", []);
            File.WriteAllBytes(registered + ".lock", []);
            File.WriteAllText(registered, "待确认");
            File.WriteAllText(nonempty + ".lock", "不要删除");
            File.WriteAllBytes(unknown, []);
            File.WriteAllBytes(outputLock, []);
            // 活动持有者尚未写登记时，不能误清空锁路径。
            using (var lease = new WorkspaceLease(active, create: true))
            {
                AssertEqual(1, WorkspaceLease.Sweep(root, CancellationToken.None));
                Assert(!File.Exists(stale + ".lock") && File.Exists(active + ".lock"), "仅回收无主租约");
                AssertThrows<IOException>(() => new WorkspaceLease(active, create: true));
                Assert(File.Exists(registered + ".lock") && File.Exists(unknown) && File.Exists(outputLock), "保留有登记或不归工作区管理的锁");
                AssertEqual("不要删除", File.ReadAllText(nonempty + ".lock"));
            }
            Assert(!File.Exists(active + ".lock"), "正常退出时清理自己的空租约");
            // 同一个路径再次创建，活动状态和恢复路径均以新持有者为准。
            using (var next = new WorkspaceLease(active, create: true))
            {
                File.WriteAllText(active, "未完成");
                AssertThrows<IOException>(() => new WorkspaceLease(active, create: false));
            }
            Assert(File.Exists(active + ".lock"), "等待接管时保留租约");
            using (var recovery = new WorkspaceLease(active, create: false))
            {
                File.Delete(active);
                AssertEqual(0, WorkspaceLease.Sweep(root, CancellationToken.None));
                Assert(File.Exists(active + ".lock"), "接管尚未结束时保留租约");
            }
            Assert(!File.Exists(active + ".lock"), "接管完成后清理租约");
            AssertThrows<IOException>(() => new WorkspaceLease(active, create: false));
            Assert(!File.Exists(active + ".lock"), "过期的接管请求不得新建空租约");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            AssertThrows<OperationCanceledException>(() => WorkspaceLease.Sweep(root, cancellation.Token));
            return Task.CompletedTask;
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestWorkspaceLeaseBackgroundSweep()
    {
        var root = CreateBoundaryRoot();
        try
        {
            string Reference() => Path.Combine(root, $"workspace-{Guid.NewGuid():N}.json");
            var first = Reference();
            var second = Reference();
            var active = Reference();
            File.WriteAllBytes(first + ".lock", []);
            File.WriteAllBytes(second + ".lock", []);
            using var holder = new WorkspaceLease(active, create: true);
            var messages = new List<string>();
            var sweep = WorkspaceLease.SweepOnce(root, messages.Add, CancellationToken.None);
            await sweep.WaitAsync(TimeSpan.FromSeconds(20));
            Assert(!File.Exists(first + ".lock") && !File.Exists(second + ".lock"), "后台扫描应回收无主空租约");
            Assert(File.Exists(active + ".lock"), "后台扫描不得删除活动租约");
            Assert(messages.Any(message => message.Contains("2 个", StringComparison.Ordinal)), "后台扫描应报告回收数量");
            Assert(ReferenceEquals(sweep, WorkspaceLease.SweepOnce(root, messages.Add, CancellationToken.None)),
                "同一登记目录在进程内只应启动一次后台清理");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            AssertThrows<OperationCanceledException>(() => WorkspaceLease.SweepOnce(root, messages.Add, cancellation.Token));
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestWorkspaceLeaseCrossProcessContention()
    {
        var root = CreateBoundaryRoot();
        const int workerCount = 8;
        var workers = new List<Process>();
        try
        {
            var registration = Path.Combine(root, $"workspace-{Guid.NewGuid():N}.json");
            File.WriteAllText(registration, "{}");
            var startSignal = Path.Combine(root, "start");
            var winnerSignal = Path.Combine(root, "winner");
            var finishSignal = Path.Combine(root, "finish");

            for (var index = 0; index < workerCount; index++)
            {
                var ready = Path.Combine(root, $"ready-{index:D2}");
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(typeof(Program).Assembly.Location);
                start.ArgumentList.Add("--workspace-lease-race-worker");
                start.ArgumentList.Add(registration);
                start.ArgumentList.Add(ready);
                start.ArgumentList.Add(startSignal);
                start.ArgumentList.Add(winnerSignal);
                start.ArgumentList.Add(finishSignal);
                workers.Add(Process.Start(start) ?? throw new IOException("无法启动租约竞争子进程"));
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var readyFiles = Enumerable.Range(0, workerCount)
                .Select(index => Path.Combine(root, $"ready-{index:D2}")).ToArray();
            while (readyFiles.Any(path => !File.Exists(path)))
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (workers.Any(worker => worker.HasExited))
                    throw new InvalidOperationException("租约竞争进程未能到达同步点");
                await Task.Delay(10, timeout.Token);
            }

            File.WriteAllText(startSignal, "go");
            while (!File.Exists(winnerSignal) || workers.Count(worker => worker.HasExited) < workerCount - 1)
            {
                timeout.Token.ThrowIfCancellationRequested();
                await Task.Delay(10, timeout.Token);
            }

            var winner = workers.Single(worker => !worker.HasExited);
            File.WriteAllText(finishSignal, "release");
            await Task.WhenAll(workers.Select(worker => worker.WaitForExitAsync().WaitAsync(timeout.Token)));
            AssertEqual(0, winner.ExitCode);
            AssertEqual(workerCount - 1, workers.Count(worker => worker.ExitCode == 7));
            Assert(File.Exists(registration + ".lock"), "登记仍存在时，唯一持有者退出后应保留空租约供接管");
            File.Delete(registration);
            AssertEqual(1, WorkspaceLease.Sweep(root, CancellationToken.None));
            Assert(!File.Exists(registration + ".lock"), "登记删除后应回收唯一持有者留下的空租约");
        }
        finally
        {
            foreach (var worker in workers)
            {
                if (!worker.HasExited)
                {
                    worker.Kill(true);
                    worker.WaitForExit();
                }
                worker.Dispose();
            }
            Directory.Delete(root, true);
        }
    }

    private static int ExerciseWorkspaceLeaseRaceWorker(string registration, string ready, string startSignal,
        string winnerSignal, string finishSignal)
    {
        File.WriteAllText(ready, Environment.ProcessId.ToString());
        var deadline = Stopwatch.StartNew();
        while (!File.Exists(startSignal))
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(20)) return 8;
            Thread.Sleep(5);
        }

        try
        {
            using var lease = new WorkspaceLease(registration, create: false);
            File.WriteAllText(winnerSignal, Environment.ProcessId.ToString());
            while (!File.Exists(finishSignal))
            {
                if (deadline.Elapsed > TimeSpan.FromSeconds(20)) return 9;
                Thread.Sleep(5);
            }
            return 0;
        }
        catch (IOException)
        {
            return 7;
        }
    }

    private static async Task TestLegacyWorkspaceProtection()
    {
        var root = CreateBoundaryRoot();
        var output = Path.Combine(root, "old.7z");
        var id = Guid.NewGuid().ToString("N");
        var workspace = Path.Combine(root, ".batchcompress-update-" + id);
        var reference = Path.Combine(CompressionWorkspaceRegistration.Registry, "workspace-" + id + ".json");
        try
        {
            using (var registration = new CompressionWorkspaceRegistration(output, workspace))
                Directory.CreateDirectory(workspace);
            var original = File.ReadAllText(reference);
            var payload = Path.Combine(workspace, "payload");
            File.WriteAllText(payload, "old");
            var service = new RecoveryManagementService();
            var pending = Path.Combine(workspace, ".batchcompress-source-" + id + ".pending");
            foreach (var kind in new[] { "snapshot", "pending", "inputs" })
            {
                var entry = JsonNode.Parse(original)!;
                if (kind == "snapshot") entry["RecoverySnapshot"] = payload;
                else if (kind == "pending") File.WriteAllBytes(pending, []);
                else
                {
                    File.Delete(pending);
                    Directory.CreateDirectory(Path.Combine(workspace, "inputs"));
                }
                File.WriteAllText(reference, entry.ToJsonString());
                var messages = new List<string>();
                CompressionWorkspaceRegistration.Recover(output, messages.Add, null, CancellationToken.None);
                Assert(messages.Any(message => message.Contains("旧版来源恢复")), "旧版未完成登记须提示人工处理");
                AssertEqual("old", File.ReadAllText(payload));
                var record = (await service.ScanAsync(root)).Single(r => r.Reference == reference);
                Assert(!record.CanRestore && record.Detail.Contains("旧版来源恢复"), "旧记录须只读展示");
                await AssertThrowsAsync<IOException>(service.RestoreAsync(record));
            }
        }
        finally
        {
            File.Delete(reference); File.Delete(reference + ".lock");
            Directory.Delete(root, true);
        }
    }
}
