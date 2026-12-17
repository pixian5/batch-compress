using System.Security.Cryptography;
using BatchCompress.Avalonia;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Localization;

internal static partial class Program
{
    // 使用真实 7z 分卷覆盖内容损坏、缺卷和取消，确认编号预检不代表内容已验证。
    private static async Task TestTruncatedRealVolumeKeepsSourcesAndOutput()
    {
        // 两种随机内容大小和分卷尺寸，复用同一故障矩阵检查不同卷边界。
        foreach (var sample in new[]
        {
            (PayloadBytes: 1024 * 1024, VolumeSize: "100k"),
            (PayloadBytes: 2 * 1024 * 1024, VolumeSize: "250k")
        })
        {
            await TestRealVolumeCorruptionSample(sample.PayloadBytes, sample.VolumeSize);
        }
    }

    private static async Task TestRealVolumeCorruptionSample(int payloadBytes, string volumeSize)
    {
        var root = CreateBoundaryRoot();
        try
        {
            var engine = new SevenZipArchiveEngine();
            if (!await engine.IsAvailableAsync()) throw new TestSkippedException("缺少真实 7-Zip");

            var source = Path.Combine(root, "payload.bin");
            var payload = new byte[payloadBytes];
            RandomNumberGenerator.Fill(payload);
            await File.WriteAllBytesAsync(source, payload);
            var archive = Path.Combine(root, "payload.7z");
            var created = await engine.CompressAsync(source, archive, new()
            {
                ArchiveFormat = "7z",
                CompressionLevel = CompressionLevel.Store,
                VolumeSize = volumeSize,
                TestArchive = true
            });
            Assert(created.Success, $"真实分卷准备失败：{created.ErrorMessage}");

            var volumes = ArchiveVolumeResolver.ResolveOutputFiles(archive);
            Assert(volumes.Count >= 3, "真实夹具应至少包含三个分卷");
            var resolved = ArchiveVolumeResolver.Resolve(volumes[0]);
            Assert(resolved.CanExtract && resolved.IsSequenceContiguous, "损坏前分卷编号应连续");

            var lastVolume = volumes[^1];
            var originalLength = new FileInfo(lastVolume).Length;
            Assert(originalLength > 1, "末卷必须有可截断内容");
            using (var stream = new FileStream(lastVolume, FileMode.Open, FileAccess.Write, FileShare.None))
                stream.SetLength(Math.Max(1, originalLength / 2));
            var truncatedLength = new FileInfo(lastVolume).Length;
            Assert(truncatedLength < originalLength, "末卷应已截断");
            Assert(ArchiveVolumeResolver.Resolve(volumes[0]).CanExtract, "仅截断内容不应改变连续编号预检结果");

            var output = Path.Combine(root, "output");
            Directory.CreateDirectory(output);
            var preserved = Path.Combine(output, "keep.txt");
            await File.WriteAllTextAsync(preserved, "existing output");
            var preview = GuiPreflightService.InspectDecompression(
                [new FileEntry { FilePath = volumes[0] }],
                new BatchOperationOptions { OutputPath = output, SkipAlreadyProcessed = false }, 1);
            Assert(preview.CanExecute && preview.IssueCount == 0 && preview.ReadyCount == 1,
                "预检应允许连续编号的卷组进入实际内容验证");
            Assert(preview.SummaryText.Contains(LocalizationService.Instance.Strings.PreflightVolumeNotice, StringComparison.Ordinal),
                "预检应说明只检查卷编号、没有验证卷内容");

            var progress = new List<OperationProgressInfo>();
            await new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync(
                [new FileEntry { FilePath = volumes[0] }],
                new BatchOperationOptions
                {
                    OutputPath = output,
                    Extension = "7z",
                    ExistingFileMode = ExistingFileMode.Overwrite,
                    DeleteSourceAfter = true,
                    StrictExtract = true
                },
                new SnapshotProgress(progress), CancellationToken.None);

            var final = progress.Last();
            AssertEqual(1, final.FailCount);
            AssertEqual(0, final.SuccessCount);
            AssertEqual(0, final.PostProcessFailCount);
            AssertEqual("existing output", await File.ReadAllTextAsync(preserved));
            Assert(!File.Exists(Path.Combine(output, "payload.bin")), "失败的部分解压不得发布");
            Assert(volumes.All(File.Exists), "真实解压失败时必须保留全部来源分卷");
            AssertEqual(truncatedLength, new FileInfo(lastVolume).Length);
            Assert(!Directory.EnumerateDirectories(root, ".batchcompress-extract-*", SearchOption.TopDirectoryOnly).Any(),
                "正常失败回滚后不得残留解压暂存目录");

            // 还原末卷，随后复用真实归档构造其余边界，避免用假卷替代内容验证。
            File.Delete(source);
            foreach (var volume in volumes) File.Delete(volume);
            await File.WriteAllBytesAsync(source, payload);
            Assert((await engine.CompressAsync(source, archive, new()
            {
                ArchiveFormat = "7z", CompressionLevel = CompressionLevel.Store,
                VolumeSize = volumeSize, TestArchive = true
            })).Success, "重建真实分卷失败");
            var originalVolumes = volumes.ToDictionary(path => path, File.ReadAllBytes);
            foreach (var scenario in new[] { "same-length", "missing-first", "missing-middle", "cancel" })
            {
                foreach (var (path, content) in originalVolumes) await File.WriteAllBytesAsync(path, content);
                var missing = scenario switch
                {
                    "missing-first" => volumes[0],
                    "missing-middle" => volumes[1],
                    _ => null
                };
                if (missing is not null) File.Delete(missing);
                if (scenario == "same-length")
                {
                    var changed = originalVolumes[volumes[1]].ToArray();
                    changed[changed.Length / 2] ^= 0xff;
                    await File.WriteAllBytesAsync(volumes[1], changed);
                    AssertEqual((long)originalVolumes[volumes[1]].Length, new FileInfo(volumes[1]).Length);
                }
                var existing = volumes.Where(File.Exists).ToDictionary(path => path, File.ReadAllBytes);
                var input = missing == volumes[0] ? volumes[1] : volumes[0];
                var matrixOutput = Path.Combine(root, scenario);
                Directory.CreateDirectory(matrixOutput);
                var oldOutput = Path.Combine(matrixOutput, "payload.bin");
                await File.WriteAllTextAsync(oldOutput, "preserve old payload");
                var matrixPreview = GuiPreflightService.InspectDecompression(
                    [new FileEntry { FilePath = input }],
                    new BatchOperationOptions { OutputPath = matrixOutput, SkipAlreadyProcessed = false }, 1);
                AssertEqual(missing is null, matrixPreview.CanExecute);
                using (var logger = new FileLoggerService(Path.Combine(root, scenario + ".log")))
                {
                    var runner = new HeadlessBatchRunner(new CommandLineOptions
                    {
                        Decompress = true, DryRun = true, InputPaths = [input],
                        OutputPath = matrixOutput, Extension = "7z"
                    }, logger);
                    AssertEqual(missing is null ? 0 : 2, await runner.RunAsync());
                }
                var snapshots = new List<OperationProgressInfo>();
                using var stop = new CancellationTokenSource();
                var cancelling = new RealVolumeCancelEngine(engine, stop);
                var cancelled = false;
                try
                {
                    await new BatchOperationService(scenario == "cancel" ? cancelling : engine,
                        new TestSystemIntegration()).BatchDecompressAsync(
                        [new FileEntry { FilePath = input }],
                        new BatchOperationOptions
                        {
                            OutputPath = matrixOutput, ExistingFileMode = ExistingFileMode.Overwrite,
                            DeleteSourceAfter = true, StrictExtract = true
                        }, new SnapshotProgress(snapshots), stop.Token);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { cancelled = true; }
                if (scenario == "cancel")
                    Assert(cancelled && cancelling.RealOutputObserved, "真实解压进程输出后取消必须向上传播");
                else
                {
                    AssertEqual(missing is null ? 1 : 0, snapshots.Last().FailCount);
                    AssertEqual(missing is null ? 0 : 1, snapshots.Last().IncompleteVolumeCount);
                    AssertEqual(0, snapshots.Last().SuccessCount);
                }
                AssertEqual("preserve old payload", await File.ReadAllTextAsync(oldOutput));
                foreach (var (path, content) in existing)
                {
                    var remaining = await File.ReadAllBytesAsync(path);
                    Assert(content.SequenceEqual(remaining), "失败或取消必须保留来源分卷内容");
                }
                if (missing is not null) Assert(!File.Exists(missing), "缺卷不得被测试或回滚生成");
                Assert(!Directory.EnumerateDirectories(root, ".batchcompress-extract-*").Any(),
                    "失败或取消后不得残留解压暂存目录");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // 收到真实子进程首条输出才取消，不依赖延时或机器速度。
    private sealed class RealVolumeCancelEngine(IArchiveEngine inner, CancellationTokenSource stop) : IArchiveEngine
    {
        internal bool RealOutputObserved { get; private set; }
        public bool IsAvailable() => inner.IsAvailable();
        public Task<bool> IsAvailableAsync(CancellationToken token = default) => inner.IsAvailableAsync(token);
        public Task<ArchiveResult> CompressAsync(string input, string output, ArchiveOptions options, CancellationToken token = default)
            => inner.CompressAsync(input, output, options, token);
        public Task<ArchiveResult> ExtractAsync(string input, string output, ArchiveOptions options, CancellationToken token = default)
        {
            var previous = options.OutputLineHandler;
            options.OutputLineHandler = line =>
            {
                RealOutputObserved = true;
                previous?.Invoke(line);
                stop.Cancel();
            };
            return inner.ExtractAsync(input, output, options, token);
        }
    }
}
