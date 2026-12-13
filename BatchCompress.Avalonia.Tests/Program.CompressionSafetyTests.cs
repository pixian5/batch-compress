using System.Diagnostics;
using System.Security.Cryptography;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Core.Services.Pipeline;

internal static partial class Program
{
    private static async Task TestCompressionOutputGroupProtection()
    {
        var root = Path.Combine(Path.GetTempPath(), "bc-compress-protect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var format in new[] { "7z", "rar", "zip" })
            foreach (var suffix in format == "rar" ? new[] { ".part1.rar", ".r00" } :
                format == "zip" ? new[] { ".zip.001", ".z01" } : new[] { ".7z.001" })
            foreach (var concurrency in new[] { 1, 2, 4 })
            foreach (var volume in new[] { false, true })
            {
                var directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                var source = Path.Combine(directory, "data");
                var victim = Path.Combine(directory, "data" + suffix);
                File.WriteAllText(source, "input");
                File.WriteAllText(victim, "protected source");
                var engine = new RecordingArchiveEngine();
                var progress = new List<OperationProgressInfo>();
                await new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync(
                    [source, victim], new BatchOperationOptions { Extension = format, OutputPath = directory,
                        MaxConcurrency = concurrency, VolumeSize = volume ? "1" : null, VolumeSizeUnit = "k",
                        ExistingFileMode = ExistingFileMode.Overwrite, DeleteSourceAfter = true },
                    new SnapshotProgress(progress), CancellationToken.None);
                AssertEqual(0, engine.CompressionCalls);
                Assert(progress.Last().FailCount > 0, "输出卷覆盖来源必须预检失败");
                AssertEqual("protected source", File.ReadAllText(victim));
                AssertEqual("input", File.ReadAllText(source));
            }

            var targetDirectory = Path.Combine(root, "target");
            Directory.CreateDirectory(targetDirectory);
            var input = Path.Combine(targetDirectory, "input.txt");
            var old = Path.Combine(targetDirectory, "input.txt.7z");
            var backup = old + OutputBackupRecovery.BackupSuffix;
            File.WriteAllText(input, "input");
            File.WriteAllText(backup, "source disguised as old backup");
            var protection = new ProtectedCompressionSources([input, backup]);
            AssertThrows<IOException>(() => OutputBackupRecovery.RecoverDirectory(targetDirectory, protection));
            AssertEqual("source disguised as old backup", File.ReadAllText(backup));
            if (!OperatingSystem.IsWindows())
            {
                var alias = Path.Combine(root, "alias");
                Directory.CreateSymbolicLink(alias, targetDirectory);
                var plan = BatchPreflightService.InspectCompression([input, Path.Combine(alias, Path.GetFileName(backup))],
                    new BatchOperationOptions { OutputPath = targetDirectory, Extension = "7z" });
                Assert(!plan.CanExecute, "输出经目录别名仍需保护来源");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestOverlappingCompressionPostProcess()
    {
        var root = Path.Combine(Path.GetTempPath(), "bc-overlap-" + Guid.NewGuid().ToString("N"));
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var child = Path.Combine(parent, "child.txt");
        File.WriteAllText(child, "child payload");
        try
        {
            foreach (var concurrency in new[] { 1, 2, 4 })
            foreach (var reversed in new[] { false, true })
            foreach (var move in new[] { false, true })
            {
                var sources = reversed ? new List<string> { child, parent } : [parent, child];
                var options = new BatchOperationOptions { Extension = "7z", OutputPath = Path.Combine(root, "out"),
                    MaxConcurrency = concurrency, MoveSourceAfter = move, DeleteSourceAfter = !move };
                var plan = BatchPreflightService.InspectCompression(sources, options);
                var preview = GuiPreflightService.InspectCompression(sources, options, 1, false);
                Assert(!plan.CanExecute && !preview.CanExecute, "父子来源后处理必须预检阻止");
                var engine = new RecordingArchiveEngine();
                await new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync(sources, options,
                    new SnapshotProgress([]), CancellationToken.None);
                AssertEqual(0, engine.CompressionCalls);
                AssertEqual("child payload", File.ReadAllText(child));
                Assert(!Directory.Exists(options.OutputPath), "危险批次必须零输出");
            }
            var ordinary = new BatchOperationOptions { Extension = "7z", OutputPath = Path.Combine(root, "ordinary") };
            Assert(BatchPreflightService.InspectCompression([parent, child], ordinary).CanExecute,
                "无删除移动时父子来源可分别归档");
        }
        finally { Directory.Delete(root, true); }
    }

    private static Task TestCompressionPreflightPreviewConsistency()
    {
        var root = Path.Combine(Path.GetTempPath(), "bc-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "Mixed.txt");
            File.WriteAllText(source, "source");
            var alias = Path.Combine(root, "mixed.txt");
            if (!File.Exists(alias)) File.WriteAllText(alias, "other source");
            var options = new BatchOperationOptions { OutputPath = Path.Combine(root, "out"), Extension = "7z" };
            foreach (var paths in new[] { new[] { source, alias }, new[] { source, source }, new[] { source } })
            {
                var actual = BatchPreflightService.InspectCompression(paths, options);
                var preview = GuiPreflightService.InspectCompression(paths, options, 1, false);
                AssertEqual(actual.CanExecute, preview.CanExecute);
                if (!actual.CanExecute) Assert(preview.IssueCount > 0, "预览必须报告真实执行的冲突");
            }
        }
        finally { Directory.Delete(root, true); }
        return Task.CompletedTask;
    }

    private static async Task TestCompressionUpdateTransactionSafety()
    {
        var root = Path.Combine(Path.GetTempPath(), "bc-update-safe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var phase in new[] { "failure", "exception", "cancel", "success", "publish-failure" })
            {
                var source = Path.Combine(root, phase + ".txt");
                File.WriteAllText(source, "input");
                var output = Path.Combine(root, phase);
                Directory.CreateDirectory(output);
                var old = Path.Combine(output, Path.GetFileName(source) + ".7z");
                File.WriteAllText(old, "original archive bytes");
                var hash = SHA256.HashData(File.ReadAllBytes(old));
                using var cts = new CancellationTokenSource();
                var engine = new UpdateSafetyEngine(old, phase, cts);
                var progress = new List<OperationProgressInfo>();
                var operation = new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync([source],
                    new BatchOperationOptions { Extension = "7z", OutputPath = output,
                        ExistingFileMode = ExistingFileMode.Update, DeleteSourceAfter = true },
                    new SnapshotProgress(progress), cts.Token);
                if (phase == "cancel") await AssertThrowsAsync<OperationCanceledException>(operation);
                else if (phase is "exception" or "publish-failure") await AssertThrowsAsync<IOException>(operation);
                else await operation;
                if (phase == "success")
                {
                    AssertEqual("updated archive bytes", File.ReadAllText(old));
                    Assert(File.Exists(source), "更新成功也不能证明全部来源收入，必须保留来源");
                    AssertEqual(1, progress.Last().PostProcessFailCount);
                }
                else
                {
                    Assert(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(old))), "更新任何失败阶段必须保留原包字节");
                    Assert(File.Exists(source), "失败必须保留来源");
                }
                Assert(!Directory.EnumerateDirectories(output, ".batchcompress-update-*").Any(), "更新副本应清理");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class UpdateSafetyEngine(string original, string phase, CancellationTokenSource cts) : IArchiveEngine
    {
        public bool IsAvailable() => true;
        public Task<ArchiveResult> CompressAsync(string input, string output, ArchiveOptions options, CancellationToken token = default)
        {
            Assert(!VolumeAwarePathComparer.Instance.Equals(original, output), "更新引擎只能操作副本");
            AssertEqual("original archive bytes", File.ReadAllText(output));
            File.WriteAllText(output, "updated archive bytes");
            AssertEqual("original archive bytes", File.ReadAllText(original));
            if (phase == "exception") throw new IOException("更新过程故障");
            if (phase == "cancel") { cts.Cancel(); token.ThrowIfCancellationRequested(); }
            if (phase == "publish-failure")
            {
                // 新增分卷与目标同名目录冲突，真实触发发布事务失败并检查回滚。
                Directory.CreateDirectory(original + ".001");
                File.WriteAllText(output + ".001", "new volume");
            }
            return Task.FromResult(new ArchiveResult { Success = phase != "failure", ExitCode = phase == "failure" ? 2 : 0 });
        }
        public Task<ArchiveResult> ExtractAsync(string input, string output, ArchiveOptions options, CancellationToken token = default) =>
            throw new NotSupportedException();
    }

    private static async Task TestCompressionUpdateRestartRecovery()
    {
        var root = Path.Combine(Path.GetTempPath(), "bc-update-restart-" + Guid.NewGuid().ToString("N"));
        var output = Path.Combine(root, "out");
        Directory.CreateDirectory(output);
        var source = Path.Combine(root, "input.txt");
        File.WriteAllText(source, "input");
        var target = Path.Combine(output, "input.txt.7z");
        File.WriteAllText(target, "original archive bytes");
        var workspace = Path.Combine(output, ExtractionRecoveryJournal.WorkspacePrefix + Guid.NewGuid().ToString("N"));
        var staged = Path.Combine(workspace, "files", "input.txt.7z");
        Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
        var backup = Path.Combine(workspace, "backup-0");
        File.WriteAllText(staged, "interrupted publish");
        try
        {
            // 模拟上次更新发布中断：旧包在备份，新包已移动但没有提交标记。
            using (var journal = new ExtractionRecoveryJournal(workspace, output))
            {
                ExtractionRecoveryJournal.Register(ExtractionRecoveryJournal.DefaultRegistryDirectory(), workspace, output);
                journal.Append(new ExtractionRecoveryJournal.Entry("move", target, staged, backup));
                File.Move(target, backup);
                File.Move(staged, target);
            }
            using var cts = new CancellationTokenSource();
            var engine = new UpdateSafetyEngine(target, "success", cts);
            var snapshots = new List<OperationProgressInfo>();
            await new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync([source],
                new BatchOperationOptions { Extension = "7z", OutputPath = output, ExistingFileMode = ExistingFileMode.Update },
                new SnapshotProgress(snapshots), cts.Token);
            AssertEqual(1, snapshots.Last().SuccessCount);
            AssertEqual("updated archive bytes", File.ReadAllText(target));
            Assert(!Directory.Exists(workspace), "下次压缩应先完成上次发布回滚和清理");
        }
        finally { Directory.Delete(root, true); }
    }
}
