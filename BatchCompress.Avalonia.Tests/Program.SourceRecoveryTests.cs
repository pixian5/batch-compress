using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Core.Services.Pipeline;

internal static partial class Program
{
    // 构造真实登记、冻结依赖及同卷隔离区。一个大文件仍在，缺失一个文件和一棵子树。
    private sealed class RecoveryTree(string root, CompressionWorkspaceRegistration.Registration record) : IDisposable
    {
        internal const int KeptBytes = 4 * 1024 * 1024;
        internal const int FirstBytes = 256 * 1024;
        internal const int SecondBytes = 128 * 1024;
        internal string Root => root;
        internal string Source => record.OriginalSource!;
        internal string Frozen => record.RecoverySnapshot!;
        internal string Quarantine => record.Workspace;
        internal string Isolated => Path.Combine(Quarantine, "tree");
        internal List<string> Log { get; } = [];
        internal long CopiedBytes { get; private set; }

        internal static async Task<RecoveryTree> Create(bool full = false)
        {
            var root = CreateBoundaryRoot();
            var source = Path.Combine(root, "tree");
            var branch = Path.Combine(source, "nested", "branch");
            Directory.CreateDirectory(Path.Combine(branch, "empty"));
            var kept = Path.Combine(source, "keep.bin");
            var first = Path.Combine(source, "lost.bin");
            var second = Path.Combine(branch, "second.bin");
            File.WriteAllBytes(kept, new byte[KeptBytes]);
            File.WriteAllBytes(first, Enumerable.Repeat((byte)7, FirstBytes).ToArray());
            File.WriteAllBytes(second, Enumerable.Repeat((byte)9, SecondBytes).ToArray());
            if (full)
                foreach (var path in new[] { source, kept, first, branch, second })
                    File.WriteAllText(path + ":user-stream", Path.GetFileName(path));
            var output = Path.Combine(root, "out", "tree.7z");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, "verified archive");
            using var workspace = new CompressionUpdateWorkspace(output, _ => { });
            var snapshot = await CompressionSourceSnapshot.CopyAsync(source,
                Path.Combine(workspace.TemporaryDirectory, "inputs"), CancellationToken.None, full);
            var quarantine = Directory.CreateDirectory(Path.Combine(root, ".batchcompress-source-" + Guid.NewGuid().ToString("N"))).FullName;
            using var registration = new CompressionWorkspaceRegistration(output, quarantine, originalSource: source, recoverySnapshot: snapshot);
            var fixture = new RecoveryTree(root, registration.Record);
            Directory.Move(source, fixture.Isolated);
            File.Delete(Path.Combine(fixture.Isolated, "lost.bin"));
            Directory.Delete(Path.Combine(fixture.Isolated, "nested", "branch"), true);
            return fixture;
        }

        internal void Recover(Action<string>? intercept = null, CancellationToken token = default)
        {
            CopiedBytes = 0;
            CompressionWorkspaceRegistration.Recover(record.Output, message =>
            {
                Log.Add(message);
                const string prefix = "来源恢复复制完成：";
                if (message.StartsWith(prefix, StringComparison.Ordinal))
                {
                    // 实测已关闭暂存文件的主数据长度，不用计划值或整盘剩余空间推算。
                    CopiedBytes += CompressionSourceSnapshot.Enumerate(message[prefix.Length..]).Where(File.Exists)
                        .Sum(path => new FileInfo(path).Length);
                }
                intercept?.Invoke(message);
            }, null, token);
        }

        internal void CheckCompleted(long expectedBytes)
        {
            Assert(SourceRecovery.CanReturnOriginal(Source, record, Log.Add, CancellationToken.None), string.Join(Environment.NewLine, Log));
            AssertEqual(expectedBytes, CopiedBytes);
            AssertEqual("verified archive", File.ReadAllText(record.Output));
            Assert(Directory.Exists(Path.Combine(Source, "nested", "branch", "empty")), "缺失子树中的空目录应恢复");
            Assert(!Directory.EnumerateDirectories(root, ".batchcompress-*", SearchOption.AllDirectories).Any(), "工作区未清理");
            Recover();
            AssertEqual(0L, CopiedBytes);
        }

        public void Dispose() => CompressionSourceSnapshot.DeleteTree(root);
    }

    private static async Task TestRecoveryReusesVerifiedFiles()
    {
        using var fixture = await RecoveryTree.Create();
        fixture.Recover();
        fixture.CheckCompleted(RecoveryTree.FirstBytes + RecoveryTree.SecondBytes);
    }

    private static async Task TestRecoveryReusesFullData()
    {
        if (!OperatingSystem.IsWindows()) throw new TestSkippedException("需 Windows 备用流");
        using var fixture = await RecoveryTree.Create(full: true);
        // 即便计划复用原件，也须识别冻结副本上等长改写的用户流。
        var kept = Path.Combine(fixture.Frozen, "keep.bin");
        var stamp = File.GetLastWriteTimeUtc(kept);
        File.WriteAllText(kept + ":user-stream", "fake.bin");
        File.SetLastWriteTimeUtc(kept, stamp);
        fixture.Recover();
        Assert(!Directory.Exists(fixture.Source) && !File.Exists(Path.Combine(fixture.Isolated, "lost.bin")), "冻结流被改写时不应开始补齐");
        Assert(fixture.Log.Any(message => message.Contains("原始清单不符")), "应记录冻结流改写");
        File.WriteAllText(kept + ":user-stream", "keep.bin");
        File.SetLastWriteTimeUtc(kept, stamp);
        fixture.Recover();
        fixture.CheckCompleted(RecoveryTree.FirstBytes + RecoveryTree.SecondBytes);
        foreach (var path in CompressionSourceSnapshot.Enumerate(fixture.Source))
            WindowsArchiveSecurityMetadata.EnsureNoReservedStream(path);
        AssertEqual("lost.bin", File.ReadAllText(Path.Combine(fixture.Source, "lost.bin:user-stream")));
        AssertEqual("branch", File.ReadAllText(Path.Combine(fixture.Source, "nested", "branch:user-stream")));
    }

    private static async Task TestRecoveryStagingScope()
    {
        using var fixture = await RecoveryTree.Create();
        await RunBoundaryChild("--exercise-workspace-crash", fixture.Root, "repair-copy");
        var abandoned = Directory.EnumerateDirectories(fixture.Quarantine, ".batchcompress-update-*").Single();
        var unknown = Directory.CreateDirectory(Path.Combine(fixture.Quarantine, ".batchcompress-update-" + Guid.NewGuid().ToString("N"))).FullName;
        var foreign = Path.Combine(unknown, "foreign.txt");
        File.WriteAllText(foreign, "external data");
        // 从恢复管理只选择来源记录。相同前缀的外部目录和活动暂存均不能按名称删除。
        using (var active = new CompressionUpdateWorkspace(fixture.Isolated, _ => { }))
        {
            File.WriteAllText(active.OutputPath, "active data");
            var service = new RecoveryManagementService();
            var selected = (await service.ScanAsync(fixture.Root)).Single(r => r.Workspace == fixture.Quarantine);
            var result = await service.RestoreAsync(selected);
            Assert(!Directory.Exists(abandoned) && Directory.Exists(fixture.Source), "只回收本条登记关联的中断复制");
            AssertEqual("active data", File.ReadAllText(active.OutputPath));
            AssertEqual("external data", File.ReadAllText(foreign));
            Assert(result.Outcome != RecoveryOutcome.Completed && Directory.Exists(fixture.Frozen), "未清空隔离区前保留登记与冻结依赖");
        }
        File.Delete(foreign);
        Directory.Delete(unknown);
        fixture.Recover();
        fixture.CheckCompleted(0);
    }

    private static async Task TestRecoveryCopyFailureRetry()
    {
        foreach (var cancel in new[] { false, true })
        {
            using var fixture = await RecoveryTree.Create();
            using var cancellation = new CancellationTokenSource();
            var injected = false;
            void OnWrite(string message)
            {
                if (!message.StartsWith("来源恢复复制进度：", StringComparison.Ordinal)) return;
                injected = true;
                if (cancel) cancellation.Cancel();
                // 在实际写入首块之后注入磁盘已满错误，不占满用户的真实卷。
                else throw new IOException("测试磁盘已满", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);
            }
            if (cancel) AssertThrows<OperationCanceledException>(() => fixture.Recover(OnWrite, cancellation.Token));
            else
            {
                fixture.Recover(OnWrite);
                Assert(fixture.Log.Any(m => m.Contains("来源恢复磁盘空间不足")), "应提示释放空间并重试");
            }
            Assert(injected && !Directory.Exists(fixture.Source), "复制中断不能发布不完整目录");
            Assert(Directory.Exists(fixture.Frozen) && File.Exists(Path.Combine(fixture.Isolated, "keep.bin")), "须保留冻结副本和原件");
            Assert(!File.Exists(Path.Combine(fixture.Isolated, "lost.bin")), "不完整文件不得进入隔离区");
            Assert(!Directory.EnumerateDirectories(fixture.Quarantine, ".batchcompress-update-*").Any(), "应清理未完成写入");
            fixture.Recover();
            fixture.CheckCompleted(RecoveryTree.FirstBytes + RecoveryTree.SecondBytes);
        }
    }

    private static async Task TestRecoveryCopyCrashRetry()
    {
        foreach (var phase in new[] { "repair-copy", "repair-moved" })
        {
            using var fixture = await RecoveryTree.Create();
            await RunBoundaryChild("--exercise-workspace-crash", fixture.Root, phase);
            var stage = Directory.EnumerateDirectories(fixture.Quarantine, ".batchcompress-update-*").Single();
            Assert(!Directory.Exists(fixture.Source) && Directory.Exists(fixture.Frozen), "退出时应保留登记依赖，不发布半棵树");
            if (phase == "repair-copy")
            {
                var length = new FileInfo(Path.Combine(stage, "lost.bin")).Length;
                Assert(length is > 0 and < RecoveryTree.FirstBytes, "必须在写入部分字节时中断");
            }
            else AssertEqual((long)RecoveryTree.FirstBytes, new FileInfo(Path.Combine(fixture.Isolated, "lost.bin")).Length);
            fixture.Recover(message =>
            {
                if (message.StartsWith("来源恢复复制开始：", StringComparison.Ordinal))
                    Assert(!Directory.Exists(stage), "重试开始写入前要回收上次中断的暂存区");
            });
            fixture.CheckCompleted(phase == "repair-copy" ? RecoveryTree.FirstBytes + RecoveryTree.SecondBytes : RecoveryTree.SecondBytes);
        }
    }

    private static async Task TestRecoveryMutationDuringCopy()
    {
        foreach (var conflict in new[] { "original", "missing", "kept" })
        {
            using var fixture = await RecoveryTree.Create();
            var target = conflict == "original" ? fixture.Source : Path.Combine(fixture.Isolated, conflict == "missing" ? "lost.bin" : "keep.bin");
            var injected = false;
            var stamp = File.GetLastWriteTimeUtc(target);
            fixture.Recover(message =>
            {
                if (injected || !message.StartsWith("来源恢复复制完成：", StringComparison.Ordinal)) return;
                injected = true;
                if (conflict == "kept")
                {
                    using (var stream = File.OpenWrite(target)) stream.WriteByte(1);
                    File.SetLastWriteTimeUtc(target, stamp);
                }
                else File.WriteAllText(target, "external data");
            });
            Assert(injected && !Directory.Exists(fixture.Source) && Directory.Exists(fixture.Frozen), "冲突时不得发布或移除依赖");
            if (conflict == "kept")
            {
                using (var stream = File.OpenRead(target)) AssertEqual(1, stream.ReadByte());
                using (var stream = File.OpenWrite(target)) stream.WriteByte(0);
                File.SetLastWriteTimeUtc(target, stamp);
            }
            else
            {
                AssertEqual("external data", File.ReadAllText(target));
                File.Delete(target);
            }
            fixture.Recover();
            fixture.CheckCompleted(conflict == "missing" ? RecoveryTree.FirstBytes + RecoveryTree.SecondBytes : 0);
        }
    }
}
