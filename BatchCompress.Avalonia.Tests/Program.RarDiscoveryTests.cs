using BatchCompress.Avalonia.Core.Services;

internal static partial class Program
{
    private static async Task TestRarConsoleOnlyDiscovery()
    {
        if (!OperatingSystem.IsWindows()) throw new TestSkippedException("此回归场景针对 Windows 图形程序");

        // GPT-6, 2026-12-12：执行文件改名后仍为图形子系统，应在创建进程前拒绝。
        var image = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Assert(File.Exists(image), "缺少用于验证图形子系统识别的系统程序");
        var root = Path.Combine(Path.GetTempPath(), $"bc-rar-discover-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var configured = Environment.GetEnvironmentVariable("BATCHCOMPRESS_RAR_PATH");
        try
        {
            var alias = Path.Combine(root, "WinRAR.exe");
            var console = Path.Combine(root, "Rar.exe");
            File.Copy(image, console);
            AssertEqual(console, RarArchiveEngine.NormalizeCandidate($"\"{alias}\""));
            AssertEqual(console, RarArchiveEngine.NormalizeCandidate(console));
            var rejected = await RarArchiveEngine.TryValidateRarExecutableAsync(console, CancellationToken.None);
            Assert(!rejected.IsValid && rejected.Message.Contains("已跳过启动"), "图形文件必须在启动前拒绝");

            // 有本机 WinRAR 时，用真实的显式图形程序路径验证同目录发现。
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinRAR", "WinRAR.exe");
            if (!File.Exists(installed) || !File.Exists(Path.Combine(Path.GetDirectoryName(installed)!, "Rar.exe")))
            {
                SkipCheck("本机无标准位置 WinRAR，已验证图形子系统在启动前被拒绝");
                return;
            }
            Environment.SetEnvironmentVariable("BATCHCOMPRESS_RAR_PATH", installed);
            var engine = new RarArchiveEngine();
            Assert(await engine.IsAvailableAsync(), "显式 WinRAR.exe 路径应选用同目录 Rar.exe");
            var input = Path.Combine(root, "input.txt");
            var archive = Path.Combine(root, "output.rar");
            File.WriteAllText(input, "rar console");
            var result = await engine.CompressAsync(input, archive, new() { TestArchive = true });
            Assert(result.Success && File.Exists(archive), result.ErrorMessage ?? "RAR 命令行压缩失败");
            Assert(result.CommandLine.Contains("Rar.exe", StringComparison.OrdinalIgnoreCase) &&
                !result.CommandLine.Contains("WinRAR.exe", StringComparison.OrdinalIgnoreCase), "只应调用 Rar.exe");
        }
        finally
        {
            Environment.SetEnvironmentVariable("BATCHCOMPRESS_RAR_PATH", configured);
            Directory.Delete(root, recursive: true);
        }
    }
}
