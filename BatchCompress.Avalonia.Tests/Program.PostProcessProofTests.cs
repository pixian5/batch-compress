using System.Text.Json.Nodes;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Core.Services.Pipeline;

internal static partial class Program
{
    // GPT-6：真实工具加确定性结果屏障，同时验证输入版本、发布内容和后处理资格。
    private static async Task TestExtractionPostProcessContentProof()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var seven = new SevenZipArchiveEngine();
            if (!await seven.IsAvailableAsync()) throw new TestSkippedException("缺少真实7-Zip");
            var rar = new RarArchiveEngine();
            foreach (var format in new[] { "7z", "zip", "rar", "tar", "gz", "bz2", "xz", "wim" })
            {
                IArchiveEngine engine = format == "rar" ? rar : seven;
                if (!await engine.IsAvailableAsync()) { SkipCheck("缺少RAR，其余格式继续"); continue; }
                foreach (var mode in new[] { ExistingFileMode.Skip, ExistingFileMode.Update, ExistingFileMode.Overwrite })
                foreach (var same in new[] { false, true })
                foreach (var move in new[] { false, true })
                {
                    var fixture = Path.Combine(root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(fixture);
                    var source = Path.Combine(fixture, "item.txt"); File.WriteAllText(source, "archived payload");
                    File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddDays(-3));
                    var archive = Path.Combine(fixture, "item.txt." + format);
                    var created = await engine.CompressAsync(source, archive, new() { ArchiveFormat = format, TestArchive = true });
                    Assert(created.Success, $"真实{format}准备归档失败：{created.ErrorMessage}");
                    var output = Path.Combine(fixture, "out"); Directory.CreateDirectory(output);
                    var target = Path.Combine(output, "item.txt");
                    File.WriteAllText(target, same ? "archived payload" : "different output");
                    File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddDays(2));
                    var progress = new List<OperationProgressInfo>();
                    await new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync([new() { FilePath = archive }],
                        new() { OutputPath = output, Extension = format, ExistingFileMode = mode, DeleteSourceAfter = !move, MoveSourceAfter = move },
                        new SnapshotProgress(progress), CancellationToken.None);
                    var complete = same || mode == ExistingFileMode.Overwrite;
                    Assert(progress.Last().SuccessCount == 1, $"{format}/{mode}/{same}/{move}提取失败：{progress.Last().Message}");
                    Assert(progress.Last().PostProcessFailCount == (complete ? 0 : 1),
                        $"{format}/{mode}/{same}/{move}后处理资格错误：{progress.Last().Message}");
                    AssertEqual(!complete, File.Exists(archive));
                    AssertEqual(complete ? "archived payload" : "different output", File.ReadAllText(target));
                    if (complete && move)
                        Assert(File.Exists(Path.Combine(fixture, "【已解压】", Path.GetFileName(archive))), "来源应移至已解压目录");
                }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestExtractionPostProcessChangedPaths()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var engine = new SevenZipArchiveEngine();
            if (!await engine.IsAvailableAsync()) throw new TestSkippedException("缺少真实7-Zip");
            foreach (var scenario in new[] { "replace", "same-size-time", "missing-output", "changed-output", "cancel", "unchanged" })
            foreach (var move in new[] { false, true })
            {
                var fixture = Path.Combine(root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(fixture);
                var source = Path.Combine(fixture, "item.txt"); File.WriteAllText(source, "archive payload");
                var archive = Path.Combine(fixture, "item.7z");
                Assert((await engine.CompressAsync(source, archive, new() { ArchiveFormat = "7z", TestArchive = true })).Success, "准备归档失败");
                var time = File.GetLastWriteTimeUtc(archive);
                var output = Path.Combine(fixture, "out");
                var snapshots = new List<OperationProgressInfo>();
                using var cancellation = new CancellationTokenSource();
                var applied = false;
                var operation = new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync([new() { FilePath = archive }],
                    new() { OutputPath = output, Extension = "7z", ExistingFileMode = ExistingFileMode.Overwrite,
                        DeleteSourceAfter = !move, MoveSourceAfter = move }, new TransactionProgress(info =>
                    {
                        if (info.IsCommandOutput && !applied)
                        {
                            applied = true;
                            if (scenario == "replace") { File.Delete(archive); File.WriteAllText(archive, "replacement archive"); }
                            if (scenario == "same-size-time")
                            {
                                var bytes = File.ReadAllBytes(archive); bytes[0] ^= 127;
                                File.WriteAllBytes(archive, bytes); File.SetLastWriteTimeUtc(archive, time);
                            }
                            if (scenario == "missing-output") File.Delete(Path.Combine(output, "item.txt"));
                            if (scenario == "changed-output") File.WriteAllText(Path.Combine(output, "item.txt"), "external output");
                            if (scenario == "cancel") cancellation.Cancel();
                        }
                        snapshots.Add(info);
                    }), cancellation.Token);
                if (scenario == "cancel") await AssertThrowsAsync<OperationCanceledException>(operation);
                else
                {
                    await operation;
                    AssertEqual(1, snapshots.Last().SuccessCount);
                    AssertEqual(scenario == "unchanged" ? 0 : 1, snapshots.Last().PostProcessFailCount);
                }
                AssertEqual(scenario != "unchanged", File.Exists(archive));
                if (scenario == "replace") AssertEqual("replacement archive", File.ReadAllText(archive));
                Assert(!Directory.EnumerateDirectories(fixture, ".batchcompress-source-*").Any(), "隔离来源应归还或完成");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestSourceMetadataAndAlternateStreams()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var engine = new SevenZipArchiveEngine();
            if (!await engine.IsAvailableAsync()) throw new TestSkippedException("缺少真实7-Zip");
            foreach (var scenario in new[] { "time", "attributes", "stream-before", "stream-after" })
            {
                if (!OperatingSystem.IsWindows() && scenario.StartsWith("stream", StringComparison.Ordinal)) continue;
                var fixture = Path.Combine(root, scenario); Directory.CreateDirectory(fixture);
                var source = Path.Combine(fixture, "item.txt"); File.WriteAllText(source, "payload");
                if (scenario == "stream-before") File.WriteAllText(source + ":user-data", "unarchived stream");
                var changed = false;
                var progress = new List<OperationProgressInfo>();
                await new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync([source],
                    new() { OutputPath = Path.Combine(fixture, "out"), Extension = "7z", DeleteSourceAfter = true, TestArchive = true },
                    new TransactionProgress(info =>
                    {
                        if (info.IsCommandOutput && !changed)
                        {
                            changed = true;
                            if (scenario == "time") File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddDays(5));
                            if (scenario == "attributes") File.SetAttributes(source, File.GetAttributes(source) ^ FileAttributes.ReadOnly);
                            if (scenario == "stream-after") File.WriteAllText(source + ":user-data", "new stream");
                        }
                        progress.Add(info);
                    }), CancellationToken.None);
                Assert(File.Exists(source), "元数据变化或备用流必须保留来源：" + scenario);
                Assert(progress.Last().FailCount + progress.Last().PostProcessFailCount > 0, "必须报告保护原因");
                if (scenario.StartsWith("stream", StringComparison.Ordinal)) Assert(File.ReadAllText(source + ":user-data").Contains("stream"), "备用流应保留");
                File.SetAttributes(source, FileAttributes.Normal);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestRecoverySelectionAndValidation()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var service = new RecoveryManagementService();
            var output = Path.Combine(root, "item.7z");
            var workspace = Path.Combine(root, ".batchcompress-update-" + Guid.NewGuid().ToString("N"));
            using (var registration = new CompressionWorkspaceRegistration(output, workspace)) Directory.CreateDirectory(workspace);
            var selected = (await service.ScanAsync(root)).Single(item => item.Workspace == workspace);
            var changed = Path.Combine(root, ".batchcompress-update-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(changed);
            var data = JsonNode.Parse(File.ReadAllText(selected.Reference))!; data["Workspace"] = changed;
            File.WriteAllText(selected.Reference, data.ToJsonString());
            await AssertThrowsAsync<IOException>(service.RestoreAsync(selected));
            Assert(Directory.Exists(changed) && Directory.Exists(workspace), "记录变化不能回收任一目录");
            File.Delete(selected.Reference); File.Delete(selected.Reference + ".lock");
            var journal = output + CompressionOutputTransaction.JournalSuffix;
            File.WriteAllText(journal, """{"OutputName":"item.7z","State":"invalid","OriginalNames":[]}""");
            var invalid = (await service.ScanAsync(root)).Single(item => item.Reference == journal);
            Assert(!invalid.Valid && !invalid.CanRestore, "非法状态必须只读");
            await AssertThrowsAsync<IOException>(service.RestoreAsync(invalid));
            File.Delete(journal);

            var source = Path.Combine(root, "source.txt"); File.WriteAllText(source, "occupied");
            var quarantine = Path.Combine(root, ".batchcompress-source-" + Guid.NewGuid().ToString("N"));
            using (var registration = new CompressionWorkspaceRegistration(output, quarantine, originalSource: source))
            {
                Directory.CreateDirectory(quarantine); File.WriteAllText(Path.Combine(quarantine, "source.txt"), "preserved");
            }
            var pending = (await service.ScanAsync(root)).Single(item => item.Workspace == quarantine);
            var blocked = await service.RestoreAsync(pending);
            AssertEqual(RecoveryOutcome.Blocked, blocked.Outcome);
            AssertEqual("occupied", File.ReadAllText(source));
            File.Delete(source);
            var complete = await service.RestoreAsync((await service.ScanAsync(root)).Single(item => item.Reference == pending.Reference));
            AssertEqual(RecoveryOutcome.Completed, complete.Outcome);
            AssertEqual("preserved", File.ReadAllText(source));
            await AssertThrowsAsync<IOException>(service.RestoreAsync(pending));
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            await AssertThrowsAsync<OperationCanceledException>(service.ScanAsync(root, cancelled.Token));
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestExtractionDirectoryVolumesAndConcurrency()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var engine = new SevenZipArchiveEngine();
            if (!await engine.IsAvailableAsync()) throw new TestSkippedException("缺少真实7-Zip");
            foreach (var move in new[] { false, true })
            foreach (var changedVolume in new[] { false, true })
            {
                var fixture = Path.Combine(root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(fixture);
                var tree = Path.Combine(fixture, "tree"); Directory.CreateDirectory(Path.Combine(tree, "empty"));
                File.WriteAllBytes(Path.Combine(tree, "payload.bin"), Enumerable.Range(0, 10000).Select(i => (byte)(i % 251)).ToArray());
                var archive = Path.Combine(fixture, "tree.7z");
                var result = await engine.CompressAsync(tree, archive, new()
                { ArchiveFormat = "7z", TestArchive = true, VolumeSize = "100", CompressionLevel = CompressionLevel.Store });
                Assert(result.Success, "分卷准备失败");
                var volumes = ArchiveVolumeResolver.ResolveOutputFiles(archive);
                Assert(volumes.Count > 2, "需要真实多卷夹具");
                var output = Path.Combine(fixture, "out"); Directory.CreateDirectory(Path.Combine(output, "tree"));
                var snapshots = new List<OperationProgressInfo>();
                var applied = false;
                await new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync(
                    [new() { FilePath = volumes[0] }],
                    new() { OutputPath = output, Extension = "7z", ExistingFileMode = ExistingFileMode.Overwrite,
                        DeleteSourceAfter = !move, MoveSourceAfter = move },
                    new TransactionProgress(info =>
                    {
                        if (info.IsCommandOutput && !applied && changedVolume)
                        { applied = true; File.WriteAllText(volumes[^1], "replaced volume"); }
                        snapshots.Add(info);
                    }), CancellationToken.None);
                AssertEqual(changedVolume ? 1 : 0, snapshots.Last().PostProcessFailCount);
                Assert(volumes.All(path => File.Exists(path) == changedVolume), "应整组验证后处理，变化时保留全部卷");
                Assert(Directory.Exists(Path.Combine(output, "tree", "empty")), "空目录应保留");
                AssertEqual(10000L, new FileInfo(Path.Combine(output, "tree", "payload.bin")).Length);
            }

            var concurrent = Path.Combine(root, "concurrent"); Directory.CreateDirectory(concurrent);
            var entries = new List<FileEntry>();
            foreach (var index in Enumerable.Range(0, 3))
            {
                var source = Path.Combine(concurrent, $"file-{index}.txt"); File.WriteAllText(source, "payload-" + index);
                var archive = source + ".7z";
                Assert((await engine.CompressAsync(source, archive, new() { ArchiveFormat = "7z" })).Success, "并发准备失败");
                entries.Add(new() { FilePath = archive });
            }
            var progress = new List<OperationProgressInfo>();
            await new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync(entries,
                new() { OutputPath = Path.Combine(concurrent, "out"), Extension = "7z", ExistingFileMode = ExistingFileMode.Overwrite,
                    MaxConcurrency = 3, DeleteSourceAfter = true }, new SnapshotProgress(progress), CancellationToken.None);
            AssertEqual(3, progress.Last().SuccessCount); AssertEqual(0, progress.Last().PostProcessFailCount);
            Assert(entries.All(entry => !File.Exists(entry.FilePath)), "并发来源均应安全删除");
        }
        finally { Directory.Delete(root, true); }
    }

    private static Task TestRecoveryCopyCancellationRetry()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var output = Path.Combine(root, "archive.7z");
            File.WriteAllBytes(output, Enumerable.Repeat((byte)79, 400000).ToArray());
            var staging = Path.Combine(root, ".batchcompress-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging); File.WriteAllText(Path.Combine(staging, "archive.7z"), "new");
            using (var transaction = new CompressionOutputTransaction(output, [output]))
                transaction.Begin(outputs: ["archive.7z"], stagingDirectory: staging);
            using var cancellation = new CancellationTokenSource();
            AssertThrows<OperationCanceledException>(() => CompressionOutputTransaction.Recover(
                output + CompressionOutputTransaction.JournalSuffix, new HashSet<string>(), token: cancellation.Token,
                trace: message => { if (message.StartsWith("恢复副本复制进度：", StringComparison.Ordinal)) cancellation.Cancel(); }));
            Assert(!File.Exists(output), "取消不能发布半份恢复文件");
            Assert(File.Exists(output + OutputBackupRecovery.BackupSuffix), "取消应保留旧备份");
            Assert(CompressionOutputTransaction.Recover(output + CompressionOutputTransaction.JournalSuffix, new HashSet<string>()), "取消后恢复可重试");
            AssertEqual(400000L, new FileInfo(output).Length);
            Assert(File.ReadAllBytes(output).All(value => value == 79), "重试恢复内容应完整");
            return Task.CompletedTask;
        }
        finally { Directory.Delete(root, true); }
    }
}
