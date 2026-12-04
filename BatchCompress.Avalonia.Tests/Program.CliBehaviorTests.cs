using System;
using System.IO;
using System.Threading.Tasks;
using BatchCompress.Avalonia;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Localization;

// WorkBuddy, 2026-11-16：0.8.13——命令行行为回归：
// 1) 显式 --lang 标记必须保留到图形界面初始化，不能被系统语言检测覆盖；
// 2) 来源缺失改为逐项计数后，解析层不能因为路径不存在而提前失败（解析本身不查存在性）。
internal static partial class Program
{
    private static Task TestExplicitLanguageFlagSurvivesToGui()
    {
        var service = LocalizationService.Instance;
        var originalLanguage = service.CurrentLanguage;
        try
        {
            var withLanguage = CommandLineHandler.ParseArguments(
                ["compress", "--lang", "de", "-i", "/tmp/a", "-o", "/tmp/b"]);
            Assert(withLanguage.Success, "带 --lang 的参数应解析成功");
            Assert(withLanguage.LanguageExplicitlySet, "解析结果必须携带显式语言标记");
            Assert(service.LanguageExplicitlySet, "显式 --lang 必须置位 LanguageExplicitlySet");
            AssertEqual("de", service.CurrentLanguage);

            // 下一次解析没有 --lang 时必须清除标记，避免静态状态残留。
            var withoutLanguage = CommandLineHandler.ParseArguments(
                ["compress", "-i", "/tmp/a", "-o", "/tmp/b"]);
            Assert(withoutLanguage.Success, "不带 --lang 的参数应解析成功");
            Assert(!withoutLanguage.LanguageExplicitlySet, "未指定 --lang 时解析结果不得置位显式语言标记");
            Assert(!service.LanguageExplicitlySet, "未指定 --lang 时不得保留上一次的显式标记");

            // 界面构造函数必须读取该标记；否则系统语言检测会覆盖命令行指定的语言。
            var viewModel = File.ReadAllText(
                Path.Combine(FindRepositoryRoot(), "ViewModels", "MainWindowViewModel.cs"));
            Assert(viewModel.Contains("LanguageExplicitlySet", StringComparison.Ordinal),
                "界面初始化未检查显式语言标记");
        }
        finally
        {
            service.CurrentLanguage = originalLanguage;
            service.LanguageExplicitlySet = false;
        }

        return Task.CompletedTask;
    }

    // Gemini 4 Hydrogen, 2026-11-27：批次 47——CLI extract --dry-run 分卷缺漏/缺首卷/有效归档一致性守护。
    private static async Task TestExtractDryRunPreflightValidation()
    {
        var work = Path.Combine(Path.GetTempPath(), $"bc-extract-dryrun-{Guid.NewGuid():N}");
        var srcBroken = Path.Combine(work, "broken");
        var srcNoFirst = Path.Combine(work, "no-first");
        var srcValid = Path.Combine(work, "valid");
        var outNever = Path.Combine(work, "never-created-out");
        Directory.CreateDirectory(srcBroken);
        Directory.CreateDirectory(srcNoFirst);
        Directory.CreateDirectory(srcValid);

        try
        {
            var vol1 = Path.Combine(srcBroken, "broken.7z.001");
            var vol3 = Path.Combine(srcBroken, "broken.7z.003");
            File.WriteAllText(vol1, "v1");
            File.WriteAllText(vol3, "v3");

            var onlySecond = Path.Combine(srcNoFirst, "lonely.7z.002");
            File.WriteAllText(onlySecond, "v2");

            var validArchive = Path.Combine(srcValid, "ok.7z");
            File.WriteAllText(validArchive, "ok");

            var logPath = Path.Combine(work, "dryrun.log");
            using (var logger = new FileLoggerService(logPath))
            {
                var brokenRunner = new HeadlessBatchRunner(
                    new CommandLineOptions
                    {
                        Decompress = true,
                        DryRun = true,
                        InputPaths = [vol1],
                        OutputPath = outNever,
                        Extension = "7z"
                    },
                    logger);
                AssertEqual(2, await brokenRunner.RunAsync());
                Assert(!Directory.Exists(outNever), "缺卷解压 --dry-run 绝不能创建输出目录");

                var noFirstRunner = new HeadlessBatchRunner(
                    new CommandLineOptions
                    {
                        Decompress = true,
                        DryRun = true,
                        InputPaths = [onlySecond],
                        OutputPath = outNever,
                        Extension = "7z"
                    },
                    logger);
                AssertEqual(2, await noFirstRunner.RunAsync());
                Assert(!Directory.Exists(outNever), "缺首卷解压 --dry-run 绝不能创建输出目录");

                var validRunner = new HeadlessBatchRunner(
                    new CommandLineOptions
                    {
                        Decompress = true,
                        DryRun = true,
                        InputPaths = [validArchive],
                        OutputPath = outNever,
                        Extension = "7z"
                    },
                    logger);
                AssertEqual(0, await validRunner.RunAsync());
                Assert(!Directory.Exists(outNever), "有效归档解压 --dry-run 绝不能创建输出目录");
            }
        }
        finally
        {
            if (Directory.Exists(work))
            {
                Directory.Delete(work, recursive: true);
            }
        }
    }

    // 批次 48（v0.8.38）——验证 Core 警告、诊断导出与无界面通知在 JSON/Quiet 模式下绝不污染 stdout。
    private static async Task TestStdoutZeroPollutionInJsonAndQuietModes()
    {
        var work = Path.Combine(Path.GetTempPath(), $"bc-stdout-zero-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);

        var origOut = Console.Out;
        var origErr = Console.Error;

        try
        {
            var outWriter = new StringWriter();
            var errWriter = new StringWriter();
            Console.SetOut(outWriter);
            Console.SetError(errWriter);

            // 1. FileLoggerService gzip 失败告警必须走 stderr，不得写 stdout。
            var gzOk = FileLoggerService.TryCompressFileToGzip(
                Path.Combine(work, "does-not-exist.log"),
                Path.Combine(work, "target.gz"));
            Assert(!gzOk, "缺失源文件时 TryCompressFileToGzip 应返回 false");
            AssertEqual(string.Empty, outWriter.ToString());
            Assert(errWriter.ToString().Contains("Warning:", StringComparison.Ordinal),
                "FileLoggerService 异常告警应写到 stderr");

            // 2. EnclosureConfigService 保存受阻时告警必须走 stderr，不得写 stdout。
            outWriter.GetStringBuilder().Clear();
            errWriter.GetStringBuilder().Clear();
            var blockerFile = Path.Combine(work, "enclosure-blocker");
            File.WriteAllText(blockerFile, "blocker");
            var enclosure = new EnclosureConfigService(Path.Combine(blockerFile, "enclosures.txt"));
            var saved = enclosure.SaveEnclosuresText("test");
            Assert(!saved, "父路径被文件占用时 SaveEnclosuresText 应返回 false");
            AssertEqual(string.Empty, outWriter.ToString());
            Assert(errWriter.ToString().Contains("Warning:", StringComparison.Ordinal),
                "EnclosureConfigService 保存失败告警应写到 stderr");

            // 3. --export-diagnostics 在 json 模式下提示走 stderr，stdout 为空。
            outWriter.GetStringBuilder().Clear();
            errWriter.GetStringBuilder().Clear();
            var logPath = Path.Combine(work, "runner.log");
            var diagZipJson = Path.Combine(work, "diag-json.zip");
            var diagZipQuiet = Path.Combine(work, "diag-quiet.zip");
            using (var logger = new FileLoggerService(logPath))
            {
                var jsonRunner = new HeadlessBatchRunner(
                    new CommandLineOptions
                    {
                        ExportDiagnosticsPath = diagZipJson,
                        OutputFormat = "json"
                    },
                    logger);
                AssertEqual(0, await jsonRunner.RunAsync());
                AssertEqual(string.Empty, outWriter.ToString());
                Assert(errWriter.ToString().Contains(diagZipJson, StringComparison.Ordinal),
                    "json 模式下诊断导出提示必须走 stderr");

                // 4. --export-diagnostics 在 quiet 模式下保持 stdout 与 stderr 全静默。
                outWriter.GetStringBuilder().Clear();
                errWriter.GetStringBuilder().Clear();
                var quietRunner = new HeadlessBatchRunner(
                    new CommandLineOptions
                    {
                        ExportDiagnosticsPath = diagZipQuiet,
                        Quiet = true
                    },
                    logger);
                AssertEqual(0, await quietRunner.RunAsync());
                AssertEqual(string.Empty, outWriter.ToString());
                AssertEqual(string.Empty, errWriter.ToString());

                // 5. HeadlessSystemIntegration 通过回调路由器发送通知时不触及 stdout。
                outWriter.GetStringBuilder().Clear();
                errWriter.GetStringBuilder().Clear();
                var integration = new HeadlessSystemIntegration(logger, message => Console.Error.WriteLine(message));
                integration.ShowNotification("Done", "1 ok");
                AssertEqual(string.Empty, outWriter.ToString());
                Assert(errWriter.ToString().Contains("[Done] 1 ok", StringComparison.Ordinal),
                    "HeadlessSystemIntegration.ShowNotification 应通过传入路由写到 stderr");
            }
        }
        finally
        {
            Console.SetOut(origOut);
            Console.SetError(origErr);
            if (Directory.Exists(work))
            {
                Directory.Delete(work, recursive: true);
            }
        }
    }
}
