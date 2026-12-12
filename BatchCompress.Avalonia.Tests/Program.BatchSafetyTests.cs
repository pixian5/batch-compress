using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Core.Services.Pipeline;

internal static partial class Program
{
    private static async Task TestSevenZipConcurrentAvailabilityAndMirror()
    {
        var engine = new SevenZipArchiveEngine();
        var availability = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => engine.IsAvailableAsync()));
        if (!availability.Any(value => value)) throw new TestSkippedException("需要本机 7-Zip");
        Assert(availability.All(value => value), "并发校验不能覆盖已发现的可用路径");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await AssertThrowsAsync<OperationCanceledException>(engine.IsAvailableAsync(cancelled.Token));
        Assert(SevenZipProvisioner.TryGetOfficialMirror(
            new SevenZipAsset("7z2606-x64.msi", "https://github.com/ip7z/7zip/releases/download/26.06/7z2606-x64.msi", null, 0),
            out var mirror), "官方 GitHub 包应具备同名备用源");
        AssertEqual("https://www.7-zip.org/a/7z2606-x64.msi", mirror);
        Assert(!SevenZipProvisioner.TryGetOfficialMirror(
            new SevenZipAsset("../arbitrary.exe", "https://example.com/package", null, 0), out _),
            "备用源只能接受官方同名归档工具安装包");
    }

    private static async Task TestProtectedArchiveInputs()
    {
        var engine = new SevenZipArchiveEngine();
        if (!await engine.IsAvailableAsync()) throw new TestSkippedException("需要本机 7-Zip");
        var root = Path.Combine(Path.GetTempPath(), $"bc-protect-input-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            foreach (var concurrency in new[] { 1, 2 })
            {
                var output = Path.Combine(root, $"batch-{concurrency}");
                Directory.CreateDirectory(output);
                var first = CreateProtectionZip(output, "a.zip", "b.zip", "invalid archive");
                var second = CreateProtectionZip(output, "b.zip", "ok.txt", "protected");
                var firstHash = SHA256.HashData(File.ReadAllBytes(first));
                var secondHash = SHA256.HashData(File.ReadAllBytes(second));
                var progress = new List<OperationProgressInfo>();
                await new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync(
                    [new FileEntry { FilePath = first }, new FileEntry { FilePath = second }],
                    new BatchOperationOptions { OutputPath = output, MaxConcurrency = concurrency, ExistingFileMode = ExistingFileMode.Overwrite },
                    new SnapshotProgress(progress), CancellationToken.None);
                AssertEqual(1, progress.Last().FailCount);
                AssertEqual(1, progress.Last().SuccessCount);
                Assert(firstHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(first))), "首归档不得被改动");
                Assert(secondHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(second))), "后续归档不得被改动");
            }

            var selfDir = Path.Combine(root, "self");
            Directory.CreateDirectory(selfDir);
            var self = CreateProtectionZip(selfDir, "same.zip", "same.zip", "new");
            var selfHash = SHA256.HashData(File.ReadAllBytes(self));
            var snapshots = new List<OperationProgressInfo>();
            await new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync(
                [new FileEntry { FilePath = self }], new BatchOperationOptions
                {
                    OutputPath = selfDir, DeleteSourceAfter = true, ExistingFileMode = ExistingFileMode.Overwrite
                }, new SnapshotProgress(snapshots), CancellationToken.None);
            AssertEqual(1, snapshots.Last().FailCount);
            Assert(selfHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(self))), "自覆盖必须保留源归档");

            var volumes = Path.Combine(root, "volumes");
            Directory.CreateDirectory(volumes);
            var firstVolume = Path.Combine(volumes, "pack.7z.001");
            var secondVolume = Path.Combine(volumes, "pack.7z.002");
            File.WriteAllText(firstVolume, "first");
            File.WriteAllText(secondVolume, "second");
            var protection = ProtectedArchiveInputs.Collect([new FileEntry { FilePath = firstVolume }], CancellationToken.None);
            using var transaction = new ExtractionOutputTransaction(volumes, _ => { }, protectedInputs: protection);
            File.WriteAllText(Path.Combine(transaction.StagingDirectory, "before.txt"), "must not publish");
            File.WriteAllText(Path.Combine(transaction.StagingDirectory, "pack.7z.002"), "conflict");
            await AssertThrowsAsync<IOException>(transaction.CommitAsync(ExistingFileMode.Overwrite, false, CancellationToken.None));
            AssertEqual("second", File.ReadAllText(secondVolume));
            Assert(!File.Exists(Path.Combine(volumes, "before.txt")), "提交预检失败前不能发布任何文件");

            var alias = Path.Combine(root, "volumes-alias");
            try { Directory.CreateSymbolicLink(alias, volumes); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                SkipCheck("本机不允许创建目录链接，源路径别名场景跳过");
                return;
            }
            using var aliasTransaction = new ExtractionOutputTransaction(alias, _ => { }, protectedInputs: protection);
            File.WriteAllText(Path.Combine(aliasTransaction.StagingDirectory, "pack.7z.002"), "alias conflict");
            await AssertThrowsAsync<IOException>(aliasTransaction.CommitAsync(ExistingFileMode.Overwrite, false, CancellationToken.None));
            AssertEqual("second", File.ReadAllText(secondVolume));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string CreateProtectionZip(string output, string name, string entry, string contents)
    {
        var path = Path.Combine(output, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
        writer.Write(contents);
        return path;
    }

    private static async Task TestExtractionMetadataAndRegistrationFaults()
    {
        var root = Path.Combine(Path.GetTempPath(), $"bc-recovery-fault-{Guid.NewGuid():N}");
        var registry = Path.Combine(root, "registry");
        Directory.CreateDirectory(registry);
        try
        {
            var bad = Path.Combine(registry, ExtractionRecoveryJournal.WorkspacePrefix + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(bad, "{invalid");
            var warnings = new List<string>();
            var output = Path.Combine(root, "out");
            using (var transaction = new ExtractionOutputTransaction(output, warnings.Add, registryDirectory: registry))
            {
                var directory = Path.Combine(transaction.StagingDirectory, "private");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "content.txt"), "content");
                if (OperatingSystem.IsWindows()) File.SetAttributes(directory, File.GetAttributes(directory) | FileAttributes.Hidden);
                else File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                await transaction.CommitAsync(ExistingFileMode.Overwrite, false, CancellationToken.None);
            }
            var target = Path.Combine(output, "private");
            if (OperatingSystem.IsWindows()) Assert(File.GetAttributes(target).HasFlag(FileAttributes.Hidden), "应保留目录隐藏属性");
            else AssertEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(target));
            Assert(warnings.Any(message => message.Contains("隔离")), "坏登记应提供隔离位置");
            Assert(Directory.EnumerateFiles(registry, "*.invalid-*").Any(), "隔离的登记原文应保留");

            var knownOutput = Path.Combine(root, "known-out");
            var workspace = Path.Combine(root, ExtractionRecoveryJournal.WorkspacePrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
            using (var journal = new ExtractionRecoveryJournal(workspace, knownOutput)) { }
            var registration = ExtractionRecoveryJournal.Register(registry, workspace, knownOutput);
            File.WriteAllText(registration, "{broken");
            using (var unrelated = new ExtractionOutputTransaction(Path.Combine(root, "other"), warnings.Add, registryDirectory: registry))
                await unrelated.CommitAsync(ExistingFileMode.Overwrite, false, CancellationToken.None);
            using (var related = new ExtractionOutputTransaction(knownOutput, warnings.Add, registryDirectory: registry))
                await AssertThrowsAsync<IOException>(related.CommitAsync(ExistingFileMode.Overwrite, false, CancellationToken.None));
            Assert(Directory.Exists(workspace) && File.Exists(registration), "相关异常必须保留登记和备份");
            File.Delete(registration);
            using (var missing = new ExtractionOutputTransaction(knownOutput, warnings.Add, registryDirectory: registry))
                await AssertThrowsAsync<IOException>(missing.CommitAsync(ExistingFileMode.Overwrite, false, CancellationToken.None));
            using (var unrelated = new ExtractionOutputTransaction(Path.Combine(root, "after-missing"), warnings.Add, registryDirectory: registry))
                await unrelated.CommitAsync(ExistingFileMode.Overwrite, false, CancellationToken.None);
            Assert(Directory.Exists(workspace) && File.Exists(registration + ".scope"), "登记缺失时仍保留范围和备份");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task TestExtractionCommitReturnsBeforeLockAcquired()
    {
        var root = Path.Combine(Path.GetTempPath(), $"bc-commit-response-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = Task.Run(() =>
        {
            using var mutex = ExtractionRecoveryJournal.Lock(CancellationToken.None);
            try
            {
                held.SetResult();
                release.Task.GetAwaiter().GetResult();
            }
            finally { mutex.ReleaseMutex(); }
        });
        await held.Task;
        try
        {
            using var transaction = new ExtractionOutputTransaction(Path.Combine(root, "out"), _ => { },
                registryDirectory: Path.Combine(root, "registry"));
            using var cts = new CancellationTokenSource();
            var watch = Stopwatch.StartNew();
            var commit = transaction.CommitAsync(ExistingFileMode.Overwrite, false, cts.Token);
            Assert(watch.Elapsed < TimeSpan.FromSeconds(1), "提交调用应及时返回异步任务");
            Assert(!commit.IsCompleted, "其他线程持锁时提交应等待");
            cts.Cancel();
            await AssertThrowsAsync<OperationCanceledException>(commit);
        }
        finally
        {
            release.TrySetResult();
            await holder;
            Directory.Delete(root, recursive: true);
        }
    }
}
