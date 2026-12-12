using System.Diagnostics;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Core.Services.Pipeline;

internal static partial class Program
{
    private static async Task TestCleanLinuxDataDirectory()
    {
        if (!OperatingSystem.IsLinux()) throw new TestSkippedException("需要真实Linux用户目录语义");
        var root = Path.Combine(Path.GetTempPath(), "bc-data-directory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var scenario in new[] { "default", "explicit", "relative", "blocked", "cancel" })
            {
                var fixture = Path.Combine(root, scenario);
                var home = Path.Combine(fixture, "home");
                Directory.CreateDirectory(home);
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true };
                if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
                    start.ArgumentList.Add(typeof(Program).Assembly.Location);
                start.ArgumentList.Add("--exercise-data-directory");
                start.ArgumentList.Add(fixture);
                start.ArgumentList.Add(scenario);
                start.Environment["HOME"] = home;
                start.Environment.Remove("XDG_DATA_HOME");
                if (scenario == "explicit") start.Environment["XDG_DATA_HOME"] = Path.Combine(fixture, "new", "data");
                if (scenario == "relative") start.Environment["XDG_DATA_HOME"] = "relative-test-data";
                if (scenario == "blocked")
                {
                    var blocked = Path.Combine(fixture, "blocked-file");
                    File.WriteAllText(blocked, "not a directory");
                    start.Environment["XDG_DATA_HOME"] = blocked;
                }
                using var process = Process.Start(start)!;
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch { if (!process.HasExited) process.Kill(true); throw; }
                Assert(process.ExitCode == 0, $"干净数据目录{scenario}：{await stdout} {await stderr}");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<int> ExerciseDataDirectory(string fixture, string scenario)
    {
        var output = Path.Combine(fixture, "out");
        using var transaction = new ExtractionOutputTransaction(output, Console.Error.WriteLine);
        File.WriteAllText(Path.Combine(transaction.StagingDirectory, "data.txt"), "data");
        using var cts = new CancellationTokenSource();
        if (scenario == "cancel") cts.Cancel();
        try
        {
            await transaction.CommitAsync(ExistingFileMode.Overwrite, false, cts.Token);
            Assert(scenario is not ("blocked" or "cancel"), "预期失败却提交成功");
            AssertEqual("data", File.ReadAllText(Path.Combine(output, "data.txt")));
            var registry = ExtractionRecoveryJournal.DefaultRegistryDirectory();
            Assert(Directory.Exists(registry), "必须初始化恢复目录");
            AssertEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(registry));
            if (scenario != "explicit")
                Assert(registry.StartsWith(Path.Combine(Environment.GetEnvironmentVariable("HOME")!, ".local", "share")),
                    "默认和无效相对XDG路径必须回到用户主目录");
        }
        catch (IOException) when (scenario == "blocked") { Assert(!Directory.Exists(output), "登记不可用不能发布结果"); }
        catch (OperationCanceledException) when (scenario == "cancel") { Assert(!Directory.Exists(output), "取消不能创建输出"); }
        return 0;
    }
}
