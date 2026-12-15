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
    private static async Task TestSourceSnapshotProtectsChangedContent()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var real = new SevenZipArchiveEngine();
            if (!await real.IsAvailableAsync()) throw new TestSkippedException("本机缺少7-Zip，无法验证冻结内容实际归档");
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
                    Assert(!VolumeAwarePathComparer.Instance.Equals(input, source), "要求后处理时引擎必须读取冻结副本");
                    var result = await real.CompressAsync(input, path, options, token);
                    if (scenario == "same-size-time") { File.WriteAllText(payload, "BBBB"); File.SetLastWriteTimeUtc(payload, timestamp); }
                    if (scenario == "new-member") File.WriteAllText(Path.Combine(source, "new.txt"), "未归档新增内容");
                    if (scenario == "replaced") { File.Delete(source); File.WriteAllText(source, "replacement bytes"); }
                    return result with { CommandLine = "完成后的命令回调屏障" };
                });
                var snapshots = new List<OperationProgressInfo>();
                var options = new BatchOperationOptions { OutputPath = output, Extension = "7z", TestArchive = true,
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
                    Assert(extractedResult.Success, "冻结副本归档必须可实际解包");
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
                    "结果回调取消后冻结工作区应释放");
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

    private static async Task TestProtectedCompressionPostProcessRollback()
    {
        var root = CreateBoundaryRoot();
        try
        {
            foreach (var scenario in new[] { "cancel", "failure", "external-addition" })
            {
                var fixture = Path.Combine(root, scenario); Directory.CreateDirectory(fixture);
                var source = Path.Combine(fixture, "tree"); Directory.CreateDirectory(source);
                File.WriteAllText(Path.Combine(source, "a.txt"), "first source member");
                File.WriteAllText(Path.Combine(source, "longer-name.txt"), "second source member");
                var outputDirectory = Path.Combine(fixture, "out"); Directory.CreateDirectory(outputDirectory);
                var output = Path.Combine(outputDirectory, "tree.7z"); File.WriteAllText(output, "verified archive bytes");
                using var workspace = new CompressionUpdateWorkspace(output, _ => { });
                var snapshot = await CompressionSourceSnapshot.CopyAsync(source,
                    Path.Combine(Path.GetDirectoryName(workspace.OutputPath)!, "inputs"), CancellationToken.None);
                using var cancellation = new CancellationTokenSource();
                var injected = false;
                var warnings = new List<string>();
                var guard = new CompressionPostProcessGuard(source, output, snapshot, warnings.Add, message =>
                {
                    if (!injected && message.StartsWith("来源删除成员完成：", StringComparison.Ordinal))
                    {
                        injected = true;
                        if (scenario == "cancel") cancellation.Cancel();
                        else if (scenario == "failure") throw new IOException("注入的中途删除错误");
                        else
                        {
                            var quarantine = Directory.EnumerateDirectories(fixture, ".batchcompress-source-*").Single();
                            File.WriteAllText(Path.Combine(quarantine, "tree", "external.txt"), "concurrent external data");
                        }
                    }
                });
                await guard.CaptureOutputsAsync(output, CancellationToken.None);
                var request = new PostProcessRequest(PostProcessMode.Delete, [source], "processed", "source",
                    PostProcessItemKind.CompressionSource, false) { Guard = guard };
                if (scenario == "cancel")
                    AssertThrows<OperationCanceledException>(() => new PostProcessService().Apply(request, cancellation.Token));
                else
                    AssertEqual(1, new PostProcessService().Apply(request).Count);

                AssertEqual("first source member", File.ReadAllText(Path.Combine(source, "a.txt")));
                AssertEqual("second source member", File.ReadAllText(Path.Combine(source, "longer-name.txt")));
                Assert(File.Exists(output), "后处理回滚不得移除已发布归档");
                if (scenario == "external-addition")
                {
                    var quarantine = Directory.EnumerateDirectories(fixture, ".batchcompress-source-*").Single();
                    var preserved = Directory.EnumerateFiles(quarantine, "external.txt", SearchOption.AllDirectories).Single();
                    AssertEqual("concurrent external data", File.ReadAllText(preserved));
                    workspace.Dispose();
                    Assert(Directory.Exists(snapshot.Path), "隔离区仍待核查时不得清理冻结副本");
                    File.Delete(preserved);
                    CompressionWorkspaceRegistration.Recover(output, _ => { }, null, CancellationToken.None);
                }
                var remainingQuarantines = Directory.EnumerateDirectories(fixture, ".batchcompress-source-*").ToArray();
                Assert(remainingQuarantines.Length == 0,
                    $"{scenario}：来源恢复或安全回收后应清理隔离目录；残留：{string.Join("；", remainingQuarantines.SelectMany(Directory.EnumerateFileSystemEntries))}；警告：{string.Join("；", warnings)}");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // 真实引擎写入的内部权限流只服务于归档。即使最后一个成员已删除也要可逆。
    private static async Task TestFullDataPostProcessRollback()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) throw new TestSkippedException("需支持完整数据的系统");
        var root = CreateBoundaryRoot();
        try
        {
            var source = Path.Combine(root, "tree");
            var empty = Path.Combine(source, "empty");
            Directory.CreateDirectory(empty);
            var file = Path.Combine(source, "member.txt");
            File.WriteAllText(file, "恢复主数据");
            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(file + ":user-stream", "文件扩展数据");
                File.WriteAllText(empty + ":dir-stream", "目录扩展数据");
            }
            else
            {
                LinuxFullMetadata.SetTestAttribute(file, "user.test", [0, 1, 255]);
                LinuxFullMetadata.SetTestAttribute(empty, "user.test", [2, 3]);
            }
            var paths = new[] { source, empty, file };
            var fingerprints = await Task.WhenAll(paths.Select(path => FullDataFingerprint.ReadAsync(path, CancellationToken.None)));
            var metadata = paths.Select(FileSafetyMetadata.Read).ToArray();
            using var cancellation = new CancellationTokenSource();
            var log = new List<string>();
            var service = new BatchOperationService(new SevenZipArchiveEngine(), new TestSystemIntegration(), new ActionLogger(message =>
            {
                log.Add(message);
                if (message == "来源删除成员完成：") cancellation.Cancel();
            }));
            var output = Path.Combine(root, "out");
            var format = OperatingSystem.IsWindows() ? "wim" : "tar";
            await AssertThrowsAsync<OperationCanceledException>(service.BatchCompressAsync([source], new()
            {
                OutputPath = output, Extension = format, PreserveFullData = true, TestArchive = true,
                ExistingFileMode = ExistingFileMode.Overwrite, DeleteSourceAfter = true
            }, new SnapshotProgress([]), cancellation.Token));
            Assert(File.Exists(file), "扩展数据回滚未恢复主文件。" + string.Join(Environment.NewLine, log.TakeLast(12)));
            AssertEqual("恢复主数据", File.ReadAllText(file));
            for (var i = 0; i < paths.Length; i++)
            {
                AssertEqual(fingerprints[i], await FullDataFingerprint.ReadAsync(paths[i], CancellationToken.None));
                AssertEqual(metadata[i], FileSafetyMetadata.Read(paths[i]));
                if (OperatingSystem.IsWindows()) WindowsArchiveSecurityMetadata.EnsureNoReservedStream(paths[i]);
            }
            Assert(File.Exists(Path.Combine(output, "tree." + format)), "回滚不应移除已发布归档");
            Assert(!Directory.EnumerateDirectories(root, ".batchcompress-*", SearchOption.AllDirectories).Any(), "完整回滚不得遗留工作区");
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestProtectedExtractionGroupRollback()
    {
        var root = CreateBoundaryRoot();
        try
        {
            foreach (var scenario in new[] { "cancel-delete", "cancel-last-delete", "cancel-move", "move-conflict", "move-changed" })
            {
                var mode = scenario.Contains("move", StringComparison.Ordinal) ? PostProcessMode.Move : PostProcessMode.Delete;
                var fixture = Path.Combine(root, scenario); Directory.CreateDirectory(fixture);
                var first = Path.Combine(fixture, "archive.7z.001");
                var second = Path.Combine(fixture, "archive.7z.002");
                File.WriteAllText(first, "first archive volume");
                File.WriteAllText(second, "second archive volume");
                var output = Path.Combine(fixture, "extracted"); Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, "result.txt"), "verified extraction output");
                var proof = await ExtractionContentProof.CaptureAsync(output, CancellationToken.None);
                using var workspace = new CompressionUpdateWorkspace(first, _ => { });
                var inputs = new List<(string Source, CompressionSourceSnapshot Snapshot)>();
                foreach (var source in new[] { first, second })
                    inputs.Add((source, await CompressionSourceSnapshot.CopyAsync(source,
                        Path.Combine(Path.GetDirectoryName(workspace.OutputPath)!, "inputs"), CancellationToken.None)));
                using var cancellation = new CancellationTokenSource();
                var processedFirst = Path.Combine(fixture, "processed", Path.GetFileName(first));
                var processedSecond = Path.Combine(fixture, "processed", Path.GetFileName(second));
                var processed = 0;
                var guard = new ExtractionPostProcessGuard(output, proof, relative => Path.Combine(output, relative), inputs,
                    _ => { }, message =>
                    {
                        var completed = mode == PostProcessMode.Delete
                            ? message.StartsWith("解压来源卷删除完成：", StringComparison.Ordinal)
                            : message.StartsWith("解压来源卷已移动：", StringComparison.Ordinal);
                        if (!completed || ++processed != (scenario == "cancel-last-delete" ? 2 : 1)) return;
                        if (scenario == "move-conflict") File.WriteAllText(processedSecond, "external conflict");
                        else
                        {
                            if (scenario == "move-changed") File.WriteAllText(processedFirst, "external update");
                            cancellation.Cancel();
                        }
                    });
                var request = new PostProcessRequest(mode, [first, second], "processed", "archive",
                    PostProcessItemKind.DecompressionArchive, true) { Guard = guard };
                if (scenario == "move-conflict") AssertEqual(1, new PostProcessService().Apply(request).Count);
                else AssertThrows<OperationCanceledException>(() => new PostProcessService().Apply(request, cancellation.Token));

                AssertEqual("first archive volume", File.ReadAllText(first));
                AssertEqual("second archive volume", File.ReadAllText(second));
                AssertEqual("verified extraction output", File.ReadAllText(Path.Combine(output, "result.txt")));
                Assert(!Directory.EnumerateDirectories(fixture, ".batchcompress-source-*").Any(), "卷组回滚后应清理隔离目录");
                if (scenario == "move-changed") AssertEqual("external update", File.ReadAllText(processedFirst));
                else Assert(!File.Exists(processedFirst), "回滚后不得遗留已移动的首卷");
                if (scenario == "move-conflict") AssertEqual("external conflict", File.ReadAllText(processedSecond));
                else Assert(!File.Exists(processedSecond), "回滚后不得遗留已移动的次卷");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestVolumeGroupCommitCrash()
    {
        var root = CreateBoundaryRoot();
        try
        {
            foreach (var stage in new[] { "volumes-deleting", "volumes-committed" })
            {
                var fixture = Directory.CreateDirectory(Path.Combine(root, stage)).FullName;
                await RunBoundaryChild("--exercise-workspace-crash", fixture, stage);
                var first = Path.Combine(fixture, "data.7z.001");
                var second = Path.Combine(fixture, "data.7z.002");
                Assert(!File.Exists(first) && !File.Exists(second), "崩溃时两卷均已隔离");
                AssertEqual(2, Directory.EnumerateDirectories(fixture, ".batchcompress-source-*").Count());
                CompressionWorkspaceRegistration.Recover(first, _ => { }, null, CancellationToken.None);
                if (stage == "volumes-deleting")
                {
                    AssertEqual("volume 1", File.ReadAllText(first));
                    AssertEqual("volume 2", File.ReadAllText(second));
                }
                else Assert(!File.Exists(first) && !File.Exists(second), "已整组提交时不得复活已删除的归档卷");
                AssertEqual("output", File.ReadAllText(Path.Combine(fixture, "out", "member")));
                Assert(!Directory.EnumerateDirectories(fixture, ".batchcompress-*").Any(), "分卷恢复应收回全部工作区");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestPartialSourceWorkspaceRecovery()
    {
        var root = CreateBoundaryRoot();
        try
        {
            await RunBoundaryChild("--exercise-workspace-crash", root, "partial");
            var source = Path.Combine(root, "tree");
            var output = Path.Combine(root, "out", "tree.7z");
            var updateWorkspace = Directory.EnumerateDirectories(Path.GetDirectoryName(output)!, ".batchcompress-update-*").Single();
            var quarantine = Directory.EnumerateDirectories(root, ".batchcompress-source-*").Single();
            AssertEqual(1, Directory.GetFiles(Path.Combine(quarantine, "tree")).Length);
            var management = new RecoveryManagementService();
            var pending = (await management.ScanAsync(root)).Single(r => r.Workspace == updateWorkspace);
            var blocked = await management.RestoreAsync(pending);
            AssertEqual(RecoveryOutcome.Blocked, blocked.Outcome);
            Assert(Directory.Exists(updateWorkspace), "单独选择冻结工作区也不能提前清掉它");
            CompressionWorkspaceRegistration.Recover(output, _ => { }, null, CancellationToken.None);
            CompressionWorkspaceRegistration.Recover(output, _ => { }, null, CancellationToken.None);
            AssertEqual("first member", File.ReadAllText(Path.Combine(source, "a.txt")));
            AssertEqual("second member", File.ReadAllText(Path.Combine(source, "b.txt")));
            Assert(!Directory.Exists(quarantine), "恢复应清理部分隔离目录");
            Assert(!Directory.Exists(updateWorkspace), "来源恢复完成后才可清理冻结副本工作区");
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestRecoveryDoesNotOverwriteOrTrustAlteredCopy()
    {
        var root = CreateBoundaryRoot();
        try
        {
            await RunBoundaryChild("--exercise-workspace-crash", root, "partial");
            var source = Path.Combine(root, "tree");
            var output = Path.Combine(root, "out", "tree.7z");
            var workspace = Directory.EnumerateDirectories(Path.GetDirectoryName(output)!, ".batchcompress-update-*").Single();
            var frozen = Path.Combine(workspace, "inputs", "tree", "a.txt");
            var messages = new List<string>();
            void Retry() => CompressionWorkspaceRegistration.Recover(output, messages.Add, null, CancellationToken.None);
            File.WriteAllText(source, "外部新文件");
            Retry();
            AssertEqual("外部新文件", File.ReadAllText(source));
            Assert(File.Exists(frozen), "原路径被占后应保留冻结副本");
            File.Delete(source);

            // 同长度且原修改时间不变，必须依据冻结时的内容摘要拒绝恢复。
            var stamp = File.GetLastWriteTimeUtc(frozen);
            File.WriteAllText(frozen, "wrong member");
            File.SetLastWriteTimeUtc(frozen, stamp);
            Retry();
            Assert(!Directory.Exists(source) && File.Exists(frozen), "不得发布被改写的冻结树");
            Assert(messages.Any(message => message.Contains("原始清单不符", StringComparison.Ordinal)), "应记录副本损坏原因");
            Assert(!Directory.EnumerateDirectories(root, ".batchcompress-update-*").Any(), "失败重试应回收本次恢复暂存区");
            File.WriteAllText(frozen, "first member");
            File.SetLastWriteTimeUtc(frozen, stamp);
            Retry();
            AssertEqual("first member", File.ReadAllText(Path.Combine(source, "a.txt")));
            AssertEqual("second member", File.ReadAllText(Path.Combine(source, "b.txt")));
            Assert(!Directory.Exists(workspace), "解除冲突后应可重试并清理");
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

            CompressionSourceSnapshot.DeleteTree(workspace);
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
        if (kind is "repair-copy" or "repair-moved")
        {
            // 复制到一半、或首项已移进隔离区后真实退出，不执行暂存与租约的释放逻辑。
            var prefix = kind == "repair-copy" ? "来源恢复复制进度：" : "来源恢复补齐完成：";
            CompressionWorkspaceRegistration.Recover(Path.Combine(root, "out", "tree.7z"), message =>
            {
                if (message.StartsWith(prefix, StringComparison.Ordinal)) Environment.Exit(0);
            }, null, CancellationToken.None);
            return 5;
        }
        if (kind is "volumes-deleting" or "volumes-committed")
        {
            var first = Path.Combine(root, "data.7z.001");
            var second = Path.Combine(root, "data.7z.002");
            File.WriteAllText(first, "volume 1");
            File.WriteAllText(second, "volume 2");
            var output = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            File.WriteAllText(Path.Combine(output, "member"), "output");
            var proof = ExtractionContentProof.CaptureAsync(output, CancellationToken.None).GetAwaiter().GetResult();
            using var workspace = new CompressionUpdateWorkspace(first, _ => { });
            var parent = Path.Combine(Path.GetDirectoryName(workspace.OutputPath)!, "inputs");
            var inputs = new[] { first, second }.Select(path => (path,
                CompressionSourceSnapshot.CopyAsync(path, parent, CancellationToken.None).GetAwaiter().GetResult())).ToArray();
            void StopAtBoundary(string message)
            {
                var prefix = kind == "volumes-deleting" ? "解压来源卷删除完成：" : "解压后处理已验证输入组与最终输出：";
                if (message.StartsWith(prefix, StringComparison.Ordinal)) Environment.Exit(0);
            }
            var guard = new ExtractionPostProcessGuard(output, proof, path => Path.Combine(output, path), inputs,
                StopAtBoundary, StopAtBoundary);
            guard.Apply(new(PostProcessMode.Delete, [first, second], "done", "archive",
                PostProcessItemKind.DecompressionArchive, true), CancellationToken.None);
            return 5;
        }
        if (kind == "partial")
        {
            // 使用真实受保护删除，首个文件删除后直接退出子进程，跳过所有 finally。
            var tree = Path.Combine(root, "tree"); Directory.CreateDirectory(tree);
            File.WriteAllText(Path.Combine(tree, "a.txt"), "first member");
            File.WriteAllText(Path.Combine(tree, "b.txt"), "second member");
            var output = Path.Combine(root, "out", "tree.7z");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, "verified archive bytes");
            using var workspace = new CompressionUpdateWorkspace(output, _ => { });
            var snapshot = CompressionSourceSnapshot.CopyAsync(tree,
                Path.Combine(Path.GetDirectoryName(workspace.OutputPath)!, "inputs"), CancellationToken.None).GetAwaiter().GetResult();
            var guard = new CompressionPostProcessGuard(tree, output, snapshot, Console.Error.WriteLine, message =>
            {
                if (message.StartsWith("来源删除成员完成：", StringComparison.Ordinal)) Environment.Exit(0);
            });
            guard.CaptureOutputsAsync(output, CancellationToken.None).GetAwaiter().GetResult();
            guard.Apply(new(PostProcessMode.Delete, [tree], "done", "tree", PostProcessItemKind.CompressionSource, false), CancellationToken.None);
            return 5;
        }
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
