using BatchCompress.Avalonia.Core.Services;
using System.Text.Json.Nodes;

internal static partial class Program
{
    private static Task TestWorkspaceLeaseCleanup()
    {
        var root = CreateBoundaryRoot();
        try
        {
            string Reference() => Path.Combine(root, $"workspace-{Guid.NewGuid():N}.json");
            var stale = Reference();
            var active = Reference();
            var registered = Reference();
            var nonempty = Reference();
            var unknown = Path.Combine(root, "workspace-not-a-guid.json.lock");
            var outputLock = Path.Combine(root, "a.7z.batchcompress-transaction.json.lock");
            File.WriteAllBytes(stale + ".lock", []);
            File.WriteAllBytes(registered + ".lock", []);
            File.WriteAllText(registered, "待确认");
            File.WriteAllText(nonempty + ".lock", "不要删除");
            File.WriteAllBytes(unknown, []);
            File.WriteAllBytes(outputLock, []);
            // 活动持有者尚未写登记时，不能误清空锁路径。
            using (var lease = new WorkspaceLease(active, create: true))
            {
                AssertEqual(1, WorkspaceLease.Sweep(root, CancellationToken.None));
                Assert(!File.Exists(stale + ".lock") && File.Exists(active + ".lock"), "仅回收无主租约");
                AssertThrows<IOException>(() => new WorkspaceLease(active, create: true));
                Assert(File.Exists(registered + ".lock") && File.Exists(unknown) && File.Exists(outputLock), "保留有登记或不归工作区管理的锁");
                AssertEqual("不要删除", File.ReadAllText(nonempty + ".lock"));
            }
            Assert(!File.Exists(active + ".lock"), "正常退出时清理自己的空租约");
            // 同一个路径再次创建，活动状态和恢复路径均以新持有者为准。
            using (var next = new WorkspaceLease(active, create: true))
            {
                File.WriteAllText(active, "未完成");
                AssertThrows<IOException>(() => new WorkspaceLease(active, create: false));
            }
            Assert(File.Exists(active + ".lock"), "等待接管时保留租约");
            using (var recovery = new WorkspaceLease(active, create: false))
            {
                File.Delete(active);
                AssertEqual(0, WorkspaceLease.Sweep(root, CancellationToken.None));
                Assert(File.Exists(active + ".lock"), "接管尚未结束时保留租约");
            }
            Assert(!File.Exists(active + ".lock"), "接管完成后清理租约");
            AssertThrows<IOException>(() => new WorkspaceLease(active, create: false));
            Assert(!File.Exists(active + ".lock"), "过期的接管请求不得新建空租约");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            AssertThrows<OperationCanceledException>(() => WorkspaceLease.Sweep(root, cancellation.Token));
            return Task.CompletedTask;
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestLegacyWorkspaceProtection()
    {
        var root = CreateBoundaryRoot();
        var output = Path.Combine(root, "old.7z");
        var id = Guid.NewGuid().ToString("N");
        var workspace = Path.Combine(root, ".batchcompress-update-" + id);
        var reference = Path.Combine(CompressionWorkspaceRegistration.Registry, "workspace-" + id + ".json");
        try
        {
            using (var registration = new CompressionWorkspaceRegistration(output, workspace))
                Directory.CreateDirectory(workspace);
            var original = File.ReadAllText(reference);
            var payload = Path.Combine(workspace, "payload");
            File.WriteAllText(payload, "old");
            var service = new RecoveryManagementService();
            var pending = Path.Combine(workspace, ".batchcompress-source-" + id + ".pending");
            foreach (var kind in new[] { "snapshot", "pending", "inputs" })
            {
                var entry = JsonNode.Parse(original)!;
                if (kind == "snapshot") entry["RecoverySnapshot"] = payload;
                else if (kind == "pending") File.WriteAllBytes(pending, []);
                else
                {
                    File.Delete(pending);
                    Directory.CreateDirectory(Path.Combine(workspace, "inputs"));
                }
                File.WriteAllText(reference, entry.ToJsonString());
                var messages = new List<string>();
                CompressionWorkspaceRegistration.Recover(output, messages.Add, null, CancellationToken.None);
                Assert(messages.Any(message => message.Contains("旧版来源恢复")), "旧版未完成登记须提示人工处理");
                AssertEqual("old", File.ReadAllText(payload));
                var record = (await service.ScanAsync(root)).Single(r => r.Reference == reference);
                Assert(!record.CanRestore && record.Detail.Contains("旧版来源恢复"), "旧记录须只读展示");
                await AssertThrowsAsync<IOException>(service.RestoreAsync(record));
            }
        }
        finally
        {
            File.Delete(reference); File.Delete(reference + ".lock");
            Directory.Delete(root, true);
        }
    }
}
