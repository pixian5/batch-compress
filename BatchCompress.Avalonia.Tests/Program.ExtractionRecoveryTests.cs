using System.Diagnostics;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Core.Services.Pipeline;

internal static partial class Program
{
    private static async Task TestInterruptedExtractionRecovery()
    {
        var root = Path.Combine(Path.GetTempPath(), $"bc-extract-restart-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            foreach (var phase in new[] { "backup", "published", "rollback", "torn-record", "committed", "retired" })
            {
                var fixture = Path.Combine(root, phase);
                Directory.CreateDirectory(fixture);
                await RunInterruptedExtractionChild(fixture, phase);
                var output = Path.Combine(fixture, "out");
                var retryOutput = phase == "published" ? Path.Combine(output, "other") : output;
                var registry = Path.Combine(fixture, "registry");
                var warnings = new List<string>();
                using (var retry = new ExtractionOutputTransaction(retryOutput, warnings.Add, registryDirectory: registry))
                {
                    File.WriteAllText(Path.Combine(retry.StagingDirectory, "success.txt"), "retry result");
                    await retry.CommitAsync(ExistingFileMode.Overwrite, false, CancellationToken.None);
                }

                var committed = phase is "committed" or "retired";
                AssertEqual(committed ? "new copy" : "original copy", File.ReadAllText(Path.Combine(output, "same.txt")));
                AssertEqual(committed, File.Exists(Path.Combine(output, "created", "new.txt")));
                if (!committed) Assert(!Directory.Exists(Path.Combine(output, "created")), "回滚应清除本次创建的空目录");
                AssertEqual("untouched", File.ReadAllText(Path.Combine(output, "keep.txt")));
                AssertEqual("retry result", File.ReadAllText(Path.Combine(retryOutput, "success.txt")));
                Assert(!Directory.EnumerateFileSystemEntries(registry).Any(), "恢复后应清除本地登记");
                Assert(Directory.Exists(Path.Combine(output, UnregisteredWorkspace)), "普通文件目录不得被当作事务记录清除");
                AssertEqual(!committed, warnings.Any(message => message.Contains("正在恢复")));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private const string UnregisteredWorkspace = ".batchcompress-extract-11111111111111111111111111111111";

    private static async Task RunInterruptedExtractionChild(string fixture, string phase)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("找不到测试进程");
        var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            startInfo.ArgumentList.Add(typeof(Program).Assembly.Location);
        startInfo.ArgumentList.Add("--exercise-extraction-interruption");
        startInfo.ArgumentList.Add(FileSystemPathIdentity.ResolveBestEffort(fixture));
        startInfo.ArgumentList.Add(phase);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动中断夹具");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
            throw;
        }
        AssertEqual(73, process.ExitCode);
    }

    private static int InterruptExtractionFixture(string fixture, string phase)
    {
        // 子进程退出时不释放锁，验证后续进程可以取得遗弃的提交锁。
        using var lease = ExtractionRecoveryJournal.Lock(CancellationToken.None);
        var output = Path.Combine(fixture, "out");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "keep.txt"), "untouched");
        var unregistered = Path.Combine(output, UnregisteredWorkspace);
        Directory.CreateDirectory(unregistered);
        using (var journal = new ExtractionRecoveryJournal(unregistered, output)) journal.MarkCommitted();
        var target = Path.Combine(output, "same.txt");
        File.WriteAllText(target, "original copy");

        var workspace = Path.Combine(output, ExtractionRecoveryJournal.WorkspacePrefix + Guid.NewGuid().ToString("N"));
        var staging = Path.Combine(workspace, "files");
        var source = Path.Combine(staging, "same.txt");
        var backup = Path.Combine(workspace, "backup-0");
        Directory.CreateDirectory(staging);
        File.WriteAllText(source, "new copy");
        using (var journal = new ExtractionRecoveryJournal(workspace, output))
        {
            ExtractionRecoveryJournal.Register(Path.Combine(fixture, "registry"), workspace, output);
            journal.Append(new ExtractionRecoveryJournal.Entry("move", target, source, backup));
            File.Move(target, backup);
            if (phase == "backup") Environment.Exit(73);

            File.Move(source, target);
            var directory = Path.Combine(output, "created");
            journal.Append(new ExtractionRecoveryJournal.Entry("mkdir", directory));
            Directory.CreateDirectory(directory);
            var newSource = Path.Combine(staging, "new.txt");
            var newTarget = Path.Combine(directory, "new.txt");
            File.WriteAllText(newSource, "new file");
            journal.Append(new ExtractionRecoveryJournal.Entry("move", newTarget, newSource));
            File.Move(newSource, newTarget);
            if (phase == "rollback")
            {
                // 恢复已完成一个移动后进程再次终止，下一次应能重复回放。
                File.Move(newTarget, newSource);
                File.Move(target, source);
                File.Move(backup, target);
            }
            if (phase is "committed" or "retired") journal.MarkCommitted();
            if (phase is not ("retired" or "torn-record")) Environment.Exit(73);
        }
        if (phase == "torn-record")
        {
            File.AppendAllText(Path.Combine(workspace, "recovery.jsonl"), "{\"Kind\":\"move\"");
            Environment.Exit(73);
        }
        Directory.Move(workspace, workspace + ".cleanup");
        Environment.Exit(73);
        return 1;
    }
}
