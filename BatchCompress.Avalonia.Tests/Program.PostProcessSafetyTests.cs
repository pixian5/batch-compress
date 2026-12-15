using System.Diagnostics;
using System.Security.Cryptography;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Core.Services.Pipeline;
using Microsoft.Extensions.Logging;

// GPT-6：以后处理前的确定性回调屏障复现来源变化、产物消失和取消；不执行真实关机。
internal static partial class Program
{
    private static async Task TestDirectInputPostProcessing()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var real = new SevenZipArchiveEngine();
            if (!await real.IsAvailableAsync()) throw new TestSkippedException("本机缺少7-Zip，无法验证实际归档");
            foreach (var scenario in new[] { "same-size-time", "new-member", "replaced", "missing-output", "changed-output", "unchanged-delete", "unchanged-move" })
            {
                var fixture = Path.Combine(root, scenario); Directory.CreateDirectory(fixture);
                var directory = scenario == "new-member";
                var source = Path.Combine(fixture, directory ? "tree" : "source.txt");
                if (directory) Directory.CreateDirectory(source);
                var payload = directory ? Path.Combine(source, "data.txt") : source;
                File.WriteAllText(payload, "AAAA");
                var timestamp = File.GetLastWriteTimeUtc(payload);
                var output = Path.Combine(fixture, "out");
                var target = Path.Combine(output, Path.GetFileName(source) + ".7z");
                var engine = new BoundaryArchiveEngine(async (input, path, options, token) =>
                {
                    Assert(VolumeAwarePathComparer.Instance.Equals(input, source), "要求后处理时引擎也必须读取原件");
                    Assert(!Directory.Exists(Path.Combine(Path.GetDirectoryName(path)!, "inputs")), "不可复制输入树");
                    if (scenario != "unchanged-move") Assert(options.TestArchive, "删除原件前必须强制测试压缩包");
                    var result = await real.CompressAsync(input, path, options, token);
                    if (scenario == "same-size-time") { File.WriteAllText(payload, "BBBB"); File.SetLastWriteTimeUtc(payload, timestamp); }
                    if (scenario == "new-member") File.WriteAllText(Path.Combine(source, "new.txt"), "未归档新增内容");
                    if (scenario == "replaced") { File.Delete(source); File.WriteAllText(source, "replacement bytes"); }
                    return result with { CommandLine = "完成后的命令回调屏障" };
                });
                var snapshots = new List<OperationProgressInfo>();
                var options = new BatchOperationOptions { OutputPath = output, Extension = "7z", TestArchive = false,
                    ExistingFileMode = ExistingFileMode.Overwrite, MoveSourceAfter = scenario == "unchanged-move", DeleteSourceAfter = scenario != "unchanged-move" };
                await new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync([source], options,
                    new TransactionProgress(info =>
                    {
                        if (info.IsCommandOutput && File.Exists(target))
                        {
                            if (scenario == "missing-output") File.Delete(target);
                            if (scenario == "changed-output") File.WriteAllText(target, "changed archive");
                        }
                        snapshots.Add(info);
                    }), CancellationToken.None);
                AssertEqual(1, snapshots.Last().SuccessCount);
                var unchanged = scenario.StartsWith("unchanged", StringComparison.Ordinal);
                AssertEqual(unchanged ? 0 : 1, snapshots.Last().PostProcessFailCount);
                AssertEqual(!unchanged, File.Exists(source) || Directory.Exists(source));
                if (scenario == "same-size-time") AssertEqual("BBBB", File.ReadAllText(payload));
                if (scenario == "new-member") Assert(File.Exists(Path.Combine(source, "new.txt")), "新增目录成员必须保留");
                if (scenario == "replaced") AssertEqual("replacement bytes", File.ReadAllText(source));
                if (scenario == "unchanged-move") AssertEqual("AAAA", File.ReadAllText(Path.Combine(fixture, "【已压缩】", "source.txt")));
                if (scenario is not ("missing-output" or "changed-output"))
                {
                    var extracted = Path.Combine(fixture, "extract"); Directory.CreateDirectory(extracted);
                    var extractedResult = await real.ExtractAsync(target, extracted, new ArchiveOptions { ArchiveFormat = "7z" });
                    Assert(extractedResult.Success, "直读原件的归档必须可实际解包");
                    AssertEqual("AAAA", File.ReadAllText(Path.Combine(extracted, directory ? "tree/data.txt" : "source.txt")));
                }
                Assert(!Directory.EnumerateDirectories(fixture, ".batchcompress-source-*").Any(), "正常返回时来源隔离目录需清理或归还");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestCommandOutputCancellationKeepsSources()
    {
        var root = CreateBoundaryRoot();
        try
        {
            foreach (var concurrency in new[] { 1, 3 })
            foreach (var move in new[] { false, true })
            {
                var fixture = Path.Combine(root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(fixture);
                var sources = Enumerable.Range(0, concurrency).Select(index => Path.Combine(fixture, index + ".txt")).ToList();
                foreach (var source in sources) File.WriteAllText(source, "source");
                using var cts = new CancellationTokenSource();
                var started = 0;
                var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var engine = new BoundaryArchiveEngine(async (_, path, _, token) =>
                {
                    if (Interlocked.Increment(ref started) == concurrency) allStarted.TrySetResult();
                    await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
                    File.WriteAllText(path, "archive");
                    return new ArchiveResult { Success = true, CommandLine = "触发取消的结果回调" };
                });
                var system = new RecordingSystemIntegration();
                var operation = new BatchOperationService(engine, system).BatchCompressAsync(sources,
                    new BatchOperationOptions { OutputPath = Path.Combine(fixture, "out"), Extension = "7z", MaxConcurrency = concurrency,
                        DeleteSourceAfter = !move, MoveSourceAfter = move, ShutdownAfterComplete = true },
                    new TransactionProgress(info => { if (info.IsCommandOutput) cts.Cancel(); }), cts.Token);
                await AssertThrowsAsync<OperationCanceledException>(operation);
                Assert(sources.All(File.Exists), "命令结果取消时来源不得被删除或移动");
                Assert(!Directory.EnumerateDirectories(fixture, ".batchcompress-update-*", SearchOption.AllDirectories).Any(),
                    "结果回调取消后私有工作区应释放");
                AssertEqual(0, system.ShutdownCalls);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static Task TestPostProcessChecksEachTargetCancellation()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var first = Path.Combine(root, "first.txt"); var second = Path.Combine(root, "second.txt");
            File.WriteAllText(first, "one"); File.WriteAllText(second, "two");
            using var cts = new CancellationTokenSource();
            var logger = new ActionLogger(message => { if (message.Contains("Post-process deleting:", StringComparison.Ordinal)) cts.Cancel(); });
            var service = new PostProcessService(logger);
            var request = new PostProcessRequest(PostProcessMode.Delete, [first, second], "done", "source", PostProcessItemKind.DecompressionArchive, true);
            AssertThrows<OperationCanceledException>(() => service.Apply(request, cts.Token));
            Assert(File.Exists(first) && File.Exists(second), "删除前日志触发取消时所有目标应保留");
            foreach (var move in new[] { false, true })
            {
                File.WriteAllText(first, "one"); File.WriteAllText(second, "two");
                using var mid = new CancellationTokenSource();
                var count = 0;
                var midService = new PostProcessService(new ActionLogger(message =>
                {
                    if (message.StartsWith("Post-process ", StringComparison.Ordinal) && ++count == 2) mid.Cancel();
                }));
                var midRequest = request with { Mode = move ? PostProcessMode.Move : PostProcessMode.Delete,
                    ProcessedFolderName = "moved-" + move };
                AssertThrows<OperationCanceledException>(() => midService.Apply(midRequest, mid.Token));
                Assert(!File.Exists(first) && File.Exists(second), "组内取消应停止尚未处理的目标");
                if (move) Assert(File.Exists(Path.Combine(root, "moved-True", "first.txt")), "已完成移动应可追溯");
            }
            return Task.CompletedTask;
        }
        finally { Directory.Delete(root, true); }
    }

    private static Task TestPrivateWorkspaceCleanupBoundaries()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var workspace = Path.Combine(root, ".batchcompress-update-" + Guid.NewGuid().ToString("N"));
            var nested = Path.Combine(workspace, "nested"); Directory.CreateDirectory(nested);
            var readOnly = Path.Combine(nested, "readonly.txt"); File.WriteAllText(readOnly, "private snapshot");
            File.SetAttributes(readOnly, File.GetAttributes(readOnly) | FileAttributes.ReadOnly);

            var external = Path.Combine(root, "external"); Directory.CreateDirectory(external);
            var externalFile = Path.Combine(external, "keep.txt"); File.WriteAllText(externalFile, "outside workspace");
            try { Directory.CreateSymbolicLink(Path.Combine(workspace, "external-link"), external); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or PlatformNotSupportedException or IOException)
            { SkipCheck("当前环境未能创建目录链接：" + ex.Message); }
            try { File.CreateSymbolicLink(Path.Combine(workspace, "broken-link"), Path.Combine(root, "missing-target")); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or PlatformNotSupportedException or IOException)
            { SkipCheck("当前环境未能创建悬空文件链接：" + ex.Message); }

            FileTree.DeleteTree(workspace);
            Assert(!Directory.Exists(workspace), "私有工作区清理应移除只读文件及悬空链接");
            AssertEqual("outside workspace", File.ReadAllText(externalFile));
            return Task.CompletedTask;
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestAtomicCompressionRestoreRetry()
    {
        var root = CreateBoundaryRoot();
        try
        {
            foreach (var phase in new[] { "copy", "ready", "published" })
            {
                var fixture = Path.Combine(root, phase); Directory.CreateDirectory(fixture);
                await RunBoundaryChild("--exercise-protected-restore", fixture, phase);
                var target = Path.Combine(fixture, "archive.7z");
                OutputBackupRecovery.RecoverDirectory(fixture, outputPath: target);
                OutputBackupRecovery.RecoverDirectory(fixture, outputPath: target);
                AssertEqual(200000L, new FileInfo(target).Length);
                Assert(File.ReadAllBytes(target).All(value => value == 71), "恢复二次中断后内容必须与旧包相同");
                Assert(!File.Exists(target + OutputBackupRecovery.BackupSuffix), "完成恢复后备份才能清理");
                Assert(!Directory.EnumerateFiles(fixture, "*.batchcompress-restore-*").Any(), "恢复副本应清理");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static int ExerciseProtectedRestore(string fixture, string phase)
    {
        var output = Path.Combine(fixture, "archive.7z");
        File.WriteAllBytes(output, Enumerable.Repeat((byte)71, 200000).ToArray());
        var staging = Path.Combine(fixture, ".batchcompress-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "archive.7z"), "new");
        using var transaction = new CompressionOutputTransaction(output, [output], trace: message =>
        {
            if (phase == "copy" && message.StartsWith("恢复副本复制进度：", StringComparison.Ordinal) ||
                phase == "ready" && message.StartsWith("恢复副本已落盘：", StringComparison.Ordinal) ||
                phase == "published" && message.StartsWith("恢复副本已发布：", StringComparison.Ordinal)) Environment.Exit(0);
        });
        transaction.Begin(outputs: ["archive.7z"], stagingDirectory: staging);
        transaction.Rollback();
        return 5;
    }

    private static async Task TestRegisteredWorkspaceCrashRecovery()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var target = Path.Combine(root, "source.txt.7z");
            using (var alive = new CompressionUpdateWorkspace(target, _ => { }, Path.Combine(root, "temporary")))
            {
                File.WriteAllText(alive.OutputPath, "active");
                CompressionWorkspaceRegistration.Recover(target, _ => { }, null, CancellationToken.None);
                Assert(File.Exists(alive.OutputPath), "活动租约工作区不得回收");
            }
            await RunBoundaryChild("--exercise-workspace-crash", root, "workspace");
            Assert(Directory.EnumerateDirectories(root, ".batchcompress-update-*").Any(), "子进程退出应留下夹具目录");
            CompressionWorkspaceRegistration.Recover(target, _ => { }, null, CancellationToken.None);
            Assert(!Directory.EnumerateDirectories(root, ".batchcompress-update-*").Any(), "已登记崩溃目录应精确回收");
            Assert(!Directory.EnumerateDirectories(Path.Combine(root, "temporary"), ".batchcompress-temp-*").Any(), "自定义临时盘残留也应回收");
            await RunBoundaryChild("--exercise-workspace-crash", root, "source");
            var source = Path.Combine(root, "source.txt");
            Assert(!File.Exists(source), "中断后处理应先移入隔离目录");
            var progress = new List<OperationProgressInfo>();
            await new BatchOperationService(new BoundaryArchiveEngine(), new TestSystemIntegration()).BatchCompressAsync([source],
                new BatchOperationOptions { OutputPath = root, Extension = "7z" }, new SnapshotProgress(progress), CancellationToken.None);
            AssertEqual("preserved source", File.ReadAllText(source));
            AssertEqual(1, progress.Last().SuccessCount);
        }
        finally { Directory.Delete(root, true); }
    }

    private static int ExerciseWorkspaceCrash(string root, string kind)
    {
        var target = Path.Combine(root, "source.txt.7z");
        if (kind == "workspace")
        {
            using var workspace = new CompressionUpdateWorkspace(target, _ => { }, Path.Combine(root, "temporary"));
            File.WriteAllText(workspace.OutputPath, "interrupted");
            File.WriteAllText(Path.Combine(workspace.TemporaryDirectory, "left.tmp"), "temporary");
            Environment.Exit(0);
        }
        var source = Path.Combine(root, "source.txt"); File.WriteAllText(source, "preserved source");
        var quarantine = Path.Combine(root, ".batchcompress-source-" + Guid.NewGuid().ToString("N"));
        using var registration = new CompressionWorkspaceRegistration(target, quarantine, originalSource: source);
        Directory.CreateDirectory(quarantine); File.Move(source, Path.Combine(quarantine, "source.txt"));
        Environment.Exit(0);
        return 5;
    }

    private sealed class ActionLogger(Action<string> callback) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format) => callback(format(state, exception));
    }
}
