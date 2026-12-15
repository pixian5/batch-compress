using Tmds.DBus.Protocol;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Localization;
using BatchCompress.Avalonia.Views;

internal static partial class Program
{
    private static int RunX11DpiProbe(string root, string language, double requestedScale)
    {
        CheckLinuxVirtualDisplay();
        _nativeRoot = Path.GetFullPath(root); _nativeLanguage = language; _nativeScale = requestedScale;
        Directory.CreateDirectory(_nativeRoot);
        return AppBuilder.Configure<NativeDpiApplication>().UsePlatformDetect()
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }

    private static int RunX11TrayProbe(string root)
    {
        CheckLinuxVirtualDisplay();
        _nativeRoot = Path.GetFullPath(root);
        Directory.CreateDirectory(_nativeRoot);
        return AppBuilder.Configure<TrayProbeApplication>().UsePlatformDetect()
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }

    private static void CheckLinuxVirtualDisplay()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.OSArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("仅允许原生Linux x64服务器虚拟显示");
        if (File.ReadAllText("/proc/sys/kernel/osrelease").Contains("microsoft", StringComparison.OrdinalIgnoreCase))
            throw new PlatformNotSupportedException("本项目禁止WSL测试");
        if (Environment.GetEnvironmentVariable("BATCHCOMPRESS_TEST_VIRTUAL_DISPLAY") != "1" ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
            throw new PlatformNotSupportedException("需要显式设置隔离虚拟显示环境");
    }

    private static string ReadXResourceManager()
    {
        if (!OperatingSystem.IsLinux()) return "";
        var display = XOpenDisplay(IntPtr.Zero);
        if (display == IntPtr.Zero) return "XOpenDisplay失败";
        try
        {
            var value = XResourceManagerString(display);
            return value == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(value) ?? "";
        }
        finally { XCloseDisplay(display); }
    }

    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr display);
    [DllImport("libX11.so.6")] private static extern IntPtr XResourceManagerString(IntPtr display);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);

    private sealed class NativeDpiApplication : Application
    {
        public override void Initialize() => Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        public override void OnFrameworkInitializationCompleted()
        {
            base.OnFrameworkInitializationCompleted();
            if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    LocalizationService.Instance.CurrentLanguage = _nativeLanguage;
                    using var vm = CreateViewModel(_nativeRoot, new UiEngine());
                    vm.SelectedLanguage = _nativeLanguage; vm.ActiveTab = 2;
                    var window = new MainWindow(new WindowStateService(Path.Combine(_nativeRoot, "window.json")))
                    { DataContext = vm, ShowActivated = false, ShowInTaskbar = true, Width = 1240, Height = 780,
                        WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(30, 30) };
                    window.Show();
                    await Task.Delay(500);
                    var buttons = window.GetVisualDescendants().OfType<Button>().Count();
                    Check(buttons > 10 && window.ClientSize.Width > 0 && window.IsVisible, "原生DPI窗口应实际布局与渲染");
                    using (var bitmap = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height)))
                    {
                        bitmap.Render((Visual)window.Content!);
                        bitmap.Save(Path.Combine(_nativeRoot, "application-render.png"), PngBitmapEncoderOptions.Default);
                    }
                    File.WriteAllText(Path.Combine(_nativeRoot, "ready.json"), JsonSerializer.Serialize(new
                    {
                        window.Title, Language = _nativeLanguage, RequestedScale = _nativeScale,
                        window.RenderScaling, Width = window.ClientSize.Width, Height = window.ClientSize.Height,
                        Buttons = buttons, LayoutTransformApplied = false, XResourceManager = ReadXResourceManager(),
                        Platform = RuntimeInformation.OSDescription, Architecture = RuntimeInformation.OSArchitecture.ToString()
                    }));
                    var limit = DateTime.UtcNow.AddMinutes(3);
                    while (!File.Exists(Path.Combine(_nativeRoot, "close")) && DateTime.UtcNow < limit) await Task.Delay(100);
                    window.Close();
                    File.WriteAllText(Path.Combine(_nativeRoot, "result.json"), "{\"Passed\":true,\"InputInjected\":false}");
                    desktop.Shutdown(0);
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(_nativeRoot, "error.txt"), ex.ToString()); desktop.Shutdown(1); }
            });
        }
    }

    private sealed class TrayProbeApplication : Application
    {
        private Window? _window;
        private TrayIcon? _tray;
        private int _clicks;

        public override void Initialize() => Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());

        public override void OnFrameworkInitializationCompleted()
        {
            base.OnFrameworkInitializationCompleted();
            if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    _window = new Window
                    {
                        Title = "BatchCompress Tray Probe", Width = 420, Height = 260, ShowActivated = false,
                        WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(80, 80),
                        Content = new TextBlock
                        {
                            Text = "托盘探针：点击托盘图标应切换此窗口显隐。",
                            Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap, FontSize = 18
                        }
                    };
                    _window.Show();
                    // 测试程序不依赖应用资源文件，生成一个简单图标验证真实托盘窗口。
                    using var iconBitmap = new WriteableBitmap(new PixelSize(32, 32), new Vector(96, 96),
                        PixelFormat.Bgra8888, AlphaFormat.Unpremul);
                    using var iconStream = new MemoryStream();
                    iconBitmap.Save(iconStream, PngBitmapEncoderOptions.Default);
                    iconStream.Position = 0;
                    _tray = new TrayIcon
                    {
                        Icon = new WindowIcon(iconStream), IsVisible = true,
                        ToolTipText = "BatchCompress Tray Probe"
                    };
                    var menu = new NativeMenu();
                    var toggle = new NativeMenuItem("显示/隐藏");
                    toggle.Click += (_, _) => Toggle();
                    var exit = new NativeMenuItem("退出");
                    exit.Click += (_, _) => desktop.Shutdown(0);
                    menu.Items.Add(toggle); menu.Items.Add(exit);
                    _tray.Menu = menu;
                    _tray.Clicked += (_, _) => Toggle();
                    TrayIcon.SetIcons(this, new TrayIcons { _tray });
                    File.WriteAllText(Path.Combine(_nativeRoot, "ready.json"), JsonSerializer.Serialize(new
                    {
                        WindowTitle = _window.Title, TrayCreated = _tray.IsVisible, ProcessId = Environment.ProcessId,
                        Platform = RuntimeInformation.OSDescription, Architecture = RuntimeInformation.OSArchitecture.ToString()
                    }));
                    var limit = DateTime.UtcNow.AddMinutes(3);
                    while (!File.Exists(Path.Combine(_nativeRoot, "close")) && DateTime.UtcNow < limit) await Task.Delay(100);
                    _window.Close();
                    // 结果必须来自真实托盘激活次数，窗口存活本身不算通过。
                    var statePath = Path.Combine(_nativeRoot, "state.json");
                    var clicks = 0;
                    var lastVisible = false;
                    if (File.Exists(statePath))
                    {
                        using var state = JsonDocument.Parse(File.ReadAllText(statePath));
                        clicks = state.RootElement.GetProperty("Clicks").GetInt32();
                        lastVisible = state.RootElement.GetProperty("Visible").GetBoolean();
                    }
                    File.WriteAllText(Path.Combine(_nativeRoot, "result.json"), JsonSerializer.Serialize(new
                    {
                        Passed = clicks >= 2 && lastVisible, Clicks = clicks, LastVisible = lastVisible, InputInjected = false
                    }));
                    desktop.Shutdown(clicks >= 2 && lastVisible ? 0 : 1);
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(_nativeRoot, "error.txt"), ex.ToString()); desktop.Shutdown(1); }
            });
        }

        private void Toggle()
        {
            if (_window is null) return;
            if (_window.IsVisible) _window.Hide(); else _window.Show();
            _clicks++;
            File.WriteAllText(Path.Combine(_nativeRoot, "state.json"), JsonSerializer.Serialize(new
            {
                Visible = _window.IsVisible, Clicks = _clicks, Time = DateTime.UtcNow
            }));
        }
    }
}

// GPT-6：最小 org.kde.StatusNotifierWatcher 宿主，只用于服务器隔离 D-Bus 会话中的托盘验收。
internal static partial class Program
{
    private static int RunX11TrayHost(string root)
    {
        CheckLinuxVirtualDisplay();
        _nativeRoot = Path.GetFullPath(root);
        Directory.CreateDirectory(_nativeRoot);
        try { return RunX11TrayHostAsync(_nativeRoot).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(_nativeRoot, "host-error.txt"), ex.ToString());
            File.WriteAllText(Path.Combine(_nativeRoot, "close"), "error");
            Console.Error.WriteLine("托盘宿主验收失败：" + ex);
            return 1;
        }
    }

    private static async Task<int> RunX11TrayHostAsync(string root)
    {
        var handler = new StatusNotifierWatcherHandler();
        using var connection = new DBusConnection(DBusAddress.Session!);
        await connection.ConnectAsync();
        await connection.RequestNameAsync("org.kde.StatusNotifierWatcher", RequestNameOptions.None);
        connection.AddMethodHandler(handler);
        File.WriteAllText(Path.Combine(root, "host-ready.json"), JsonSerializer.Serialize(new
        {
            WatcherName = "org.kde.StatusNotifierWatcher", Path = "/StatusNotifierWatcher",
            UniqueName = connection.UniqueName
        }));
        var service = await handler.Registration.WaitAsync(TimeSpan.FromSeconds(90));
        var readyPath = Path.Combine(root, "ready.json");
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!File.Exists(readyPath) && DateTime.UtcNow < deadline) await Task.Delay(100);
        using var ready = JsonDocument.Parse(await File.ReadAllTextAsync(readyPath));
        var probeProcessId = ready.RootElement.GetProperty("ProcessId").GetInt32();
        var expectedPrefix = $"org.kde.StatusNotifierItem-{probeProcessId}-";
        var serviceMatchesProbe = service.StartsWith(expectedPrefix, StringComparison.Ordinal);
        Check(serviceMatchesProbe, $"注册的托盘服务应来自探针进程：{service}");

        await ActivateTrayAsync(connection, service);
        var hidden = await WaitForTrayStateAsync(root, false, 1, TimeSpan.FromSeconds(20));
        await ActivateTrayAsync(connection, service);
        var shown = await WaitForTrayStateAsync(root, true, 2, TimeSpan.FromSeconds(20));
        Check(!hidden.Visible && hidden.Clicks == 1, "第一次托盘激活应隐藏窗口");
        Check(shown.Visible && shown.Clicks >= 2, "第二次托盘激活应恢复窗口");

        var result = new
        {
            WatcherName = "org.kde.StatusNotifierWatcher", RegisteredService = service,
            ProbeProcessId = probeProcessId, ServiceMatchesProbe = serviceMatchesProbe,
            HideObserved = !hidden.Visible, ShowObserved = shown.Visible, Clicks = shown.Clicks,
            InputInjected = false, Passed = true
        };
        await File.WriteAllTextAsync(Path.Combine(root, "host-result.json"), JsonSerializer.Serialize(result));
        await File.WriteAllTextAsync(Path.Combine(root, "close"), "done");
        Console.WriteLine("PASS 托盘D-Bus注册与两次激活：" + JsonSerializer.Serialize(result));
        return 0;
    }

    private static Task ActivateTrayAsync(DBusConnection connection, string service)
    {
        // 宿主按 StatusNotifierItem 规范调用 Activate，不注入鼠标键盘事件。
        // MessageWriter 是仅同步使用的 ref struct（引用结构），不能跨 await 保留。
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(service, "/StatusNotifierItem", "org.kde.StatusNotifierItem", "Activate", "ii");
        writer.WriteInt32(0);
        writer.WriteInt32(0);
        return connection.CallMethodAsync(writer.CreateMessage());
    }

    private static async Task<(bool Visible, int Clicks)> WaitForTrayStateAsync(string root, bool visible, int minClicks, TimeSpan timeout)
    {
        var path = Path.Combine(root, "state.json");
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path))
            {
                try
                {
                    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
                    var state = document.RootElement;
                    var clicks = state.GetProperty("Clicks").GetInt32();
                    if (state.GetProperty("Visible").GetBoolean() == visible && clicks >= minClicks)
                        return (visible, clicks);
                }
                catch (IOException) { /* 探针正在写入，稍后重读。 */ }
                catch (JsonException) { /* 文件尚未写完整，稍后重读。 */ }
            }
            await Task.Delay(100);
        }
        throw new TimeoutException($"托盘状态未在限定时间内变为 Visible={visible}, Clicks>={minClicks}");
    }

    private sealed class StatusNotifierWatcherHandler : IPathMethodHandler
    {
        private readonly TaskCompletionSource<string> _registration = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Path => "/StatusNotifierWatcher";
        public bool HandlesChildPaths => false;
        public Task<string> Registration => _registration.Task;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            if (context.Request.InterfaceAsString == "org.kde.StatusNotifierWatcher" &&
                context.Request.MemberAsString == "RegisterStatusNotifierItem")
            {
                var service = context.Request.GetBodyReader().ReadString();
                _registration.TrySetResult(service);
                using var writer = context.CreateReplyWriter(string.Empty);
                context.Reply(writer.CreateMessage());
                return ValueTask.CompletedTask;
            }
            context.ReplyUnknownMethodError();
            return ValueTask.CompletedTask;
        }
    }
}
