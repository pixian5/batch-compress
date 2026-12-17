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

            // 扫描失败仅记录一次，保持进程内单次语义；日志接收方异常不能泄漏。
            var missingRegistry = Path.Combine(root, "missing-registry");
            var errors = new List<string>();
            var failedSweep = WorkspaceLease.SweepOnce(missingRegistry, errors.Add, CancellationToken.None);
            await failedSweep.WaitAsync(TimeSpan.FromSeconds(20));
            Assert(errors.Count == 1 && errors[0].Contains("扫描未完成", StringComparison.Ordinal),
                "扫描异常应记录且任务正常收尾");
            Directory.CreateDirectory(missingRegistry);
            var orphan = Path.Combine(missingRegistry, $"workspace-{Guid.NewGuid():N}.json.lock");
            File.WriteAllBytes(orphan, []);
            Assert(ReferenceEquals(failedSweep, WorkspaceLease.SweepOnce(missingRegistry, errors.Add, CancellationToken.None)),
                "失败后同一进程不自动重试扫描");
            Assert(File.Exists(orphan), "后续请求不得隐式启动第二次扫描");
            await WorkspaceLease.SweepOnce(Path.Combine(root, "throwing-log"),
                _ => throw new IOException("模拟日志异常"), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestWorkspaceLeaseSweepSingleFlight()
    {
        var root = CreateBoundaryRoot();
        try
        {
            const int callerCount = 16;
            using var barrier = new Barrier(callerCount);
            var sweepStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowSweepToFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var starts = 0;
            var key = Path.Combine(root, "single-flight-registry");

            Task<Task> RunCaller() => Task.Factory.StartNew(() =>
            {
                Assert(barrier.SignalAndWait(TimeSpan.FromSeconds(10)), "并发扫描调用者应同时到达屏障");
                return WorkspaceLease.RunSweepOnce(key, () =>
                {
                    Interlocked.Increment(ref starts);
                    sweepStarted.TrySetResult();
                    return allowSweepToFinish.Task;
                }, CancellationToken.None);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            var callers = Enumerable.Range(0, callerCount).Select(_ => RunCaller()).ToArray();
            var returnedTasks = await Task.WhenAll(callers).WaitAsync(TimeSpan.FromSeconds(20));
            await sweepStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert(starts == 1, "同时首次调用只能启动一个清理任务");
            Assert(returnedTasks.All(task => ReferenceEquals(task, returnedTasks[0])), "所有调用者应共享同一个清理任务");

            allowSweepToFinish.TrySetResult();
            await returnedTasks[0].WaitAsync(TimeSpan.FromSeconds(10));
            var laterTask = WorkspaceLease.RunSweepOnce(key, () =>
            {
                Interlocked.Increment(ref starts);
                return Task.CompletedTask;
            }, CancellationToken.None);
            Assert(ReferenceEquals(returnedTasks[0], laterTask), "同一登记目录仍保持进程内只清理一次");
            Assert(starts == 1, "扫描完成后不得重复启动清理任务");

            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            AssertThrows<OperationCanceledException>(() => WorkspaceLease.RunSweepOnce(
                Path.Combine(root, "cancelled-registry"), () =>
                {
                    Interlocked.Increment(ref starts);
                    return Task.CompletedTask;
                }, cancellation.Token));
            Assert(starts == 1, "调用方取消时不得创建后台扫描");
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

    private static async Task TestWorkspaceLeaseConcurrentSweepProcesses()
    {
        var root = CreateBoundaryRoot();
        var workers = new List<Process>();
        try
        {
            var orphan = Path.Combine(root, $"workspace-{Guid.NewGuid():N}.json.lock");
            File.WriteAllBytes(orphan, []);
            var registered = Path.Combine(root, $"workspace-{Guid.NewGuid():N}.json");
            File.WriteAllText(registered, "active registration");
            File.WriteAllBytes(registered + ".lock", []);
            var activeReference = Path.Combine(root, $"workspace-{Guid.NewGuid():N}.json");
            File.WriteAllText(activeReference, "active owner");
            using var activeLease = new WorkspaceLease(activeReference, create: true);
            var startSignal = Path.Combine(root, "start-sweep");
            var readyFiles = new string[2];
            var resultFiles = new string[2];
            for (var index = 0; index < 2; index++)
            {
                readyFiles[index] = Path.Combine(root, $"sweep-ready-{index}");
                resultFiles[index] = Path.Combine(root, $"sweep-result-{index}");
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(typeof(Program).Assembly.Location);
                start.ArgumentList.Add("--workspace-lease-sweep-worker");
                start.ArgumentList.Add(root);
                start.ArgumentList.Add(readyFiles[index]);
                start.ArgumentList.Add(startSignal);
                start.ArgumentList.Add(resultFiles[index]);
                workers.Add(Process.Start(start) ?? throw new IOException("无法启动租约扫描子进程"));
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (readyFiles.Any(path => !File.Exists(path)))
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (workers.Any(worker => worker.HasExited))
                    throw new InvalidOperationException("租约扫描子进程未能到达同步点");
                await Task.Delay(10, timeout.Token);
            }
            File.WriteAllText(startSignal, "go");
            await Task.WhenAll(workers.Select(worker => worker.WaitForExitAsync().WaitAsync(timeout.Token)));
            Assert(workers.All(worker => worker.ExitCode == 0), "两个扫描子进程都应正常完成");
            var reclaimed = resultFiles.Sum(path => int.Parse(File.ReadAllText(path)));
            Assert(reclaimed == 1, "竞争扫描只能有一个进程回收无主空租约");
            Assert(!File.Exists(orphan), "无主空租约应被回收");
            Assert(File.Exists(registered + ".lock"), "仍有登记的空租约必须保留");
            Assert(File.Exists(activeReference + ".lock"), "活动持有者的租约必须保留");

            activeLease.Dispose();
            File.Delete(activeReference);
            AssertEqual(1, WorkspaceLease.Sweep(root, CancellationToken.None));
            Assert(!File.Exists(activeReference + ".lock"), "活动登记删除后可回收无主租约");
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

    private static int ExerciseWorkspaceLeaseSweepWorker(string registry, string ready, string startSignal, string result)
    {
        File.WriteAllText(ready, Environment.ProcessId.ToString());
        var deadline = Stopwatch.StartNew();
        while (!File.Exists(startSignal))
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(20)) return 8;
            Thread.Sleep(5);
        }

        var reclaimed = WorkspaceLease.Sweep(registry, CancellationToken.None);
        File.WriteAllText(result, reclaimed.ToString());
        return 0;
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
