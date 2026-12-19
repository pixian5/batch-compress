using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Services;

// GPT-6：补充服务器可重复的路径语义与并发度矩阵回归。
internal static partial class Program
{
    private static async Task TestUnicodePathAndConcurrencyMatrix()
    {
        var root = Path.Combine(Path.GetTempPath(), $"bc-path-concurrency-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            // Unicode（统一码）目录和文件名必须原样进入来源收集与压缩调用。
            // 按 UTF-8 字节控制单个目录名小于 Linux NAME_MAX，同时构造多层长路径。
            var unicodeSource = Path.Combine(root, "项目资料-中文-🚀", new string('长', 48), new string('路', 20));
            Directory.CreateDirectory(unicodeSource);
            var unicodeFile = Path.Combine(unicodeSource, "说明-数据-📦.txt");
            File.WriteAllText(unicodeFile, "unicode path");
            var unicodeEngine = new ScriptedArchiveEngine();
            var unicodeSnapshots = new List<OperationProgressInfo>();
            await new BatchOperationService(unicodeEngine, new RecordingSystemIntegration()).BatchCompressAsync(
                [unicodeSource],
                new BatchOperationOptions
                {
                    OutputPath = Path.Combine(root, "输出-结果"),
                    Extension = "7z",
                    ExistingFileMode = ExistingFileMode.Overwrite,
                    MaxConcurrency = 1
                },
                new SnapshotProgress(unicodeSnapshots),
                CancellationToken.None);

            Assert(unicodeEngine.CompressionInputs.Count == 1, string.Join(" | ", unicodeSnapshots.Select(snapshot => snapshot.Message)));
            Assert(unicodeSnapshots.Last().SuccessCount == 1, string.Join(" | ", unicodeSnapshots.Select(snapshot => snapshot.Message)));
            Assert(unicodeSnapshots.Last().CurrentFile == Path.GetFileName(unicodeSource),
                "Unicode 来源目录名必须保留在最终进度中");

            // 并发度矩阵覆盖串行、低并发和上限并发，确认槽位不会超配且所有项目只计数一次。
            foreach (var concurrency in new[] { 1, 2, 16 })
            {
                var batchRoot = Path.Combine(root, $"batch-{concurrency}");
                Directory.CreateDirectory(batchRoot);
                var sources = new List<string>();
                for (var i = 0; i < 16; i++)
                {
                    var source = Path.Combine(batchRoot, $"来源-{i:00}");
                    Directory.CreateDirectory(source);
                    File.WriteAllText(Path.Combine(source, "payload.txt"), i.ToString());
                    sources.Add(source);
                }

                var engine = new ConcurrentTrackingEngine();
                var snapshots = new List<OperationProgressInfo>();
                await new BatchOperationService(engine, new RecordingSystemIntegration()).BatchCompressAsync(
                    sources,
                    new BatchOperationOptions
                    {
                        OutputPath = Path.Combine(batchRoot, "out"),
                        Extension = "7z",
                        ExistingFileMode = ExistingFileMode.Overwrite,
                        MaxConcurrency = concurrency
                    },
                    new SnapshotProgress(snapshots),
                    CancellationToken.None);

                Assert(engine.CompressionInputs.Count == 16, $"并发度={concurrency} 引擎调用数={engine.CompressionInputs.Count}");
                Assert(engine.PeakInFlight == Math.Min(concurrency, sources.Count), $"并发度={concurrency} 峰值={engine.PeakInFlight}");
                var final = snapshots.Last();
                Assert(final.SuccessCount == 16, $"并发度={concurrency} 成功={final.SuccessCount} 失败={final.FailCount} 忽略={final.IgnoreCount} 最后消息={final.Message}");
                Assert(final.FailCount == 0, $"并发度={concurrency} 失败={final.FailCount} 最后消息={final.Message}");
                Assert(final.IgnoreCount == 0, $"并发度={concurrency} 忽略={final.IgnoreCount}");
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
