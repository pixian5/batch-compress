using System.Diagnostics;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Core.Services.Pipeline;

internal static partial class Program
{
    private static async Task TestVerifiedUpdatePostProcessing()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var seven = new SevenZipArchiveEngine();
            if (!await seven.IsAvailableAsync()) throw new TestSkippedException("缺少7-Zip");
            var rar = new RarArchiveEngine();
            foreach (var format in new[] { "7z", "zip", "rar" })
            {
                IArchiveEngine engine = format == "rar" ? rar : seven;
                if (!await engine.IsAvailableAsync()) { SkipCheck("RAR不可用，其余更新收入验证继续"); continue; }
                foreach (var newer in new[] { false, true })
                foreach (var directory in new[] { false, true })
                foreach (var move in new[] { false, true })
                {
                    var fixture = Path.Combine(root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(fixture);
                    var source = Path.Combine(fixture, directory ? "tree" : "file.txt");
                    if (directory) Directory.CreateDirectory(source);
                    var file = directory ? Path.Combine(source, "item.txt") : source;
                    File.WriteAllText(file, "before"); File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
                    var output = Path.Combine(fixture, "out");
                    var options = new BatchOperationOptions { OutputPath = output, Extension = format, TestArchive = true,
                        ExistingFileMode = ExistingFileMode.Overwrite };
                    var progress = new List<OperationProgressInfo>();
                    var service = new BatchOperationService(engine, new TestSystemIntegration());
                    await service.BatchCompressAsync([source], options, new SnapshotProgress(progress), CancellationToken.None);
                    AssertEqual(1, progress.Last().SuccessCount);
                    File.WriteAllText(file, "after!"); File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(newer ? 1 : -5));
                    options.ExistingFileMode = ExistingFileMode.Update; options.MoveSourceAfter = move; options.DeleteSourceAfter = !move;
                    progress.Clear();
                    await service.BatchCompressAsync([source], options, new SnapshotProgress(progress), CancellationToken.None);
                    if (newer)
                    {
                        AssertEqual(1, progress.Last().SuccessCount); AssertEqual(0, progress.Last().PostProcessFailCount);
                        Assert(!File.Exists(source) && !Directory.Exists(source), "更新完整收入当前来源后应允许后处理");
                    }
                    else Assert(File.Exists(file), "内容被跳过必须保留来源");
                }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestRecoveryManagementSafety()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var output = Path.Combine(root, "archive.7z");
            File.WriteAllText(output, "old");
            var transaction = new CompressionOutputTransaction(output, [output]);
            transaction.Begin(outputs: ["archive.7z"]); File.WriteAllText(output, "new");
            var service = new RecoveryManagementService();
            var active = (await service.ScanAsync(root)).Single(record => record.Output == output && record.Kind == "compression");
            Assert(active.Active && !active.CanRestore, "活动事务不可手动恢复");
            transaction.Dispose();
            var pending = (await service.ScanAsync(root)).Single(record => record.Output == output && record.Kind == "compression");
            await service.RestoreAsync(pending);
            AssertEqual("old", File.ReadAllText(output));
            File.WriteAllText(output + CompressionOutputTransaction.JournalSuffix, "{invalid");
            var damaged = (await service.ScanAsync(root)).Single(record => record.Output == output && record.Kind == "compression");
            Assert(!damaged.CanRestore, "损坏记录不能直接触发恢复");
            await AssertThrowsAsync<IOException>(service.RestoreAsync(damaged));
            var unknown = Path.Combine(root, ".batchcompress-update-unknown"); Directory.CreateDirectory(unknown);
            File.WriteAllText(Path.Combine(unknown, "keep"), "user");
            Assert((await service.ScanAsync(root)).Any(record => record.Workspace == unknown && !record.CanRestore), "未知目录只读展示");
            AssertEqual("user", File.ReadAllText(Path.Combine(unknown, "keep")));
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestLinuxProtectedFileLease()
    {
        if (!OperatingSystem.IsLinux()) throw new TestSkippedException("需已授权Linux服务器原生读租约环境");
        var root = CreateBoundaryRoot();
        try
        {
            var file = Path.Combine(root, "test.txt"); File.WriteAllText(file, "test");
            using (var guard = ProtectedFile.Open(file, false, true)) { guard.Validate(); guard.Delete(); }
            Assert(!File.Exists(file), "Linux受保护删除应移除已验证inode");
            File.WriteAllText(file, "test");
            using (var writer = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                AssertThrows<IOException>(() => ProtectedFile.Open(file, false, true));
            var protectedReader = ProtectedFile.Open(file, false, false);
            var executable = Environment.ProcessPath!;
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(executable) == "dotnet") start.ArgumentList.Add(typeof(Program).Assembly.Location);
            start.ArgumentList.Add("--exercise-linux-lease-writer"); start.ArgumentList.Add(file);
            using var child = Process.Start(start)!;
            try
            {
                var changed = false; var watch = Stopwatch.StartNew();
                while (watch.Elapsed < TimeSpan.FromSeconds(10))
                {
                    try { protectedReader.Validate(); } catch (IOException) { changed = true; break; }
                    await Task.Delay(20);
                }
                Assert(changed && !child.HasExited, "另一进程写打开应先触发租约破坏请求并阻塞");
            }
            finally
            {
                protectedReader.Dispose();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try { await child.WaitForExitAsync(timeout.Token); }
                catch { if (!child.HasExited) child.Kill(true); await child.WaitForExitAsync(); throw; }
            }
            AssertEqual("writer after lease", File.ReadAllText(file));
        }
        finally { Directory.Delete(root, true); }
    }
}
