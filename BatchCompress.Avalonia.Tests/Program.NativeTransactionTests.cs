using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;

// GPT-6, 2026-12-12：使用本机已安装后端验证事务与真实归档格式的边界，不触发下载或自动安装。
internal static partial class Program
{
    private static async Task TestNativeArchiveTransactions()
    {
        var sevenZip = new SevenZipArchiveEngine();
        if (!await sevenZip.IsAvailableAsync())
            throw new TestSkippedException("本机没有可用 7-Zip，真实事务验证需要已安装的归档工具");

        var root = Path.Combine(Path.GetTempPath(), $"bc-native-transaction-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            await VerifyNativeReplacementAndExtraction(root, sevenZip, "7z");
            await VerifyNativeReplacementAndExtraction(root, sevenZip, "zip");
            var rar = new RarArchiveEngine();
            if (await rar.IsAvailableAsync())
                await VerifyNativeReplacementAndExtraction(root, rar, "rar");
            else
                SkipCheck("本机未安装 RAR，7-Zip 事务已实测");

            if (OperatingSystem.IsWindows())
            {
                var source = Path.Combine(root, "locked.txt");
                File.WriteAllText(source, "locked source");
                var output = Path.Combine(root, "locked-output");
                Directory.CreateDirectory(output);
                var oldArchive = Path.Combine(output, "locked.txt.7z");
                File.WriteAllText(oldArchive, "old complete archive");
                using var exclusive = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None);
                var snapshots = new List<OperationProgressInfo>();
                await new BatchOperationService(sevenZip, new TestSystemIntegration()).BatchCompressAsync(
                    [source], new BatchOperationOptions
                    {
                        OutputPath = output, Extension = "7z", ExistingFileMode = ExistingFileMode.Overwrite,
                        DeleteSourceAfter = true, TestArchive = true
                    }, new SnapshotProgress(snapshots), CancellationToken.None);
                AssertEqual(1, snapshots.Last().FailCount);
                Assert(File.Exists(source), "独占文件压缩失败必须保留来源");
                AssertEqual("old complete archive", File.ReadAllText(oldArchive));
                Assert(!File.Exists(oldArchive + ".batchcompress-backup"), "真实占用失败后应恢复并清理备份");
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task VerifyNativeReplacementAndExtraction(string root, IArchiveEngine engine, string format)
    {
        var source = Path.Combine(root, $"带空格 文本-{format}.txt");
        File.WriteAllText(source, "original input");
        var output = Path.Combine(root, format);
        Directory.CreateDirectory(output);
        var options = new BatchOperationOptions
        {
            OutputPath = output, Extension = format, ExistingFileMode = ExistingFileMode.Overwrite,
            CustomPassword = "fixture secret with spaces", TestArchive = true
        };
        var service = new BatchOperationService(engine, new TestSystemIntegration());
        var snapshots = new List<OperationProgressInfo>();
        await service.BatchCompressAsync([source], options, new SnapshotProgress(snapshots), CancellationToken.None);
        AssertEqual(1, snapshots.Last().SuccessCount);
        File.WriteAllText(source, "updated input");
        snapshots.Clear();
        await service.BatchCompressAsync([source], options, new SnapshotProgress(snapshots), CancellationToken.None);
        AssertEqual(1, snapshots.Last().SuccessCount);

        var archive = Path.Combine(output, Path.GetFileName(source) + "." + format);
        foreach (var mode in new[] { ExistingFileMode.Skip, ExistingFileMode.Update, ExistingFileMode.Overwrite })
        {
            var extracted = Path.Combine(root, $"extract-{format}-{mode}");
            Directory.CreateDirectory(extracted);
            var target = Path.Combine(extracted, Path.GetFileName(source));
            File.WriteAllText(target, "keep existing");
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddDays(-3));
            snapshots.Clear();
            await service.BatchDecompressAsync([new FileEntry { FilePath = archive }], new BatchOperationOptions
            {
                OutputPath = extracted, Extension = format, ExistingFileMode = mode,
                CustomPassword = options.CustomPassword, StrictExtract = true
            }, new SnapshotProgress(snapshots), CancellationToken.None);
            AssertEqual(1, snapshots.Last().SuccessCount);
            if (mode == ExistingFileMode.Skip || mode == ExistingFileMode.Update && format != "rar")
                AssertEqual("keep existing", File.ReadAllText(target));
            else
                AssertEqual("updated input", File.ReadAllText(target));
            if (mode == ExistingFileMode.Update && format != "rar")
            {
                var renamed = Path.Combine(extracted, Path.GetFileNameWithoutExtension(source) + "_1.txt");
                AssertEqual("updated input", File.ReadAllText(renamed));
            }
        }
        Assert(!Directory.EnumerateFiles(output, "*.batchcompress-backup").Any(), "真实覆盖成功后不得残留旧备份");
    }
}
