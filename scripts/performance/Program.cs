using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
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
        var root = Path.Combine(Path.GetTempPath(), "bc-perf-0854-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            if (args.Contains("--manifest-stress")) { await RunManifestStress(root); return; }
            if (args.Contains("--volume-test-cost")) { await RunVolumeTestCost(root); return; }
            if (args.Contains("--update-transaction")) { await RunUpdateTransaction(root); return; }
            if (args.Contains("--move-identity")) { await RunMoveIdentity(root); return; }
            await RunStandardSamples(root);
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task RunStandardSamples(string root)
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
            var clock = Stopwatch.StartNew();
            var manifest = await SourceManifest.ReadAsync(tree, CancellationToken.None);
            var manifestMs = clock.Elapsed.TotalMilliseconds;
            if (manifest.Entries.Count != count + 1) throw new IOException("读取输入清单不完整");
            var options = new BatchOperationOptions
            {
                OutputPath = Path.Combine(fixture, "archives"), Extension = "7z", DeleteSourceAfter = true,
                ExistingFileMode = ExistingFileMode.Overwrite, CompressionLevel = CompressionLevel.Fastest,
                TestArchive = true, VolumeSize = sample == "volumes" ? "1" : null, VolumeSizeUnit = "k"
            };
            var logs = new CaptureLogger();
            var progress = new List<OperationProgressInfo>();
            var service = new BatchOperationService(engine, new Noop(), logs);
            clock.Restart();
            logs.BeginOperation();
            await service.BatchCompressAsync([tree], options, new Sink(progress), CancellationToken.None);
            var compressMs = clock.Elapsed.TotalMilliseconds;
            var compressIo = logs.EndOperation();
            var compressPhaseIo = logs.PhaseIoSnapshot();
            var compressPhases = logs.Snapshot().Where(line => line.Contains("PHASE", StringComparison.Ordinal)).ToArray();
            if (progress.Last().SuccessCount != 1 || progress.Last().PostProcessFailCount != 0 || Directory.Exists(tree))
                throw new IOException("压缩验证失败：" + progress.Last().Message);
            var archive = ArchiveVolumeResolver.ResolveOutputFiles(Path.Combine(options.OutputPath, "tree.7z"))[0];
            progress.Clear(); clock.Restart();
            logs.BeginOperation();
            await service.BatchDecompressAsync([new() { FilePath = archive }],
                new() { OutputPath = Path.Combine(fixture, "extract"), Extension = "7z",
                    ExistingFileMode = ExistingFileMode.Overwrite, DeleteSourceAfter = true },
                new Sink(progress), CancellationToken.None);
            var extractMs = clock.Elapsed.TotalMilliseconds;
            var extractIo = logs.EndOperation();
            var extractPhaseIo = logs.PhaseIoSnapshot();
            var extractPhases = logs.Snapshot().Where(line => line.Contains("PHASE", StringComparison.Ordinal)).ToArray();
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
                Label = "sample", Runtime = RuntimeInformation.FrameworkDescription,
                OperatingSystem = RuntimeInformation.OSDescription,
                Sample = sample, Repeat = repeat, Files = count, Bytes = count * size,
                ManifestMs = manifestMs, CompressDeleteMs = compressMs, ExtractDeleteMs = extractMs,
                CompressProcessTree = compressIo, CompressPhaseIo = compressPhaseIo,
                ExtractProcessTree = extractIo, ExtractPhaseIo = extractPhaseIo,
                CompressPhases = compressPhases, ExtractPhases = extractPhases
            }));
            Directory.Delete(fixture, true);
        }
    }

    private static async Task RunManifestStress(string root)
    {
        foreach (var fileCount in new[] { 10_000, 50_000, 100_000 })
        {
            var fixture = Path.Combine(root, $"manifest-{fileCount}");
            var tree = Path.Combine(fixture, "tree"); Directory.CreateDirectory(tree);
            var payload = new byte[96];
            var createClock = Stopwatch.StartNew();
            await Parallel.ForEachAsync(Enumerable.Range(0, fileCount),
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8) },
                async (index, token) =>
                {
                    var content = payload.ToArray();
                    BitConverter.TryWriteBytes(content.AsSpan(), index);
                    await File.WriteAllBytesAsync(Path.Combine(tree, $"item-{index:D6}.bin"), content, token);
                });
            var creationMs = createClock.Elapsed.TotalMilliseconds;
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var allocatedStart = GC.GetTotalAllocatedBytes(precise: true);
            SourceManifest? manifest = null;
            var manifestClock = Stopwatch.StartNew();
            var peakBytes = await MeasurePeakWorkingSetAsync(async () =>
                manifest = await SourceManifest.ReadAsync(tree, CancellationToken.None));
            var manifestMs = manifestClock.Elapsed.TotalMilliseconds;
            var allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocatedStart;
            if (manifest?.Entries.Count != fileCount + 1)
                throw new IOException($"大目录清单成员数错误：预期 {fileCount + 1}，实际 {manifest?.Entries.Count}");
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Sample = "manifest-stress", Files = fileCount, Bytes = fileCount * payload.Length,
                FixtureCreationMs = creationMs, ManifestMs = manifestMs,
                AllocatedBytes = allocatedBytes, PeakWorkingSetBytes = peakBytes,
                ManagedHeapBytes = GC.GetTotalMemory(false), Entries = manifest.Entries.Count
            }));
            manifest = null;
            Directory.Delete(fixture, true);
        }
    }

    private static async Task RunVolumeTestCost(string root)
    {
        var engine = new SevenZipArchiveEngine();
        if (!await engine.IsAvailableAsync()) throw new IOException("需要真实7-Zip");
        var fixture = Path.Combine(root, "volume-test-cost");
        var input = Path.Combine(fixture, "input.bin"); Directory.CreateDirectory(fixture);
        var source = new byte[64 * 1024 * 1024]; RandomNumberGenerator.Fill(source);
        await File.WriteAllBytesAsync(input, source);
        var expectedHash = Convert.ToHexString(SHA256.HashData(source));
        var pairs = new List<object>();
        for (var repeat = 0; repeat < 6; repeat++)
        {
            var runTestFirst = repeat % 2 == 0;
            var tested = new (bool Test, double Milliseconds, int ExitCode, string Output, int Volumes)[2];
            foreach (var test in runTestFirst ? new[] { true, false } : new[] { false, true })
            {
                var output = Path.Combine(fixture, $"archive-{repeat}-{(test ? "tested" : "plain")}.7z");
                var clock = Stopwatch.StartNew();
                var result = await engine.CompressAsync(input, output, new ArchiveOptions
                { ArchiveFormat = "7z", CompressionLevel = CompressionLevel.Fastest, TestArchive = test, VolumeSize = "4m" });
                clock.Stop();
                var volumes = ArchiveVolumeResolver.ResolveOutputFiles(output);
                if (!result.Success || volumes.Count < 2)
                    throw new IOException($"真实分卷创建失败 test={test}，卷数={volumes.Count}：{result.ErrorMessage}");
                var index = test ? 1 : 0;
                tested[index] = (test, clock.Elapsed.TotalMilliseconds, result.ExitCode, volumes[0], volumes.Count);
            }

            foreach (var sample in tested)
            {
                var destination = Path.Combine(fixture, $"extract-{repeat}-{(sample.Test ? "tested" : "plain")}");
                var extracted = await engine.ExtractAsync(sample.Output, destination, new ArchiveOptions { ArchiveFormat = "7z" });
                var restored = Path.Combine(destination, Path.GetFileName(input));
                if (!extracted.Success || !File.Exists(restored))
                    throw new IOException($"分卷往返失败 test={sample.Test}：{extracted.ErrorMessage}");
                await using var stream = File.OpenRead(restored);
                var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
                if (!actualHash.Equals(expectedHash, StringComparison.Ordinal))
                    throw new IOException($"分卷往返摘要不符 test={sample.Test}");
            }
            pairs.Add(new
            {
                Repeat = repeat, RunTestFirst = runTestFirst,
                WithoutTestMs = tested[0].Milliseconds, WithTestMs = tested[1].Milliseconds,
                DifferenceMs = tested[1].Milliseconds - tested[0].Milliseconds,
                WithoutTestExitCode = tested[0].ExitCode, WithTestExitCode = tested[1].ExitCode,
                Volumes = tested[0].Volumes, RoundTripVerified = true
            });
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Sample = "volume-test-cost", Runtime = RuntimeInformation.FrameworkDescription,
            OperatingSystem = RuntimeInformation.OSDescription, InputBytes = source.Length, Pairs = pairs
        }));
    }

    private static async Task RunUpdateTransaction(string root)
    {
        var results = new List<object>();
        foreach (var format in new[] { "7z", "zip", "rar" })
        {
            IArchiveEngine engine = format == "rar" ? new RarArchiveEngine() : new SevenZipArchiveEngine();
            if (!await engine.IsAvailableAsync()) throw new IOException($"需要真实 {format} 引擎");
            var fixture = Path.Combine(root, "update-" + format);
            var source = Path.Combine(fixture, "source");
            var output = Path.Combine(fixture, "archives");
            Directory.CreateDirectory(source); Directory.CreateDirectory(output);
            var keep = Path.Combine(source, "keep.txt");
            var unchanged = Path.Combine(source, "unchanged.txt");
            var added = Path.Combine(source, "added.txt");
            await File.WriteAllTextAsync(keep, "old archive member");
            await File.WriteAllTextAsync(unchanged, "unchanged archive member");
            var archive = Path.Combine(output, "source." + format);
            var initial = await engine.CompressAsync(source, archive, new ArchiveOptions
            { ArchiveFormat = format, CompressionLevel = CompressionLevel.Fastest, TestArchive = true });
            if (!initial.Success) throw new IOException($"初始归档失败 {format}：{initial.ErrorMessage}");
            var oldHash = await HashFileAsync(archive);
            await File.WriteAllTextAsync(keep, "newer source should be updated");
            await File.WriteAllTextAsync(added, "new archive member");
            var audit = new UpdateAuditEngine(engine, archive, oldHash);
            var service = new BatchOperationService(audit, new Noop());
            var progress = new List<OperationProgressInfo>();
            await service.BatchCompressAsync([source], new BatchOperationOptions
            {
                OutputPath = output, Extension = format, ExistingFileMode = ExistingFileMode.Update,
                CompressionLevel = CompressionLevel.Fastest, TestArchive = true, MoveSourceAfter = true
            }, new Sink(progress), CancellationToken.None);
            if (progress.LastOrDefault()?.SuccessCount != 1 || progress.Last().PostProcessFailCount != 0)
                throw new IOException($"成功更新未提交 {format}：{progress.LastOrDefault()?.Message}；后处理失败={progress.Last().PostProcessFailCount}");
            var newHash = await HashFileAsync(archive);
            if (oldHash.Equals(newHash, StringComparison.Ordinal)) throw new IOException($"更新后归档摘要未变化 {format}");
            if (!audit.OriginalStillOldBeforeProof) throw new IOException($"更新验证前旧包已被改写 {format}");
            var extractedDirectory = Path.Combine(fixture, "updated");
            Directory.CreateDirectory(extractedDirectory);
            var extraction = await engine.ExtractAsync(archive, extractedDirectory, new ArchiveOptions { ArchiveFormat = format });
            if (!extraction.Success) throw new IOException($"更新结果不可读取 {format}：{extraction.ErrorMessage}");
            var restored = Directory.GetFiles(extractedDirectory, "*", SearchOption.AllDirectories);
            var sourceDirectory = Path.Combine(extractedDirectory, Path.GetFileName(source));
            if (restored.Length != 3 ||
                await File.ReadAllTextAsync(Path.Combine(sourceDirectory, "keep.txt")) != "newer source should be updated" ||
                await File.ReadAllTextAsync(Path.Combine(sourceDirectory, "unchanged.txt")) != "unchanged archive member" ||
                await File.ReadAllTextAsync(Path.Combine(sourceDirectory, "added.txt")) != "new archive member")
                throw new IOException($"更新提交后成员内容不符合期望 {format}");
            results.Add(new
            {
                Format = format, OldArchiveHash = oldHash, NewArchiveHash = newHash,
                OriginalStillOldBeforeProof = audit.OriginalStillOldBeforeProof,
                SuccessCount = progress.Last().SuccessCount, ExtractedFiles = restored.Length,
                ContentsVerified = true, OriginalArchivePreservedUntilProof = true
            });
            Directory.Delete(fixture, true);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { Sample = "update-transaction", Results = results }));
    }

    private static async Task RunMoveIdentity(string root)
    {
        if (!OperatingSystem.IsLinux())
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Sample = "move-identity", Supported = false,
                Reason = "当前仅在授权Linux服务器执行设备号和inode核验" }));
            return;
        }
        var results = new List<object>();
        foreach (var format in new[] { "7z", "zip", "rar" })
        {
            IArchiveEngine engine = format == "rar" ? new RarArchiveEngine() : new SevenZipArchiveEngine();
            if (!await engine.IsAvailableAsync()) throw new IOException($"需要真实 {format} 引擎");
            var fixture = Path.Combine(root, "move-" + format);
            var source = Path.Combine(fixture, "tree");
            var nested = Path.Combine(source, "nested");
            Directory.CreateDirectory(nested);
            var payload = Path.Combine(nested, "payload.txt");
            await File.WriteAllTextAsync(payload, "same volume move payload");
            var beforeRoot = GetFileIdentity(source);
            var beforeNested = GetFileIdentity(nested);
            var beforeFile = GetFileIdentity(payload);
            var beforeHash = await HashFileAsync(payload);
            var progress = new List<OperationProgressInfo>();
            var service = new BatchOperationService(engine, new Noop());
            await service.BatchCompressAsync([source], new BatchOperationOptions
            {
                OutputPath = Path.Combine(fixture, "archives"), Extension = format,
                ExistingFileMode = ExistingFileMode.Overwrite, CompressionLevel = CompressionLevel.Fastest,
                TestArchive = true, MoveSourceAfter = true
            }, new Sink(progress), CancellationToken.None);
            if (progress.LastOrDefault()?.SuccessCount != 1 || Directory.Exists(source))
                throw new IOException($"移动来源失败 {format}：{progress.LastOrDefault()?.Message}");
            var moved = Path.Combine(Path.GetDirectoryName(source)!, "【已压缩】", Path.GetFileName(source));
            if (!Directory.Exists(moved)) throw new IOException($"未找到移动后的目录 {format}");
            var afterRoot = GetFileIdentity(moved);
            var afterNested = GetFileIdentity(Path.Combine(moved, "nested"));
            var afterFile = GetFileIdentity(Path.Combine(moved, "nested", "payload.txt"));
            var afterHash = await HashFileAsync(Path.Combine(moved, "nested", "payload.txt"));
            if (beforeRoot != afterRoot || beforeNested != afterNested || beforeFile != afterFile || beforeHash != afterHash)
                throw new IOException($"同盘移动前后节点或内容不一致 {format}");
            var archive = ArchiveVolumeResolver.ResolveOutputFiles(Path.Combine(fixture, "archives", "tree." + format))[0];
            var extractedDirectory = Path.Combine(fixture, "verify");
            Directory.CreateDirectory(extractedDirectory);
            var extraction = await engine.ExtractAsync(archive, extractedDirectory, new ArchiveOptions { ArchiveFormat = format });
            var restored = Directory.GetFiles(extractedDirectory, "payload.txt", SearchOption.AllDirectories).Single();
            if (!extraction.Success || await HashFileAsync(restored) != beforeHash)
                throw new IOException($"移动后归档往返不一致 {format}");
            results.Add(new
            {
                Format = format, BeforeRoot = beforeRoot, AfterRoot = afterRoot,
                BeforeNested = beforeNested, AfterNested = afterNested,
                BeforeFile = beforeFile, AfterFile = afterFile,
                ContentHash = afterHash, SameDeviceAndInode = true, RoundTripVerified = true
            });
            Directory.Delete(fixture, true);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { Sample = "move-identity", Supported = true, Results = results }));
    }

    private static string GetFileIdentity(string path)
    {
        var start = new ProcessStartInfo("stat")
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add("-c"); start.ArgumentList.Add("%d:%i"); start.ArgumentList.Add("--"); start.ArgumentList.Add(path);
        using var process = Process.Start(start) ?? throw new IOException("无法启动 stat");
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        if (process.ExitCode != 0 || output.Length == 0) throw new IOException("无法读取文件节点：" + path);
        return output;
    }

    private static async Task<string> HashFileAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream));
    }

    private static async Task<long?> MeasurePeakWorkingSetAsync(Func<Task> action)
    {
        var process = Process.GetCurrentProcess();
        var peak = process.WorkingSet64;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    peak = Math.Max(peak, process.WorkingSet64);
                    await Task.Delay(10, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        });
        try { await action().ConfigureAwait(false); }
        finally
        {
            stop.Cancel();
            await sampler.ConfigureAwait(false);
            process.Dispose();
        }
        return peak;
    }

    private sealed class UpdateAuditEngine(IArchiveEngine inner, string original, string oldHash) : IArchiveEngine
    {
        internal bool OriginalStillOldBeforeProof { get; private set; }
        public async Task<ArchiveResult> CompressAsync(string input, string output, ArchiveOptions options, CancellationToken token = default) =>
            await inner.CompressAsync(input, output, options, token).ConfigureAwait(false);
        public async Task<ArchiveResult> ExtractAsync(string archivePath, string outputDir, ArchiveOptions options, CancellationToken token = default)
        {
            if (!OriginalStillOldBeforeProof && File.Exists(original))
                OriginalStillOldBeforeProof = await HashFileAsync(original).ConfigureAwait(false) == oldHash;
            return await inner.ExtractAsync(archivePath, outputDir, options, token).ConfigureAwait(false);
        }
        public bool IsAvailable() => inner.IsAvailable();
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => inner.IsAvailableAsync(cancellationToken);
    }

    private sealed class Sink(List<OperationProgressInfo> list) : IProgress<OperationProgressInfo>
    { public void Report(OperationProgressInfo value) => list.Add(value); }

    private sealed class CaptureLogger : ILogger
    {
        private readonly object _gate = new();
        private readonly List<string> _lines = [];
        private readonly List<PhaseIoSample> _phaseIo = [];
        private ProcessTreeIoMonitor? _monitor;
        private ProcessTreeSnapshot _ioStart = new(0, 0, 0);
        private ProcessTreeSnapshot _lastPhaseIo = new(0, 0, 0);

        public void BeginOperation()
        {
            ProcessTreeIoMonitor? old;
            lock (_gate)
            {
                _lines.Clear(); _phaseIo.Clear(); old = _monitor; _monitor = new ProcessTreeIoMonitor();
                _ioStart = _monitor.Snapshot(); _lastPhaseIo = _ioStart;
            }
            old?.Dispose();
        }

        public OperationMeasurement EndOperation()
        {
            ProcessTreeIoMonitor? old;
            OperationMeasurement result;
            lock (_gate)
            {
                if (_monitor is null) return new(new(null, null), null);
                var end = _monitor.Snapshot();
                result = new OperationMeasurement(end.Subtract(_ioStart), _monitor.PeakWorkingSetBytes);
                old = _monitor; _monitor = null;
            }
            old.Dispose();
            return result;
        }

        public string[] Snapshot() { lock (_gate) return _lines.ToArray(); }
        public PhaseIoSample[] PhaseIoSnapshot() { lock (_gate) return _phaseIo.ToArray(); }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
        {
            var message = format(state, ex);
            lock (_gate)
            {
                _lines.Add(message);
                if (message.StartsWith("PHASE name=", StringComparison.Ordinal) && _monitor is not null)
                {
                    var current = _monitor.Snapshot();
                    var name = message.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .FirstOrDefault(field => field.StartsWith("name=", StringComparison.Ordinal))?[5..];
                    _phaseIo.Add(new(name, current.Subtract(_lastPhaseIo), current.WorkingSetBytes,
                        Process.GetCurrentProcess().WorkingSet64, GC.GetTotalMemory(false)));
                    _lastPhaseIo = current;
                }
            }
        }
    }

    private sealed class ProcessTreeIoMonitor : IDisposable
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<int, ProcessIo> _last = [];
        private readonly Task? _sampler;
        private long _readBytes;
        private long _writeBytes;
        private long _peakWorkingSetBytes;
        private bool _disposed;

        internal ProcessTreeIoMonitor()
        {
            if (!OperatingSystem.IsLinux()) return;
            Sample();
            _sampler = Task.Run(SampleLoopAsync);
        }

        internal long? PeakWorkingSetBytes => OperatingSystem.IsLinux() ? Volatile.Read(ref _peakWorkingSetBytes) : null;

        internal ProcessTreeSnapshot Snapshot()
        {
            if (OperatingSystem.IsLinux()) Sample();
            lock (_gate) return new(_readBytes, _writeBytes, _peakWorkingSetBytes);
        }

        private async Task SampleLoopAsync()
        {
            try
            {
                while (true)
                {
                    await Task.Delay(10, _stop.Token).ConfigureAwait(false);
                    Sample();
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        }

        private void Sample()
        {
            lock (_gate)
            {
                if (_disposed) return;
                var currentRss = 0L;
                foreach (var processId in EnumerateProcessTree(Environment.ProcessId))
                {
                    var current = ProcessIo.Read(processId);
                    if (current is null) continue;
                    if (_last.TryGetValue(processId, out var previous))
                    {
                        _readBytes += Math.Max(0, current.Value.ReadBytes - previous.ReadBytes);
                        _writeBytes += Math.Max(0, current.Value.WriteBytes - previous.WriteBytes);
                    }
                    _last[processId] = current.Value;
                    currentRss += ReadResidentBytes(processId);
                }
                _peakWorkingSetBytes = Math.Max(_peakWorkingSetBytes, currentRss);
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _sampler?.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            Sample();
            lock (_gate) _disposed = true;
            _stop.Dispose();
        }

        private static IEnumerable<int> EnumerateProcessTree(int root)
        {
            var seen = new HashSet<int>();
            var pending = new Stack<int>(); pending.Push(root);
            while (pending.TryPop(out var processId))
            {
                if (!seen.Add(processId)) continue;
                yield return processId;
                try
                {
                    var path = $"/proc/{processId}/task/{processId}/children";
                    foreach (var item in File.ReadAllText(path).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        if (int.TryParse(item, out var child)) pending.Push(child);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static long ReadResidentBytes(int processId)
        {
            try
            {
                foreach (var line in File.ReadLines($"/proc/{processId}/status"))
                {
                    if (!line.StartsWith("VmRSS:", StringComparison.Ordinal)) continue;
                    var fields = line.Substring(6).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    return long.TryParse(fields[0], out var kib) ? kib * 1024 : 0;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return 0;
        }
    }

    private readonly record struct ProcessIo(long ReadBytes, long WriteBytes)
    {
        internal static ProcessIo? Read(int processId)
        {
            try
            {
                long? read = null, write = null;
                foreach (var line in File.ReadLines($"/proc/{processId}/io"))
                {
                    var colon = line.IndexOf(':');
                    if (colon < 0 || !long.TryParse(line.AsSpan(colon + 1).Trim(), out var value)) continue;
                    if (line.StartsWith("read_bytes:", StringComparison.Ordinal)) read = value;
                    else if (line.StartsWith("write_bytes:", StringComparison.Ordinal)) write = value;
                }
                return read.HasValue && write.HasValue ? new(read.Value, write.Value) : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }

    private sealed record IoDelta(long? ReadBytes, long? WriteBytes);
    private sealed record ProcessTreeSnapshot(long ReadBytes, long WriteBytes, long WorkingSetBytes)
    {
        internal IoDelta Subtract(ProcessTreeSnapshot previous) => new(
            Math.Max(0, ReadBytes - previous.ReadBytes), Math.Max(0, WriteBytes - previous.WriteBytes));
    }
    private sealed record OperationMeasurement(IoDelta IoBytes, long? PeakWorkingSetBytes);
    private sealed record PhaseIoSample(string? Phase, IoDelta IoBytes, long ProcessTreeWorkingSetBytes,
        long ApplicationWorkingSetBytes, long ManagedHeapBytes);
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
