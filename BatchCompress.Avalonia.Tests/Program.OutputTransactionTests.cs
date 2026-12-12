using System.Text.Json;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Core.Services.Pipeline;
using BatchCompress.Avalonia.ViewModels;

// GPT-6, 2026-12-12：以受控交错验证真实文件副作用和事件归属，防止单项测试遗漏组合数据丢失场景。
internal static partial class Program
{
    private static async Task TestConcurrentExtractionTransactionsAndIdentity()
    {
        var root = Path.Combine(Path.GetTempPath(), $"bc-extract-transaction-{Guid.NewGuid():N}");
        var output = Path.Combine(root, "out");
        Directory.CreateDirectory(output);
        var good = Path.Combine(root, "good.7z");
        var bad = Path.Combine(root, "bad.7z");
        File.WriteAllText(good, "source");
        File.WriteAllText(bad, "source");
        File.WriteAllText(Path.Combine(output, "existing.txt"), "original");
        var engine = new InterleavedTransactionEngine();
        var collector = new BatchReportCollector();
        var retry = new FailedItemRetryList();
        var snapshots = new List<OperationProgressInfo>();
        using var json = new StringWriter();
        var writer = new NdjsonOutputWriter(json);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync(
                [new FileEntry { FilePath = good }, new FileEntry { FilePath = bad }],
                new BatchOperationOptions
                {
                    OutputPath = output, Extension = "7z", MaxConcurrency = 2,
                    DeleteSourceAfter = true, ExistingFileMode = ExistingFileMode.Overwrite
                }, new TransactionProgress(info =>
                {
                    snapshots.Add(info);
                    collector.Report(info);
                    writer.Report(info);
                    retry.Record(info);
                    if (info.SuccessCount == 1) engine.SuccessReported.TrySetResult();
                }), timeout.Token);

            AssertEqual("good result", File.ReadAllText(Path.Combine(output, "good.txt")));
            AssertEqual("original", File.ReadAllText(Path.Combine(output, "existing.txt")));
            Assert(!File.Exists(Path.Combine(output, "partial.txt")), "失败任务残片不能提交到共享目录");
            Assert(!File.Exists(good) && File.Exists(bad), "成功归档后处理与失败归档保留应互不干扰");
            AssertEqual(2, collector.Entries.Count);
            AssertEqual("good.7z", collector.Entries.Single(entry => entry.Status == "success").Source);
            AssertEqual("bad.7z", collector.Entries.Single(entry => entry.Status == "failed").Source);
            AssertEqual(bad, retry.GetFailedPaths().Single());
            Assert(snapshots.Where(info => info.IsCommandOutput && info.Message.Contains("good output"))
                .All(info => info.CurrentSourcePath == good), "并发命令输出必须归属真实任务");
            var events = json.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonDocument.Parse(line)).ToArray();
            try
            {
                Assert(events.Any(doc => doc.RootElement.GetProperty("type").GetString() == "item" &&
                    doc.RootElement.GetProperty("status").GetString() == "success" &&
                    doc.RootElement.GetProperty("source").GetString() == "good.7z"), "NDJSON 成功项必须绑定正确来源");
            }
            finally { foreach (var doc in events) doc.Dispose(); }
            Assert(!Directory.EnumerateDirectories(root, ".batchcompress-extract-*").Any(), "任务结束应清理私有暂存目录");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task TestExtractionPreservesOverwrittenContentAndCommitRollback()
    {
        var root = Path.Combine(Path.GetTempPath(), $"bc-extract-preserve-{Guid.NewGuid():N}");
        var output = Path.Combine(root, "out");
        Directory.CreateDirectory(output);
        var archive = Path.Combine(root, "archive.7z");
        File.WriteAllText(archive, "source");
        var existing = Path.Combine(output, "a.txt");
        File.WriteAllText(existing, "original");
        try
        {
            foreach (var failureMode in new[] { "result", "exception", "cancel", "commit" })
            {
                Directory.CreateDirectory(Path.Combine(output, "z.txt"));
                var snapshots = new List<OperationProgressInfo>();
                using var cts = new CancellationTokenSource();
                var operation = new BatchOperationService(new TransactionFixtureEngine(failureMode, cts), new TestSystemIntegration())
                    .BatchDecompressAsync([new FileEntry { FilePath = archive }], new BatchOperationOptions
                    {
                        OutputPath = output, Extension = "7z", DeleteSourceAfter = true,
                        ExistingFileMode = ExistingFileMode.Overwrite
                    }, new SnapshotProgress(snapshots), cts.Token);
                if (failureMode == "cancel")
                    await AssertThrowsAsync<OperationCanceledException>(operation);
                else
                {
                    await operation;
                    AssertEqual(1, snapshots.Last().FailCount);
                }
                AssertEqual("original", File.ReadAllText(existing));
                Assert(File.Exists(archive), $"{failureMode} 失败必须保留源归档");
                Assert(!File.Exists(Path.Combine(output, "new.txt")), "失败或取消应撤销本项所有新增文件");
                Assert(Directory.Exists(Path.Combine(output, "z.txt")), "提交冲突不得改动已有目录");
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task TestExtractionCommitExistingFilePolicies()
    {
        var root = Path.Combine(Path.GetTempPath(), $"bc-extract-policy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var archive = Path.Combine(root, "archive.7z");
        File.WriteAllText(archive, "source");
        try
        {
            foreach (var policy in new[] { "skip", "overwrite", "rename", "update-older", "update-newer" })
            {
                var output = Path.Combine(root, policy);
                Directory.CreateDirectory(output);
                var existing = Path.Combine(output, "a.txt");
                File.WriteAllText(existing, "original");
                File.SetLastWriteTimeUtc(existing, DateTime.UtcNow.AddDays(-2));
                var snapshots = new List<OperationProgressInfo>();
                var mode = policy == "skip" ? ExistingFileMode.Skip :
                    policy == "overwrite" ? ExistingFileMode.Overwrite : ExistingFileMode.Update;
                await new BatchOperationService(new TransactionFixtureEngine(policy), new TestSystemIntegration())
                    .BatchDecompressAsync([new FileEntry { FilePath = archive }], new BatchOperationOptions
                    {
                        OutputPath = output, Extension = "7z", ExistingFileMode = mode
                    }, new SnapshotProgress(snapshots), CancellationToken.None);
                AssertEqual(1, snapshots.Last().SuccessCount);
                AssertEqual(policy is "overwrite" or "update-newer" ? "replacement" : "original", File.ReadAllText(existing));
                AssertEqual("new result", File.ReadAllText(Path.Combine(output, "new.txt")));
                if (policy == "rename") AssertEqual("replacement", File.ReadAllText(Path.Combine(output, "a_1.txt")));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task TestInterruptedArchiveReplacementRecovery()
    {
        var root = Path.Combine(Path.GetTempPath(), $"bc-replace-recovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            // 旧版未记录事务：不依据时间戳丢弃旧副本，新残片也隔离保留。
            var legacy = Path.Combine(root, "legacy.7z");
            File.WriteAllText(legacy + OutputBackupRecovery.BackupSuffix, "old complete");
            File.SetLastWriteTimeUtc(legacy + OutputBackupRecovery.BackupSuffix, DateTime.UtcNow.AddDays(-2));
            File.WriteAllText(legacy, "new partial");
            OutputBackupRecovery.RecoverDirectory(root);
            AssertEqual("old complete", File.ReadAllText(legacy));
            AssertEqual("new partial", File.ReadAllText(Directory.GetFiles(root, "legacy.7z.batchcompress-interrupted-*").Single()));

            // 新版整组事务：模拟引擎写出新组后崩溃，次序及分卷数与旧组不同。
            var output = Path.Combine(root, "parts.7z");
            var first = output + ".001";
            var second = output + ".002";
            File.WriteAllText(first, "old first");
            File.WriteAllText(second, "old second");
            using (var transaction = new CompressionOutputTransaction(output, [first, second]))
            {
                transaction.Begin();
                File.WriteAllText(first, "new partial");
                File.WriteAllText(output + ".003", "new third");
                // 存活事务持有租约时，另一个批次不得恢复正在写入的文件。
                OutputBackupRecovery.RecoverDirectory(root);
                AssertEqual("new partial", File.ReadAllText(first));
                Assert(File.Exists(first + OutputBackupRecovery.BackupSuffix), "活动事务备份不得被清理");
            }
            OutputBackupRecovery.RecoverDirectory(root);
            OutputBackupRecovery.RecoverDirectory(root);
            AssertEqual("old first", File.ReadAllText(first));
            AssertEqual("old second", File.ReadAllText(second));
            Assert(!File.Exists(output + ".003"), "恢复旧组时必须清理新归档多出的卷");
            Assert(!File.Exists(output + CompressionOutputTransaction.JournalSuffix), "回退完成应清理事务记录");

            // 已提交但清理前崩溃：按持久状态保留新归档，即使其修改时间更早。
            var committed = Path.Combine(root, "committed.7z");
            File.WriteAllText(committed, "new complete");
            File.SetLastWriteTimeUtc(committed, DateTime.UtcNow.AddDays(-3));
            File.WriteAllText(committed + OutputBackupRecovery.BackupSuffix, "old complete");
            File.WriteAllText(committed + CompressionOutputTransaction.JournalSuffix, JsonSerializer.Serialize(new
            {
                Version = 1, OutputName = "committed.7z", OriginalNames = new[] { "committed.7z" }, State = "committed"
            }));
            OutputBackupRecovery.RecoverDirectory(root);
            AssertEqual("new complete", File.ReadAllText(committed));
            Assert(!File.Exists(committed + OutputBackupRecovery.BackupSuffix), "已提交备份只需清理不能恢复");

            // 备份只移动一部分即中断：未移动文件仍是旧卷，不得在开始恢复时删除。
            var partial = Path.Combine(root, "partial.7z");
            File.WriteAllText(partial + ".001" + OutputBackupRecovery.BackupSuffix, "first old");
            File.WriteAllText(partial + ".002", "second old");
            File.WriteAllText(partial + CompressionOutputTransaction.JournalSuffix, JsonSerializer.Serialize(new
            {
                Version = 1, OutputName = "partial.7z", OriginalNames = new[] { "partial.7z.001", "partial.7z.002" }, State = "backing-up"
            }));
            OutputBackupRecovery.RecoverDirectory(root);
            AssertEqual("first old", File.ReadAllText(partial + ".001"));
            AssertEqual("second old", File.ReadAllText(partial + ".002"));

            var success = Path.Combine(root, "success.7z");
            File.WriteAllText(success, "old success");
            using (var transaction = new CompressionOutputTransaction(success, [success]))
            {
                transaction.Begin();
                File.WriteAllText(success, "new success");
                transaction.Commit();
            }
            OutputBackupRecovery.RecoverDirectory(root);
            AssertEqual("new success", File.ReadAllText(success));

            var conflictSource = Path.Combine(root, "active.txt");
            File.WriteAllText(conflictSource, "source");
            var conflictOutput = conflictSource + ".7z";
            File.WriteAllText(conflictOutput, "old protected archive");
            using (var transaction = new CompressionOutputTransaction(conflictOutput, [conflictOutput]))
            {
                transaction.Begin();
                var snapshots = new List<OperationProgressInfo>();
                await new BatchOperationService(new TestArchiveEngine(), new TestSystemIntegration()).BatchCompressAsync(
                    [conflictSource], new BatchOperationOptions
                    {
                        OutputPath = root, Extension = "7z", ExistingFileMode = ExistingFileMode.Overwrite,
                        DeleteSourceAfter = true
                    }, new SnapshotProgress(snapshots), CancellationToken.None);
                AssertEqual(1, snapshots.Last().FailCount);
                Assert(File.Exists(conflictSource), "占用同一输出的批次不能成功并删除来源");
                Assert(!File.Exists(conflictOutput), "另一个批次不得写入暂时空出的输出路径");
                transaction.Rollback();
            }
            AssertEqual("old protected archive", File.ReadAllText(conflictOutput));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class TransactionProgress(Action<OperationProgressInfo> action) : IProgress<OperationProgressInfo>
    {
        public void Report(OperationProgressInfo info) => action(info);
    }

    private sealed class InterleavedTransactionEngine : IArchiveEngine
    {
        private readonly TaskCompletionSource _badStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource SuccessReported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsAvailable() => true;
        public Task<ArchiveResult> CompressAsync(string input, string output, ArchiveOptions options, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async Task<ArchiveResult> ExtractAsync(string archivePath, string outputDir, ArchiveOptions options, CancellationToken cancellationToken = default)
        {
            if (Path.GetFileName(archivePath) == "good.7z")
            {
                await _badStarted.Task.WaitAsync(cancellationToken);
                options.OutputLineHandler?.Invoke(" 40%");
                File.WriteAllText(Path.Combine(outputDir, "good.txt"), "good result");
                return new ArchiveResult { Success = true, StandardOutput = "good output" };
            }
            File.WriteAllText(Path.Combine(outputDir, "partial.txt"), "partial");
            File.WriteAllText(Path.Combine(outputDir, "existing.txt"), "damaged");
            _badStarted.TrySetResult();
            await SuccessReported.Task.WaitAsync(cancellationToken);
            return new ArchiveResult { Success = false, ExitCode = 2, ErrorMessage = "simulated failure" };
        }
    }

    private sealed class TransactionFixtureEngine(string behavior, CancellationTokenSource? cancellation = null) : IArchiveEngine
    {
        public bool IsAvailable() => true;
        public Task<ArchiveResult> CompressAsync(string input, string output, ArchiveOptions options, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ArchiveResult> ExtractAsync(string archivePath, string outputDir, ArchiveOptions options, CancellationToken cancellationToken = default)
        {
            var replacement = Path.Combine(outputDir, "a.txt");
            File.WriteAllText(replacement, "replacement");
            File.SetLastWriteTimeUtc(replacement, DateTime.UtcNow.AddDays(behavior == "update-older" ? -4 : -1));
            File.WriteAllText(Path.Combine(outputDir, "new.txt"), "new result");
            if (behavior == "result") return Task.FromResult(new ArchiveResult { Success = false, ExitCode = 2 });
            if (behavior == "exception") throw new IOException("simulated engine exception");
            if (behavior == "cancel")
            {
                cancellation!.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }
            if (behavior == "commit") File.WriteAllText(Path.Combine(outputDir, "z.txt"), "directory conflict");
            return Task.FromResult(new ArchiveResult { Success = true, RenameConflictingExtractedFiles = behavior == "rename" });
        }
    }
}
