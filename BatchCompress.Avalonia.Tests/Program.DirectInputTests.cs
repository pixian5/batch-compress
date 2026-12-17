using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;

internal static partial class Program
{
    private static Task TestPooledContentHash()
    {
        foreach (var length in new[] { 0, 37, 81920, 250_123 })
        {
            var content = new byte[length];
            new Random(length + 1).NextBytes(content);
            using var stream = new MemoryStream(content, writable: false);
            AssertEqual(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)),
                ExtractionContentProof.Hash(stream, CancellationToken.None));
        }

        using var cancellation = new CancellationTokenSource();
        using var cancellingStream = new CancellingReadStream(new byte[1024], cancellation);
        AssertThrows<OperationCanceledException>(() => ExtractionContentProof.Hash(cancellingStream, cancellation.Token));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        using var empty = new MemoryStream([], writable: false);
        AssertThrows<OperationCanceledException>(() => ExtractionContentProof.Hash(empty, cancelled.Token));
        return Task.CompletedTask;
    }

    private sealed class CancellingReadStream(byte[] content, CancellationTokenSource cancellation) : MemoryStream(content, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            cancellation.Cancel();
            return read;
        }
    }

    // 真实归档删除首个成员后取消。剩余成员仍在原处，归档能恢复所有文件。
    private static async Task TestDirectDeleteCancellation()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var tree = Directory.CreateDirectory(Path.Combine(root, "tree")).FullName;
            foreach (var name in new[] { "a", "b", "c" }) File.WriteAllText(Path.Combine(tree, name), name);
            var manifest = await SourceManifest.ReadAsync(tree, default);
            var engine = new SevenZipArchiveEngine();
            var archive = Path.Combine(root, "tree.7z");
            Assert((await engine.CompressAsync(tree, archive, new() { ArchiveFormat = "7z", TestArchive = true })).Success, "创建归档失败");
            using var stop = new CancellationTokenSource();
            var messages = new List<string>();
            var guard = new CompressionPostProcessGuard(archive, manifest, messages.Add, message =>
            {
                if (message.StartsWith("来源删除成员完成：")) stop.Cancel();
            });
            await guard.CaptureOutputsAsync(archive, default);
            AssertThrows<OperationCanceledException>(() => guard.Apply(new(PostProcessMode.Delete, [tree],
                "done", "tree", PostProcessItemKind.CompressionSource, false), stop.Token));
            AssertEqual(2, Directory.GetFiles(tree).Length);
            AssertEqual(0, messages.Count);
            var restored = Directory.CreateDirectory(Path.Combine(root, "restore")).FullName;
            Assert((await engine.ExtractAsync(archive, restored, new() { ArchiveFormat = "7z" })).Success, "中断后应能从包恢复");
            foreach (var name in new[] { "a", "b", "c" }) AssertEqual(name, File.ReadAllText(Path.Combine(restored, "tree", name)));
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class DirectArchiveProbe(string first, bool fail) : IArchiveEngine
    {
        public bool IsAvailable() => true;
        public bool Called { get; private set; }
        public Task<ArchiveResult> CompressAsync(string input, string output, ArchiveOptions options, CancellationToken token = default)
            => throw new InvalidOperationException();
        public Task<ArchiveResult> ExtractAsync(string input, string output, ArchiveOptions options, CancellationToken token = default)
        {
            AssertEqual(first, input);
            Assert(!Directory.EnumerateDirectories(Path.GetDirectoryName(first)!, ".batchcompress-update-*").Any(),
                "解压不得建立输入工作区");
            Called = true;
            File.WriteAllText(Path.Combine(output, "result"), "ok");
            return Task.FromResult(new ArchiveResult { Success = !fail, ExitCode = fail ? 1 : 0 });
        }
    }

    private static async Task TestDirectArchiveInputs()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var first = Path.Combine(root, "a.7z.001");
            var second = Path.Combine(root, "a.7z.002");
            File.WriteAllText(first, "first");
            File.WriteAllText(second, "second");
            foreach (var fail in new[] { true, false })
            {
                var engine = new DirectArchiveProbe(first, fail);
                var output = Path.Combine(root, "extracted");
                var results = new List<OperationProgressInfo>();
                await new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync([new() { FilePath = second }],
                    new() { OutputPath = output, Extension = "7z", DeleteSourceAfter = true },
                    new SnapshotProgress(results), CancellationToken.None);
                Assert(engine.Called, "必须直接从原始首卷读取");
                AssertEqual(fail, File.Exists(first));
                AssertEqual(fail, File.Exists(second));
                AssertEqual(!fail, File.Exists(Path.Combine(output, "result")));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // 在核验完成后制造真实的目录删除失败，确认失败日志和正常取消互不混淆。
    private static async Task TestDirectDeleteFailure()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var tree = Directory.CreateDirectory(Path.Combine(root, "tree")).FullName;
            File.WriteAllText(Path.Combine(tree, "a"), "a");
            var archive = Path.Combine(root, "data.7z");
            File.WriteAllText(archive, "data");
            var messages = new List<string>();
            var guard = new CompressionPostProcessGuard(archive, await SourceManifest.ReadAsync(tree, default), messages.Add, message =>
            {
                if (message.StartsWith("来源删除成员完成：")) File.WriteAllText(Path.Combine(tree, "extra"), "keep");
            });
            await guard.CaptureOutputsAsync(archive, default);
            var failures = guard.Apply(new(PostProcessMode.Delete, [tree], "done", "tree", PostProcessItemKind.CompressionSource, false), default);
            Assert(failures.Single().Contains(tree) && messages.Single().Contains(failures.Single()), "删除失败需记录实际目录");
            AssertEqual("keep", File.ReadAllText(Path.Combine(tree, "extra")));
            AssertEqual("data", File.ReadAllText(archive));

            var proof = await ExtractionContentProof.CaptureAsync(tree, default);
            var second = Path.Combine(root, "data.002");
            File.WriteAllText(second, "second");
            var inputs = new[] { await SourceManifest.ReadAsync(archive, default), await SourceManifest.ReadAsync(second, default) };
            messages.Clear();
            var volumes = new ExtractionPostProcessGuard(tree, proof, name => Path.Combine(tree, name), inputs, messages.Add, message =>
            {
                if (!message.StartsWith("解压来源卷删除完成：")) return;
                File.Delete(second);
                Directory.CreateDirectory(second);
            });
            var errors = volumes.Apply(new(PostProcessMode.Delete, [archive, second], "done", "test", PostProcessItemKind.DecompressionArchive, true), default);
            Assert(errors.Single().Contains(second) && messages.Single().Contains(errors.Single()), "处理分卷失败需记录实际分卷");
            AssertEqual("keep", File.ReadAllText(Path.Combine(tree, "extra")));
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestDirectVolumeInterruption()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            File.WriteAllText(Path.Combine(output, "result"), "ok");
            var proof = await ExtractionContentProof.CaptureAsync(output, default);
            var files = new[] { Path.Combine(root, "a.001"), Path.Combine(root, "a.002") };
            foreach (var file in files) File.WriteAllText(file, file);
            var inputs = await Task.WhenAll(files.Select(file => SourceManifest.ReadAsync(file, default)));
            foreach (var move in new[] { true, false })
            {
                using var stop = new CancellationTokenSource();
                var warnings = new List<string>();
                var guard = new ExtractionPostProcessGuard(output, proof, name => Path.Combine(output, name), inputs, warnings.Add, message =>
                {
                    if (message.StartsWith("解压来源卷已移动：") || message.StartsWith("解压来源卷删除完成：")) stop.Cancel();
                });
                AssertThrows<OperationCanceledException>(() => guard.Apply(new(move ? PostProcessMode.Move : PostProcessMode.Delete,
                    files, "done", "test", PostProcessItemKind.DecompressionArchive, true), stop.Token));
                AssertEqual(move, File.Exists(files[0]));
                AssertEqual(files[1], File.ReadAllText(files[1]));
                AssertEqual(0, warnings.Count);
                AssertEqual("ok", File.ReadAllText(Path.Combine(output, "result")));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static Task TestDirectWimManifest()
    {
        if (!OperatingSystem.IsWindows()) throw new TestSkippedException("需微软系统权限清单");
        var root = CreateBoundaryRoot();
        try
        {
            var file = Path.Combine(root, "中文.txt");
            File.WriteAllText(file, "source");
            File.WriteAllText(file + ":saved", "user");
            var original = FileSafetyMetadata.Read(file);
            var manifest = WindowsArchiveSecurityMetadata.ManifestPath(root);
            WindowsArchiveSecurityMetadata.WriteManifest(file, manifest, default);
            AssertEqual(original, FileSafetyMetadata.Read(file));
            Assert(!FileSafetyMetadata.AlternateStreams(file).Contains(WindowsArchiveSecurityMetadata.StreamName), "不能改写来源权限流");
            var unexpected = Path.Combine(root, "extra");
            File.WriteAllText(unexpected, "x");
            AssertThrows<IOException>(() => WindowsArchiveSecurityMetadata.Restore(root, default));
            File.Delete(unexpected);
            WindowsArchiveSecurityMetadata.Restore(root, default);
            Assert(!File.Exists(manifest), "权限清单不应发布到结果目录");
            AssertEqual("user", File.ReadAllText(file + ":saved"));
            AssertEqual(original, FileSafetyMetadata.Read(file));
        }
        finally { Directory.Delete(root, true); }
        return Task.CompletedTask;
    }

    private static async Task TestDirectHandles()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var tree = Directory.CreateDirectory(Path.Combine(root, "tree")).FullName;
            for (int i = 0; i < 320; i++) File.WriteAllText(Path.Combine(tree, i.ToString()), "x");
            var manifest = await SourceManifest.ReadAsync(tree, default);
            var proof = await ExtractionContentProof.CaptureAsync(tree, default);
            manifest.Verify(default);
            var peak = 0;
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var before = process.HandleCount;
            proof.Verify(tree, relative =>
            {
                process.Refresh();
                peak = Math.Max(peak, process.HandleCount);
                return Path.Combine(tree, relative);
            }, default);
            Assert(peak - before < 64, $"不应为每个成员一直保留句柄，增长 {peak - before}");
            AssertEqual(321, manifest.Entries.Count);
        }
        finally { Directory.Delete(root, true); }
    }
}
