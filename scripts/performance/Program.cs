using System.Diagnostics;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using Microsoft.Extensions.Logging;

// GPT-6：固定夹具与多次采样，比较当前/优化版本；只处理本程序生成的数据。
internal static class Program
{
    private static async Task Main(string[] args)
    {
        // 平台规则与正式验收一致：默认win64，Linux服务器须显式授权；绝不在WSL运行。
        if (RuntimeInformation.OSArchitecture != Architecture.X64 ||
            !OperatingSystem.IsWindows() && !(OperatingSystem.IsLinux() && args.Contains("--allow-non-win64")))
            throw new PlatformNotSupportedException("默认仅测试win64；Linux服务器须指定--allow-non-win64");
        if (OperatingSystem.IsLinux() && File.ReadAllText("/proc/sys/kernel/osrelease").Contains("microsoft", StringComparison.OrdinalIgnoreCase))
            throw new PlatformNotSupportedException("本项目禁止WSL测试");
        var root = Path.Combine(Path.GetTempPath(), "bc-perf-0849-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var engine = new SevenZipArchiveEngine();
            if (!await engine.IsAvailableAsync()) throw new IOException("需要真实7-Zip");
            foreach (var sample in new[] { "small", "large", "volumes" })
            for (var repeat = 0; repeat < 3; repeat++)
            {
                var fixture = Path.Combine(root, sample + repeat);
                var tree = Path.Combine(fixture, "tree"); Directory.CreateDirectory(tree);
                var count = sample == "small" ? 1000 : 1;
                var size = sample == "small" ? 2048 : sample == "large" ? 64L * 1024 * 1024 : 16L * 1024 * 1024;
                var buffer = Enumerable.Range(0, 65536).Select(index => (byte)(index * 53 + 7)).ToArray();
                for (var index = 0; index < count; index++)
                {
                    using var file = File.Create(Path.Combine(tree, $"payload-{index:D5}.bin"));
                    for (long position = 0; position < size; position += buffer.Length)
                        file.Write(buffer, 0, (int)Math.Min(buffer.Length, size - position));
                }
                var copyRoot = Path.Combine(fixture, "freeze");
                var clock = Stopwatch.StartNew();
                await CompressionSourceSnapshot.CopyAsync(tree, copyRoot, CancellationToken.None);
                var freezeMs = clock.Elapsed.TotalMilliseconds;
                Directory.Delete(copyRoot, true);
                var options = new BatchOperationOptions
                {
                    OutputPath = Path.Combine(fixture, "archives"), Extension = "7z", DeleteSourceAfter = true,
                    ExistingFileMode = ExistingFileMode.Overwrite, CompressionLevel = CompressionLevel.Fastest,
                    TestArchive = true, VolumeSize = sample == "volumes" ? "1" : null, VolumeSizeUnit = "k"
                };
                var logs = new List<string>();
                var progress = new List<OperationProgressInfo>();
                var service = new BatchOperationService(engine, new Noop(), new CaptureLogger(logs));
                clock.Restart();
                await service.BatchCompressAsync([tree], options, new Sink(progress), CancellationToken.None);
                var compressMs = clock.Elapsed.TotalMilliseconds;
                if (progress.Last().SuccessCount != 1 || progress.Last().PostProcessFailCount != 0 || Directory.Exists(tree))
                    throw new IOException("压缩验证失败：" + progress.Last().Message);
                var archive = ArchiveVolumeResolver.ResolveOutputFiles(Path.Combine(options.OutputPath, "tree.7z"))[0];
                progress.Clear(); clock.Restart();
                await service.BatchDecompressAsync([new() { FilePath = archive }],
                    new() { OutputPath = Path.Combine(fixture, "extract"), Extension = "7z",
                        ExistingFileMode = ExistingFileMode.Overwrite, DeleteSourceAfter = true },
                    new Sink(progress), CancellationToken.None);
                var extractMs = clock.Elapsed.TotalMilliseconds;
                if (progress.Last().SuccessCount != 1 || progress.Last().PostProcessFailCount != 0 || File.Exists(archive))
                    throw new IOException("解压验证失败：" + progress.Last().Message);
                var restored = Directory.GetFiles(Path.Combine(fixture, "extract"), "*", SearchOption.AllDirectories);
                if (restored.Length != count || restored.Any(file => new FileInfo(file).Length != size))
                    throw new IOException("最终恢复文件数或大小不符");
                using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for (long position = 0; position < size; position += buffer.Length)
                    expected.AppendData(buffer, 0, (int)Math.Min(buffer.Length, size - position));
                var expectedHash = Convert.ToHexString(expected.GetHashAndReset());
                foreach (var file in new[] { restored[0], restored[^1] }.Distinct())
                {
                    await using var stream = File.OpenRead(file);
                    if (Convert.ToHexString(await SHA256.HashDataAsync(stream)) != expectedHash)
                        throw new IOException("恢复样本摘要不符");
                }
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    Label = args.FirstOrDefault(value => !value.StartsWith("--", StringComparison.Ordinal)) ?? "sample",
                    Runtime = RuntimeInformation.FrameworkDescription, OperatingSystem = RuntimeInformation.OSDescription,
                    Sample = sample, Repeat = repeat,
                    Files = count, Bytes = count * size, FreezeMs = freezeMs,
                    CompressDeleteMs = compressMs, ExtractDeleteMs = extractMs,
                    Phases = logs.Where(line => line.Contains("PHASE", StringComparison.Ordinal)).ToArray()
                }));
                Directory.Delete(fixture, true);
            }
        }
        finally { Directory.Delete(root, true); }
    }
    private sealed class Sink(List<OperationProgressInfo> list) : IProgress<OperationProgressInfo>
    { public void Report(OperationProgressInfo value) => list.Add(value); }
    private sealed class CaptureLogger(List<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format) =>
            lines.Add(format(state, ex));
    }
    private sealed class Noop : ISystemIntegration
    {
        public Task OpenFolderAsync(string path) => Task.CompletedTask;
        public Task<string?> ReadClipboardTextAsync() => Task.FromResult<string?>(null);
        public Task WriteClipboardTextAsync(string value) => Task.CompletedTask;
        public void ShowNotification(string title, string message) { }
        public Task ShutdownAsync() => throw new InvalidOperationException("性能测试禁止关机");
        public Task CancelShutdownAsync() => Task.CompletedTask;
    }
}
