using System.Diagnostics;
using System.Text.Json;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Core.Services.Pipeline;

// GPT-6：六项复查问题的正式回归，断言内容、归属与系统副作用。
internal static partial class Program
{
    private static async Task TestUpdateRetainsUnverifiedSources()
    {
        var root = CreateBoundaryRoot();
        try
        {
            foreach (var format in new[] { "7z", "zip", "rar" })
            foreach (var directorySource in new[] { false, true })
            foreach (var concurrency in new[] { 1, 3 })
            foreach (var move in new[] { false, true })
            {
                var fixture = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(fixture);
                var source = Path.Combine(fixture, directorySource ? "source" : "source.txt");
                if (directorySource) Directory.CreateDirectory(source);
                var payload = directorySource ? Path.Combine(source, "older.txt") : source;
                File.WriteAllText(payload, "未归档的唯一来源");
                var output = Path.Combine(fixture, "out");
                Directory.CreateDirectory(output);
                var archive = Path.Combine(output, Path.GetFileName(source) + "." + format);
                File.WriteAllText(archive, "已有归档内容");
                var snapshots = new List<OperationProgressInfo>();
                // 工具成功但跳过当前来源，不把假归档成功误当作内容收入证明。
                var engine = new BoundaryArchiveEngine((_, path, _, _) => Task.FromResult(new ArchiveResult { Success = true }));
                await new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync([source],
                    new BatchOperationOptions { Extension = format, OutputPath = output, ExistingFileMode = ExistingFileMode.Update,
                        MaxConcurrency = concurrency, MoveSourceAfter = move, DeleteSourceAfter = !move },
                    new SnapshotProgress(snapshots), CancellationToken.None);
                AssertEqual(1, snapshots.Last().SuccessCount);
                AssertEqual(1, snapshots.Last().PostProcessFailCount);
                AssertEqual("未归档的唯一来源", File.ReadAllText(payload));
                AssertEqual("已有归档内容", File.ReadAllText(archive));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestCompressionCleanupOwnsOnlyWorkspace()
    {
        var root = CreateBoundaryRoot();
        try
        {
            foreach (var phase in new[] { "failure", "cancel", "success" })
            foreach (var concurrency in new[] { 1, 3 })
            {
                var fixture = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(fixture);
                var source = Path.Combine(fixture, "source.txt");
                File.WriteAllText(source, "source");
                var output = Path.Combine(fixture, "out");
                var temporaryRoot = Path.Combine(fixture, "temporary");
                var unrelated = Path.Combine(output, "source.txt.7z-other-task.tmp");
                string? privateOutput = null;
                using var cts = new CancellationTokenSource();
                var engine = new BoundaryArchiveEngine(async (_, path, options, token) =>
                {
                    privateOutput = Path.GetDirectoryName(path);
                    Assert(!VolumeAwarePathComparer.Instance.Equals(privateOutput, output), "引擎不得写共享输出目录");
                    Assert(options.TempDirectory!.StartsWith(temporaryRoot), "自定义临时盘仍应生效");
                    Assert(!VolumeAwarePathComparer.Instance.Equals(options.TempDirectory, temporaryRoot), "临时盘内也需私有任务目录");
                    File.WriteAllText(path, "result");
                    File.WriteAllText(path + ".tmp", "owned temporary");
                    await RunBoundaryChild("--boundary-write-unrelated", unrelated);
                    if (phase == "cancel") { cts.Cancel(); token.ThrowIfCancellationRequested(); }
                    return new ArchiveResult { Success = phase == "success", ExitCode = phase == "success" ? 0 : 2 };
                });
                var snapshots = new List<OperationProgressInfo>();
                var operation = new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync([source],
                    new BatchOperationOptions { OutputPath = output, Extension = "7z", TempDirectory = temporaryRoot,
                        MaxConcurrency = concurrency }, new SnapshotProgress(snapshots), cts.Token);
                if (phase == "cancel") await AssertThrowsAsync<OperationCanceledException>(operation);
                else await operation;
                AssertEqual("另一个进程创建的无关文件", File.ReadAllText(unrelated));
                Assert(!Directory.Exists(privateOutput), "私有输出目录必须清理");
                Assert(!Directory.EnumerateFileSystemEntries(temporaryRoot).Any(), "任务临时目录必须清理");
                AssertEqual(phase == "success", File.Exists(Path.Combine(output, "source.txt.7z")));
                AssertEqual("source", File.ReadAllText(source));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestFinalCancellationBlocksShutdown()
    {
        var root = CreateBoundaryRoot();
        try
        {
            foreach (var concurrency in new[] { 1, 3 })
            foreach (var sizeLimit in new[] { false, true })
            foreach (var extract in new[] { false, true })
            {
                var source = Path.Combine(root, Guid.NewGuid().ToString("N") + (extract ? ".7z" : ".txt"));
                File.WriteAllText(source, "source");
                var sources = new List<string> { source };
                for (var index = 1; index < concurrency; index++)
                {
                    var additional = Path.Combine(root, Guid.NewGuid().ToString("N") + (extract ? ".7z" : ".txt"));
                    File.WriteAllText(additional, "source");
                    sources.Add(additional);
                }
                using var cts = new CancellationTokenSource();
                var system = new RecordingSystemIntegration();
                var service = new BatchOperationService(new BoundaryArchiveEngine(expectedParallel: concurrency), system);
                var options = new BatchOperationOptions { Extension = "7z", OutputPath = Path.Combine(root, Guid.NewGuid().ToString("N")),
                    MaxConcurrency = concurrency, ShutdownAfterComplete = true, MaxSizeGB = sizeLimit ? 1e-12 : 0 };
                var progress = new TransactionProgress(info => { if (info.SuccessCount == sources.Count) cts.Cancel(); });
                var operation = extract ? service.BatchDecompressAsync(sources.Select(path => new FileEntry { FilePath = path }).ToList(), options, progress, cts.Token)
                    : service.BatchCompressAsync(sources, options, progress, cts.Token);
                await AssertThrowsAsync<OperationCanceledException>(operation);
                AssertEqual(0, system.ShutdownCalls);
            }
            using var alreadyCancelled = new CancellationTokenSource();
            alreadyCancelled.Cancel();
            var emptySystem = new RecordingSystemIntegration();
            await AssertThrowsAsync<OperationCanceledException>(new BatchOperationService(new BoundaryArchiveEngine(), emptySystem)
                .BatchCompressAsync([], new BatchOperationOptions { ShutdownAfterComplete = true }, new SnapshotProgress([]), alreadyCancelled.Token));
            AssertEqual(0, emptySystem.ShutdownCalls);
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestCompressionVolumeChangesAndLimits()
    {
        var root = CreateBoundaryRoot();
        try
        {
            foreach (var oldCount in new[] { 0, 1, 3 })
            foreach (var newCount in new[] { 0, 1, 2 })
            {
                var fixture = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(fixture);
                var source = Path.Combine(fixture, "input.bin");
                File.WriteAllText(source, "input");
                var output = Path.Combine(fixture, "out");
                Directory.CreateDirectory(output);
                var archive = Path.Combine(output, "input.bin.7z");
                WriteBoundaryVolumes(archive, oldCount, "old");
                var engine = new BoundaryArchiveEngine((_, path, _, _) =>
                {
                    WriteBoundaryVolumes(path, newCount, "new");
                    return Task.FromResult(new ArchiveResult { Success = true });
                });
                var snapshots = new List<OperationProgressInfo>();
                await new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync([source],
                    new BatchOperationOptions { OutputPath = output, Extension = "7z", ExistingFileMode = ExistingFileMode.Overwrite },
                    new SnapshotProgress(snapshots), CancellationToken.None);
                AssertEqual(1, snapshots.Last().SuccessCount);
                var actual = ArchiveVolumeResolver.ResolveOutputFiles(archive);
                AssertEqual(Math.Max(1, newCount), actual.Count);
                Assert(actual.All(path => File.ReadAllText(path) == "new"), "旧输出组必须全部退休");
            }
            foreach (var oldCount in new[] { 0, 2 })
            foreach (var splitRequested in new[] { false, true })
            {
                if (oldCount == 0 && !splitRequested) continue;
                var source = Path.Combine(root, Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllText(source, "source");
                var output = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(output);
                var archive = Path.Combine(output, Path.GetFileName(source) + ".7z");
                WriteBoundaryVolumes(archive, oldCount, "old");
                var engine = new RecordingArchiveEngine();
                var snapshots = new List<OperationProgressInfo>();
                var previewOptions = new BatchOperationOptions { OutputPath = output, Extension = "7z", ExistingFileMode = ExistingFileMode.Update,
                    VolumeSize = splitRequested ? "1" : null, VolumeSizeUnit = "k" };
                Assert(!GuiPreflightService.InspectCompression([source], previewOptions, 1, false).CanExecute,
                    "不支持的分卷更新应与界面预检一致");
                await new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync([source],
                    new BatchOperationOptions { OutputPath = output, Extension = "7z", ExistingFileMode = ExistingFileMode.Update,
                        VolumeSize = splitRequested ? "1" : null, VolumeSizeUnit = "k", DeleteSourceAfter = true },
                    new SnapshotProgress(snapshots), CancellationToken.None);
                AssertEqual(0, engine.CompressionCalls);
                AssertEqual(1, snapshots.Last().FailCount);
                Assert(File.Exists(source), "拒绝不支持的分卷更新必须保留来源");
                Assert(ArchiveVolumeResolver.ResolveOutputFiles(archive).All(path => File.ReadAllText(path) == "old"), "原卷组不得改变");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestCompressionRecoveryScopeAndCrash()
    {
        var root = CreateBoundaryRoot();
        try
        {
            foreach (var damaged in new[] { "{invalid", "", "null", "{}" })
            {
                var fixture = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(fixture);
                var source = Path.Combine(fixture, "input.txt");
                File.WriteAllText(source, "source");
                var output = Path.Combine(fixture, "out");
                Directory.CreateDirectory(output);
                var foreign = Path.Combine(output, "unrelated.7z") + CompressionOutputTransaction.JournalSuffix;
                File.WriteAllText(foreign, damaged);
                File.WriteAllText(Path.Combine(output, "unrelated.7z") + OutputBackupRecovery.BackupSuffix, "foreign backup");
                var service = new BatchOperationService(new BoundaryArchiveEngine(), new TestSystemIntegration());
                var snapshots = new List<OperationProgressInfo>();
                var options = new BatchOperationOptions { OutputPath = output, Extension = "7z", ExistingFileMode = ExistingFileMode.Overwrite };
                await service.BatchCompressAsync([source], options, new SnapshotProgress(snapshots), CancellationToken.None);
                AssertEqual(1, snapshots.Last().SuccessCount);
                AssertEqual(damaged, File.ReadAllText(foreign));
                AssertEqual("foreign backup", File.ReadAllText(Path.Combine(output, "unrelated.7z") + OutputBackupRecovery.BackupSuffix));
                var ownJournal = Path.Combine(output, "input.txt.7z") + CompressionOutputTransaction.JournalSuffix;
                File.WriteAllText(ownJournal, damaged);
                snapshots.Clear();
                await service.BatchCompressAsync([source], options, new SnapshotProgress(snapshots), CancellationToken.None);
                AssertEqual(1, snapshots.Last().FailCount);
                Assert(File.Exists(source), "相关坏记录必须保留来源");
                AssertEqual(damaged, File.ReadAllText(ownJournal));
            }
            foreach (var phase in new[] { "backed-up", "partial", "committed", "new-only" })
            {
                var fixture = Path.Combine(root, phase);
                Directory.CreateDirectory(fixture);
                await RunBoundaryChild("--boundary-compression-crash", fixture, phase);
                var output = Path.Combine(fixture, "archive.7z");
                OutputBackupRecovery.RecoverDirectory(fixture, outputPath: output);
                OutputBackupRecovery.RecoverDirectory(fixture, outputPath: output);
                if (phase == "committed") AssertEqual("new", File.ReadAllText(output));
                else if (phase == "new-only") Assert(!File.Exists(output), "无原包中断发布必须回退新增结果");
                else
                {
                    AssertEqual("old1", File.ReadAllText(output + ".001"));
                    AssertEqual("old2", File.ReadAllText(output + ".002"));
                    Assert(!File.Exists(output), "旧分卷组恢复后不能残留新单包");
                }
                Assert(!File.Exists(output + CompressionOutputTransaction.JournalSuffix), "恢复应可重复并清理登记");
            }
            // 发布移动前另一进程占据原路径，恢复也不能覆盖它，更不能清掉唯一旧包。
            var conflict = Path.Combine(root, "occupied.7z");
            File.WriteAllText(conflict, "original archive");
            var staging = Path.Combine(root, ".batchcompress-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, "occupied.7z"), "new result");
            using (var transaction = new CompressionOutputTransaction(conflict, [conflict]))
            {
                transaction.Begin(outputs: ["occupied.7z"], stagingDirectory: staging);
                File.WriteAllText(conflict, "another process content");
                AssertThrows<IOException>(transaction.Rollback);
                AssertEqual("another process content", File.ReadAllText(conflict));
                AssertEqual("original archive", File.ReadAllText(conflict + OutputBackupRecovery.BackupSuffix));
            }
            // 抢占文件移走后，重复恢复必须能完成且不删除仍在私有目录中的新结果。
            File.Move(conflict, conflict + ".foreign");
            OutputBackupRecovery.RecoverDirectory(root, outputPath: conflict);
            AssertEqual("original archive", File.ReadAllText(conflict));
            AssertEqual("new result", File.ReadAllText(Path.Combine(staging, "occupied.7z")));
        }
        finally { Directory.Delete(root, true); }
    }

    // 由父测试启动并在输出事务持锁期间强制终止，验证操作系统级进程中断后的真实恢复。
    private static async Task TestCompressionOutputExternalKillRecovery()
    {
        var root = CreateBoundaryRoot();
        Process? child = null;
        try
        {
            var output = Path.Combine(root, "archive.7z");
            File.WriteAllText(output + ".001", "旧卷一");
            File.WriteAllText(output + ".002", "旧卷二");
            var ready = Path.Combine(root, "child-ready");
            var executable = Environment.ProcessPath!;
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(Program).Assembly.Location);
            start.ArgumentList.Add("--boundary-compression-kill-wait");
            start.ArgumentList.Add(root);
            start.ArgumentList.Add(ready);
            child = Process.Start(start) ?? throw new InvalidOperationException("无法启动归档恢复子进程");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!File.Exists(ready))
            {
                if (child.HasExited) throw new InvalidOperationException($"子进程未进入事务阶段，退出码={child.ExitCode}");
                try { await Task.Delay(10, timeout.Token); }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                { throw new TimeoutException("等待归档恢复子进程进入事务阶段超过 20 秒"); }
            }
            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();

            OutputBackupRecovery.RecoverDirectory(root, outputPath: output);
            OutputBackupRecovery.RecoverDirectory(root, outputPath: output);
            AssertEqual("旧卷一", File.ReadAllText(output + ".001"));
            AssertEqual("旧卷二", File.ReadAllText(output + ".002"));
            Assert(!File.Exists(output), "未提交的新归档不得覆盖恢复出的旧分卷组");
            Assert(!File.Exists(output + CompressionOutputTransaction.JournalSuffix), "恢复后应清理事务登记");
            // 锁文件本身会保留以提供稳定的跨进程互斥对象，应验证句柄已释放而非文件已删除。
            using var lockProbe = new CompressionOutputTransaction(output, []);
            lockProbe.LockOutput();
        }
        finally
        {
            if (child is not null)
            {
                try
                {
                    if (!child.HasExited) child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync();
                }
                catch (InvalidOperationException) when (child.HasExited) { }
                finally { child.Dispose(); }
            }
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static int BoundaryCompressionKillWait(string fixture, string readyPath)
    {
        var output = Path.Combine(fixture, "archive.7z");
        using var transaction = new CompressionOutputTransaction(output, [output + ".001", output + ".002"]);
        transaction.Begin(outputs: [Path.GetFileName(output)]);
        File.WriteAllText(output, "未完成的新归档");
        File.WriteAllText(readyPath, "ready");
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }

    private static async Task TestPreflightIndexesAndCancellation()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var sources = new List<string>();
            var input = Path.Combine(root, "input");
            Directory.CreateDirectory(input);
            for (var index = 0; index < 1000; index++)
            {
                var path = Path.Combine(input, $"item-{index:D5}.txt");
                File.WriteAllText(path, "source");
                sources.Add(path);
            }
            var options = new BatchOperationOptions { OutputPath = Path.Combine(root, "out"), Extension = "7z" };
            var before = Stopwatch.StartNew();
            var plan = BatchPreflightService.InspectCompression(sources, options);
            Assert(plan.CanExecute, "普通输入不能被索引误判冲突");
            Console.WriteLine($"预检性能观察：1000项={before.ElapsedMilliseconds}毫秒");
            Assert(before.Elapsed < TimeSpan.FromSeconds(20), "预检不应恢复到两两磁盘查询的平方开销");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            before.Restart();
            var operation = new BatchOperationService(new BoundaryArchiveEngine(), new TestSystemIntegration())
                .BatchCompressAsync(sources, options, new SnapshotProgress([]), cancelled.Token);
            Assert(before.Elapsed < TimeSpan.FromSeconds(1), "预取消不能先同步执行预检");
            await AssertThrowsAsync<OperationCanceledException>(operation);
            using var during = new CancellationTokenSource();
            IEnumerable<string> CancelDuringCollection()
            {
                foreach (var path in sources)
                {
                    if (path == sources[20]) during.Cancel();
                    yield return path;
                }
            }
            AssertThrows<OperationCanceledException>(() => BatchPreflightService.InspectCompression(CancelDuringCollection(), options, during.Token));
            Assert(!Directory.Exists(options.OutputPath), "预检与预取消必须零输出");
        }
        finally { Directory.Delete(root, true); }
    }

    private static string CreateBoundaryRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "bc-boundaries-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void WriteBoundaryVolumes(string output, int count, string content)
    {
        if (count == 0) File.WriteAllText(output, content);
        else for (var volume = 1; volume <= count; volume++) File.WriteAllText(output + $".{volume:D3}", content);
    }

    private static async Task RunBoundaryChild(params string[] arguments)
    {
        var executable = Environment.ProcessPath!;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var child = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await child.WaitForExitAsync(timeout.Token); }
        catch { if (!child.HasExited) child.Kill(true); await child.WaitForExitAsync(); throw; }
        AssertEqual(0, child.ExitCode);
    }

    private static int BoundaryCompressionCrash(string fixture, string phase)
    {
        var output = Path.Combine(fixture, "archive.7z");
        var originals = phase == "new-only" ? Array.Empty<string>() : new[] { output + ".001", output + ".002" };
        if (originals.Length > 0) { File.WriteAllText(originals[0], "old1"); File.WriteAllText(originals[1], "old2"); }
        var transaction = new CompressionOutputTransaction(output, originals);
        transaction.Begin(outputs: [Path.GetFileName(output)]);
        if (phase != "backed-up") File.WriteAllText(output, "new");
        if (phase == "committed")
        {
            // 模拟提交标记已持久化、备份尚未清理即退出。
            File.WriteAllText(output + CompressionOutputTransaction.JournalSuffix, JsonSerializer.Serialize(new
                { Version = 1, OutputName = Path.GetFileName(output), OriginalNames = originals.Select(Path.GetFileName),
                    OutputNames = new[] { Path.GetFileName(output) }, State = "committed" }));
        }
        Environment.Exit(0);
        return 0;
    }

    private sealed class BoundaryArchiveEngine(
        Func<string, string, ArchiveOptions, CancellationToken, Task<ArchiveResult>>? compress = null,
        int expectedParallel = 0) : IArchiveEngine
    {
        private int _started;
        private readonly TaskCompletionSource _allStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private async Task Synchronize(CancellationToken token)
        {
            if (expectedParallel <= 1) return;
            if (Interlocked.Increment(ref _started) == expectedParallel) _allStarted.TrySetResult();
            await _allStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        }
        public bool IsAvailable() => true;
        public async Task<ArchiveResult> CompressAsync(string input, string output, ArchiveOptions options, CancellationToken token = default)
        {
            await Synchronize(token);
            if (compress is not null) return await compress(input, output, options, token);
            File.WriteAllText(output, "result");
            return new ArchiveResult { Success = true };
        }
        public async Task<ArchiveResult> ExtractAsync(string input, string output, ArchiveOptions options, CancellationToken token = default)
        {
            await Synchronize(token);
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "result.txt"), "result");
            return new ArchiveResult { Success = true };
        }
    }
}
