using BatchCompress.Avalonia;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Localization;

internal static partial class Program
{
    // 故意使用不可解压的短内容，确保预检只查看卷名、不会读取内容或启动引擎。
    private static async Task TestVolumePreflightNotice()
    {
        var root = CreateBoundaryRoot();
        var output = Path.Combine(root, "not-created");
        var notice = LocalizationService.Instance.Strings.PreflightVolumeNotice;
        string Volume(string name)
        {
            var path = Path.Combine(root, name);
            File.WriteAllText(path, "stub");
            return path;
        }

        GuiPreflightSummary Preview(params string[] paths) => GuiPreflightService.InspectDecompression(
            paths.Select(path => new FileEntry { FilePath = path }),
            new() { OutputPath = output, SkipAlreadyProcessed = true }, 1);
        int Count(string value) => value.Split(notice, StringSplitOptions.None).Length - 1;

        var originalOut = Console.Out;
        var originalError = Console.Error;
        try
        {
            var single = Volume("plain.7z");
            var first = Volume("group.7z.001");
            var second = Volume("group.7z.002");
            var lone = Volume("lone.7z.001");
            var missing = Volume("gap.7z.001");
            Volume("gap.7z.003");
            var mix = Preview(second, first, lone, single);
            Assert(mix.CanExecute && mix.IssueCount == 0 && mix.ReadyCount == 3 && mix.SkippedCount == 1,
                "分卷提示不得改变折叠、计数或执行资格");
            AssertEqual(1, Count(mix.SummaryText));
            foreach (var path in new[] { lone, Volume("file.zip.001"), Volume("file.part01.rar") })
                AssertEqual(1, Count(Preview(path).SummaryText));
            var processed = Volume("done【已解压】.7z.001");
            AssertEqual(0, Count(Preview(single, processed).SummaryText));
            AssertEqual(0, Count(Preview(lone, missing).SummaryText));
            Assert(!Preview(missing).CanExecute && Count(Preview(missing).SummaryText) == 0, "缺号仍应阻断");
            AssertThrows<OperationCanceledException>(() => GuiPreflightService.InspectDecompression(
                [new() { FilePath = first }], new() { OutputPath = output }, 1, new CancellationToken(true)));

            using var logger = new FileLoggerService(Path.Combine(root, "preview.log"));
            async Task CheckCli(string[] files, int code, int expected, bool json = false, bool quiet = false)
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                Console.SetOut(stdout);
                Console.SetError(stderr);
                try
                {
                    var runner = new HeadlessBatchRunner(new CommandLineOptions
                    {
                        Decompress = true, DryRun = true, InputPaths = files, OutputPath = output,
                        Extension = "7z", OutputFormat = json ? "json" : "text", Quiet = quiet
                    }, logger);
                    AssertEqual(code, await runner.RunAsync());
                    AssertEqual(json ? 0 : expected, Count(stdout.ToString()));
                    AssertEqual(json ? expected : 0, Count(stderr.ToString()));
                }
                finally
                {
                    Console.SetOut(originalOut);
                    Console.SetError(originalError);
                }
            }

            await CheckCli([second, first, lone, single], 0, 1);
            await CheckCli([lone], 0, 1, json: true);
            await CheckCli([lone], 0, 0, quiet: true);
            await CheckCli([single], 0, 0);
            await CheckCli([processed], 0, 0);
            await CheckCli([missing], 2, 0);
            await CheckCli([lone, missing], 2, 0);
            Assert(!Directory.Exists(output), "分卷预检不应创建输出目录");
        }
        finally { Directory.Delete(root, true); }
    }
}
