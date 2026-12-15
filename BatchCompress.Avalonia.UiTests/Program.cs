using System.Diagnostics;
using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Localization;
using BatchCompress.Avalonia.ViewModels;
using BatchCompress.Avalonia.Views;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--native-background", var fixture, var language, var scale]) return RunNativeBackground(fixture, language, double.Parse(scale, System.Globalization.CultureInfo.InvariantCulture));
        if (args is ["--x11-dpi-probe", var dpiRoot, var dpiLanguage, var dpiScale]) return RunX11DpiProbe(dpiRoot, dpiLanguage, double.Parse(dpiScale, System.Globalization.CultureInfo.InvariantCulture));
        if (args is ["--x11-tray-probe", var trayRoot]) return RunX11TrayProbe(trayRoot);
        if (args is ["--x11-tray-host", var trayHostRoot]) return RunX11TrayHost(trayHostRoot);
        AppBuilder.Configure<TestApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions())
            .SetupWithoutStarting();
        try
        {
            RunAsync().GetAwaiter().GetResult();
            Console.WriteLine("PASS 无窗口真实视图、弹窗、预检、批次、取消与关窗验收");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static async Task RunAsync()
    {
        // 所有异步场景在专用Avalonia调度器循环内执行，不调用操作系统鼠标键盘。
        Exception? failure = null;
        var done = false;
        Dispatcher.UIThread.Post(async () =>
        {
            try { await ExerciseAsync(); }
            catch (Exception ex) { failure = ex; }
            finally { done = true; }
        });
        var timer = Stopwatch.StartNew();
        while (!done)
        {
            Dispatcher.UIThread.RunJobs();
            if (timer.Elapsed > TimeSpan.FromSeconds(70)) throw new TimeoutException("界面验收超时");
            Thread.Sleep(5);
        }
        if (failure is not null) throw failure;
        await Task.CompletedTask;
    }

    private static async Task ExerciseAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "bc-ui-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        LocalizationService.Instance.CurrentLanguage = "zh-CN";
        try
        {
            var engine = new UiEngine();
            using var vm = CreateViewModel(root, engine);
            var window = new MainWindow(new WindowStateService(Path.Combine(root, "window.json"))) { DataContext = vm };
            window.Show();
            await Tick();
            Check(window.IsVisible && window.Title.Contains(ApplicationInfoService.ReadApplicationVersion()), "主窗口版本和可见状态");
            Check(window.GetVisualDescendants().OfType<Button>().Any(button => button.Command == vm.CompressCommand), "压缩按钮绑定");
            await TestFullDataPreferencesAsync(root, engine, vm, window);
            var about = vm.ShowAboutCommand.ExecuteAsync(null);
            await Until(() => window.OwnedWindows.Any());
            var aboutWindow = window.OwnedWindows.Single();
            Check(aboutWindow is AboutWindow, "关于弹窗实际打开");
            Check(ReferenceEquals(aboutWindow.DataContext, vm), "关于共用状态");
            aboutWindow.Close();
            await about;
            Console.WriteLine("PASS 主窗口及关于弹窗");
            var recovery = vm.ShowRecoveryCommand.ExecuteAsync(null);
            await Until(() => window.OwnedWindows.Any());
            Check(window.OwnedWindows.Single() is RecoveryWindow, "恢复管理实际窗口与命令绑定");
            window.OwnedWindows.Single().Close();
            await recovery;
            Console.WriteLine("PASS 恢复管理窗口及记录刷新");
            var cancelledScan = vm.ShowRecoveryCommand.ExecuteAsync(null);
            Check(vm.IsOperating, "恢复扫描必须进入可取消生命周期");
            vm.CancelOperationCommand.Execute(null);
            await cancelledScan;
            await Tick();
            Check(!vm.IsOperating && !window.OwnedWindows.Any(), "取消扫描不应出现迟到恢复窗口");
            Console.WriteLine("PASS 恢复扫描取消与零迟到弹窗");
            var recoveryOutput = Path.Combine(root, "recovery-output"); Directory.CreateDirectory(recoveryOutput);
            var recoveryArchive = Path.Combine(recoveryOutput, "saved.7z");
            File.WriteAllText(recoveryArchive + ".batchcompress-backup", "preserved old archive");
            File.WriteAllText(recoveryArchive + ".batchcompress-transaction.json",
                """{"Version":1,"OutputName":"saved.7z","OriginalNames":["saved.7z"],"State":"backing-up"}""");
            vm.OutputPath = recoveryOutput;
            await vm.ScanRecoveryCommand.ExecuteAsync(null);
            vm.SelectedRecovery = vm.RecoveryRecords.Single(record => record.Output == recoveryArchive);
            vm.ConfirmRecoveryRequested = _ => Task.FromResult(true);
            await vm.RestoreRecoveryCommand.ExecuteAsync(null);
            Check(File.ReadAllText(recoveryArchive) == "preserved old archive", "界面恢复必须还原旧包");
            Check(!vm.RecoveryRecords.Any(record => record.Output == recoveryArchive) && vm.SelectedRecovery is null,
                "恢复结束必须刷新列表和选择状态");
            Console.WriteLine("PASS 恢复完成状态与列表自动刷新");

            var input = Path.Combine(root, "中文 空格.txt");
            File.WriteAllText(input, "界面输入");
            var list = Path.Combine(root, "input-list.txt");
            File.WriteAllText(list, input);
            vm.ActiveTab = 0;
            vm.SourceMode = 0;
            vm.SourcePath = list;
            vm.SourceFileList = input;
            vm.OutputPath = Path.Combine(root, "out");
            vm.Extension = "7z";
            vm.UseRandomPassword = false;
            vm.EnableComment = false;
            vm.AddEnclosures = false;
            await Task.Delay(350);
            var preview = vm.PreflightPreviewCommand.ExecuteAsync(null);
            await Until(() => window.OwnedWindows.Any());
            Check(!Directory.Exists(vm.OutputPath), "预检必须零输出");
            window.OwnedWindows.Single().Close(true);
            await preview;
            await vm.CompressCommand.ExecuteAsync(null);
            await Tick();
            Check(vm.SuccessCount == 1 && File.Exists(Path.Combine(root, "out", "中文 空格.txt.7z")),
                $"界面批次执行成功：成功={vm.SuccessCount}，失败={vm.FailCount}，来源={vm.SourceFileList}，输出={vm.OutputPath}，日志={vm.CommandLog}");
            Console.WriteLine("PASS 预检弹窗与界面压缩命令");

            // GPT-6：开始预检后立即取消，等待命令结束且不出现迟到弹窗或输出。
            vm.OutputPath = Path.Combine(root, "cancelled-preflight-out");
            var cancelPreview = vm.PreflightPreviewCommand.ExecuteAsync(null);
            Check(vm.IsOperating, "预检必须进入可取消生命周期");
            vm.CancelOperationCommand.Execute(null);
            await cancelPreview;
            await Tick();
            Check(!vm.IsOperating && !window.OwnedWindows.Any(), "取消预检不应出现迟到弹窗");
            Check(!Directory.Exists(vm.OutputPath), "取消预检必须零输出");
            vm.OutputPath = Path.Combine(root, "out");
            Console.WriteLine("PASS 预检取消与零副作用");

            var diagnosticPath = Path.Combine(root, "diagnostics.zip");
            await DiagnosticsExportService.Create([Path.Combine(root, "logs")], engine)
                .ExportAsync(diagnosticPath);
            using (var archive = ZipFile.OpenRead(diagnosticPath))
                Check(archive.GetEntry("diagnostics_summary.json") is not null, "诊断摘要可读取");
            Console.WriteLine("PASS 界面同源诊断导出");

            engine.Delay = true;
            engine.Started = false;
            vm.SourceFileList = input;
            var running = vm.CompressCommand.ExecuteAsync(null);
            await Until(() => vm.IsOperating && engine.Started);
            window.Close();
            await Until(() => window.OwnedWindows.Any());
            var confirm = window.OwnedWindows.Single();
            var yes = confirm.GetVisualDescendants().OfType<Button>().First();
            yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await running;
            await Until(() => !window.IsVisible);
            Check(engine.Cancelled && !vm.IsOperating, "关窗确认必须取消并等待结束");
            Console.WriteLine("PASS 执行中关窗取消及收尾");

            var preparationCancelled = false;
            using var waitingVm = CreateViewModel(Path.Combine(root, "preparation"), new UiEngine(), async token =>
            {
                try { await Task.Delay(30000, token); }
                catch (OperationCanceledException)
                {
                    // 模拟安装进程收到取消后仍需等待退出，关窗完成不能早于清理。
                    await Task.Delay(80);
                    preparationCancelled = true;
                    throw;
                }
                return new SevenZipProvisionResult(true, true, null, "ready");
            });
            var waitingWindow = new MainWindow(new WindowStateService(Path.Combine(root, "preparation-window.json"))) { DataContext = waitingVm };
            waitingWindow.Show();
            await Tick();
            var waitingOperation = waitingVm.CompressCommand.ExecuteAsync(null);
            await Until(() => waitingVm.IsOperating);
            waitingVm.CancelOperationCommand.Execute(null);
            await waitingOperation;
            Check(preparationCancelled, "会话完成必须等待工具准备实际清理");
            waitingWindow.Close();
            Check(!waitingWindow.IsVisible, "关闭必须中止工具准备");
            Console.WriteLine("PASS 缺工具准备期间关闭取消");
        }
        finally { Directory.Delete(root, true); }
    }

    private static MainWindowViewModel CreateViewModel(string root, IArchiveEngine engine,
        Func<CancellationToken, Task<SevenZipProvisionResult>>? preparation = null)
    {
        Directory.CreateDirectory(root);
        return new MainWindowViewModel(new EnclosureConfigService(Path.Combine(root, "enclosures.txt")),
            new UserPreferencesService(Path.Combine(root, "preferences.json")), engine, new NoopSystem(),
            preparation ?? (_ => Task.FromResult(new SevenZipProvisionResult(true, true, null, "ready"))), Path.Combine(root, "logs"));
    }

    private static async Task TestFullDataPreferencesAsync(string root, IArchiveEngine engine, MainWindowViewModel vm, MainWindow window)
    {
        // GPT-6：从真实控件写入，核对双向绑定、页签隔离及销毁后重新加载，避免只测DTO往返。
        vm.ActiveTab = 0;
        await Tick();
        var compression = window.FindControl<CheckBox>("CompressionFullData")!;
        var extraction = window.FindControl<CheckBox>("ExtractionFullData")!;
        Check(compression is not null && extraction is not null, "压缩与解压应提供扩展数据选项");
        compression!.IsChecked = true;
        await Tick();
        Check(vm.PreserveFullData, "压缩控件应双向绑定");
        vm.ActiveTab = 1;
        await Tick();
        Check(!vm.PreserveFullData && extraction!.IsChecked == false, "解压默认状态不能被压缩页覆盖");
        extraction!.IsChecked = true;
        await Tick();
        vm.ActiveTab = 0;
        await Tick();
        Check(vm.PreserveFullData && compression.IsChecked == true, "返回压缩页应恢复选项");
        compression.IsChecked = false;
        vm.ActiveTab = 1;
        await Tick();
        Check(vm.PreserveFullData, "修改压缩页不能更改解压页状态");
        // 使用独立状态目录验证真实ViewModel关闭与重启，不覆盖正在验收的主窗口。
        var savedRoot = Path.Combine(root, "full-data-preferences");
        using (var saved = CreateViewModel(savedRoot, engine))
        {
            saved.ActiveTab = 0; saved.PreserveFullData = true;
            saved.ActiveTab = 1; saved.PreserveFullData = false;
        }
        using (var restored = CreateViewModel(savedRoot, engine))
        {
            Check(restored.ActiveTab == 1 && !restored.PreserveFullData, "重启应恢复解压页偏好");
            restored.ActiveTab = 0;
            Check(restored.PreserveFullData, "重启应恢复压缩页扩展数据偏好");
        }
        extraction.IsChecked = false; vm.ActiveTab = 0;
        await Tick();
        Console.WriteLine("PASS 扩展数据控件绑定、页签隔离与重启偏好");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Tick() { await Task.Delay(15); }
    private static async Task Until(Func<bool> predicate)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate()) { if (watch.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException(); await Tick(); }
    }

    private sealed class UiEngine : IArchiveEngine
    {
        public bool Delay, Started, Cancelled;
        public bool IsAvailable() => true;
        public async Task<ArchiveResult> CompressAsync(string input, string output, ArchiveOptions options, CancellationToken token = default)
        {
            Started = true;
            if (Delay)
            {
                try { await Task.Delay(30000, token); }
                catch (OperationCanceledException) { Cancelled = true; throw; }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, "test output");
            return new ArchiveResult { Success = true };
        }
        public Task<ArchiveResult> ExtractAsync(string input, string output, ArchiveOptions options, CancellationToken token = default) =>
            throw new NotSupportedException();
    }
    private sealed class NoopSystem : ISystemIntegration
    {
        public Task OpenFolderAsync(string path) => Task.CompletedTask;
        public Task<string?> ReadClipboardTextAsync() => Task.FromResult<string?>(null);
        public Task WriteClipboardTextAsync(string text) => Task.CompletedTask;
        public void ShowNotification(string title, string message) { }
        public Task ShutdownAsync() => Task.CompletedTask;
        public Task CancelShutdownAsync() => Task.CompletedTask;
    }
    private sealed class TestApplication : Application
    {
        public override void Initialize() => Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
    }
}
