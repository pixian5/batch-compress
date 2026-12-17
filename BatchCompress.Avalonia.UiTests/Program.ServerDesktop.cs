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
                    toggle.Click += (_, _) => Toggle("menu-toggle");
                    var exit = new NativeMenuItem("退出");
                    exit.Click += (_, _) => RequestMenuExit();
                    menu.Items.Add(toggle); menu.Items.Add(exit);
                    _tray.Menu = menu;
                    _tray.Clicked += (_, _) => Toggle("tray-activate");
                    TrayIcon.SetIcons(this, new TrayIcons { _tray });
                    File.WriteAllText(Path.Combine(_nativeRoot, "ready.json"), JsonSerializer.Serialize(new
                    {
                        WindowTitle = _window.Title, TrayCreated = _tray.IsVisible, ProcessId = Environment.ProcessId,
                        Platform = RuntimeInformation.OSDescription, Architecture = RuntimeInformation.OSArchitecture.ToString()
                    }));
                    var limit = DateTime.UtcNow.AddMinutes(3);
                    var exitRequestedPath = Path.Combine(_nativeRoot, "exit-requested.json");
                    while (!File.Exists(Path.Combine(_nativeRoot, "close")) && !File.Exists(exitRequestedPath) && DateTime.UtcNow < limit)
                        await Task.Delay(100);
                    _window.Close();
                    // 结果必须来自真实托盘激活次数，窗口存活本身不算通过。
                    var statePath = Path.Combine(_nativeRoot, "state.json");
                    var clicks = 0;
                    var lastVisible = false;
                    var exitRequested = File.Exists(exitRequestedPath);
                    if (File.Exists(statePath))
                    {
                        using var state = JsonDocument.Parse(File.ReadAllText(statePath));
                        clicks = state.RootElement.GetProperty("Clicks").GetInt32();
                        lastVisible = state.RootElement.GetProperty("Visible").GetBoolean();
                    }
                    File.WriteAllText(Path.Combine(_nativeRoot, "result.json"), JsonSerializer.Serialize(new
                    {
                        Passed = clicks >= 4 && lastVisible && exitRequested, Clicks = clicks, LastVisible = lastVisible,
                        MenuExitRequested = exitRequested, InputInjected = false
                    }));
                    desktop.Shutdown(clicks >= 4 && lastVisible && exitRequested ? 0 : 1);
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(_nativeRoot, "error.txt"), ex.ToString()); desktop.Shutdown(1); }
            });
        }

        private void Toggle(string source)
        {
            if (_window is null) return;
            if (_window.IsVisible) _window.Hide(); else _window.Show();
            _clicks++;
            File.WriteAllText(Path.Combine(_nativeRoot, "state.json"), JsonSerializer.Serialize(new
            {
                Visible = _window.IsVisible, Clicks = _clicks, Source = source, Time = DateTime.UtcNow
            }));
        }

        private void RequestMenuExit()
        {
            File.WriteAllText(Path.Combine(_nativeRoot, "exit-requested.json"), JsonSerializer.Serialize(new
            {
                Source = "menu-exit", Visible = _window?.IsVisible ?? false, Clicks = _clicks, Time = DateTime.UtcNow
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

        var menuPath = await GetTrayMenuObjectPathAsync(connection, service);
        var layout = await GetTrayMenuLayoutAsync(connection, service, menuPath);
        var menuItems = FlattenTrayMenu(layout.Root).ToArray();
        var toggleItem = menuItems.Single(item => item.Label == "显示/隐藏");
        var exitItem = menuItems.Single(item => item.Label == "退出");
        Check(toggleItem.Visible && toggleItem.Enabled, "D-Bus 菜单应公开可见且可用的“显示/隐藏”项");
        Check(exitItem.Visible && exitItem.Enabled, "D-Bus 菜单应公开可见且可用的“退出”项");

        await ActivateTrayAsync(connection, service);
        var hidden = await WaitForTrayStateAsync(root, false, 1, TimeSpan.FromSeconds(20));
        await ActivateTrayAsync(connection, service);
        var shown = await WaitForTrayStateAsync(root, true, 2, TimeSpan.FromSeconds(20));
        Check(!hidden.Visible && hidden.Clicks == 1, "第一次托盘激活应隐藏窗口");
        Check(shown.Visible && shown.Clicks >= 2, "第二次托盘激活应恢复窗口");

        // 通过 StatusNotifierItem 暴露的 dbusmenu 对象调用真实菜单事件，并检查窗口状态文件。
        await SendTrayMenuClickedAsync(connection, service, menuPath, toggleItem.Id);
        var menuHidden = await WaitForTrayStateAsync(root, false, 3, TimeSpan.FromSeconds(20));
        await SendTrayMenuClickedAsync(connection, service, menuPath, toggleItem.Id);
        var menuShown = await WaitForTrayStateAsync(root, true, 4, TimeSpan.FromSeconds(20));
        Check(!menuHidden.Visible && menuHidden.Clicks == 3 && menuHidden.Source == "menu-toggle", "菜单“显示/隐藏”第一次应隐藏窗口");
        Check(menuShown.Visible && menuShown.Clicks >= 4 && menuShown.Source == "menu-toggle", "菜单“显示/隐藏”第二次应恢复窗口");

        await SendTrayMenuClickedAsync(connection, service, menuPath, exitItem.Id);
        var exitRequested = await WaitForMenuExitAsync(root, TimeSpan.FromSeconds(20));
        var probeResult = await WaitForTrayProbeResultAsync(root, TimeSpan.FromSeconds(20));
        Check(exitRequested.Source == "menu-exit" && exitRequested.Visible && exitRequested.Clicks >= 4, "菜单“退出”应触发探针退出请求");
        Check(probeResult.Passed && probeResult.MenuExitRequested, "托盘探针应通过菜单退出并写入通过结果");

        var result = new
        {
            WatcherName = "org.kde.StatusNotifierWatcher", RegisteredService = service,
            ProbeProcessId = probeProcessId, ServiceMatchesProbe = serviceMatchesProbe,
            MenuPath = menuPath, MenuRevision = layout.Revision,
            MenuItems = menuItems.Select(item => new { item.Id, item.Label, item.Visible, item.Enabled }).ToArray(),
            HideObserved = !hidden.Visible, ShowObserved = shown.Visible, Clicks = shown.Clicks,
            MenuHideObserved = !menuHidden.Visible, MenuShowObserved = menuShown.Visible,
            MenuClicks = menuShown.Clicks, MenuExitObserved = exitRequested.Source == "menu-exit",
            ProbeResult = probeResult, InputInjected = false, Passed = true
        };
        await File.WriteAllTextAsync(Path.Combine(root, "host-result.json"), JsonSerializer.Serialize(result));
        Console.WriteLine("PASS 托盘D-Bus注册、菜单显隐与菜单退出：" + JsonSerializer.Serialize(result));
        return 0;
    }

    private static Task<VariantValue> ReadTrayMenuPropertyAsync(DBusConnection connection, string service)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(service, "/StatusNotifierItem", "org.freedesktop.DBus.Properties", "Get", "ss");
        writer.WriteString("org.kde.StatusNotifierItem");
        writer.WriteString("Menu");
        return connection.CallMethodAsync(writer.CreateMessage(), ReadSingleVariant);
    }

    private static VariantValue ReadSingleVariant(Message message, object? state)
    {
        var reader = message.GetBodyReader();
        return reader.ReadVariantValue();
    }

    private static async Task<string> GetTrayMenuObjectPathAsync(DBusConnection connection, string service)
    {
        var value = UnwrapVariant(await ReadTrayMenuPropertyAsync(connection, service));
        Check(value.Type == VariantValueType.ObjectPath, $"托盘 Menu 属性应为对象路径，实际为 {value.Type}");
        var menuPath = value.GetObjectPathAsString();
        Check(menuPath.StartsWith("/", StringComparison.Ordinal), $"托盘 Menu 对象路径无效：{menuPath}");
        return menuPath;
    }

    private static Task<TrayMenuLayout> GetTrayMenuLayoutAsync(DBusConnection connection, string service, string menuPath)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(service, menuPath, "com.canonical.dbusmenu", "GetLayout", "iias");
        writer.WriteInt32(0);
        writer.WriteInt32(-1);
        writer.WriteArray(Array.Empty<string>());
        return connection.CallMethodAsync(writer.CreateMessage(), ReadTrayMenuLayout);
    }

    private static TrayMenuLayout ReadTrayMenuLayout(Message message, object? state)
    {
        var reader = message.GetBodyReader();
        var revision = reader.ReadUInt32();
        var root = ReadTrayMenuNode(ref reader);
        return new TrayMenuLayout(revision, root);
    }

    private static TrayMenuNode ReadTrayMenuNode(ref Reader reader)
    {
        reader.AlignStruct();
        var id = reader.ReadInt32();
        var properties = reader.ReadDictionaryOfStringToVariantValue();
        var children = reader.ReadArrayOfVariantValue().Select(ReadTrayMenuNode).ToArray();
        return new TrayMenuNode(id, properties, children);
    }

    private static TrayMenuNode ReadTrayMenuNode(VariantValue rawNode)
    {
        var node = UnwrapVariant(rawNode);
        Check(node.Type == VariantValueType.Struct && node.Count == 3, "dbusmenu 子节点应为 (id, properties, children) 结构");
        var id = UnwrapVariant(node.GetItem(0)).GetInt32();
        var propertiesValue = UnwrapVariant(node.GetItem(1));
        var properties = propertiesValue.GetDictionary<string, VariantValue>();
        var childrenValue = UnwrapVariant(node.GetItem(2));
        var children = Enumerable.Range(0, childrenValue.Count).Select(index => ReadTrayMenuNode(childrenValue.GetItem(index))).ToArray();
        return new TrayMenuNode(id, properties, children);
    }

    private static VariantValue UnwrapVariant(VariantValue value)
    {
        var depth = 0;
        while (value.Type == VariantValueType.Variant && depth++ < 8) value = value.GetVariantValue();
        Check(value.Type != VariantValueType.Variant, "D-Bus variant 嵌套层级超过预期");
        return value;
    }

    private static IEnumerable<TrayMenuItemEvidence> FlattenTrayMenu(TrayMenuNode node)
    {
        var label = string.Empty;
        if (node.Properties.TryGetValue("label", out var rawLabel))
        {
            var labelValue = UnwrapVariant(rawLabel);
            Check(labelValue.Type == VariantValueType.String, $"菜单项 {node.Id} 的 label 属性应为字符串");
            label = labelValue.GetString();
        }
        var visible = ReadTrayMenuBoolean(node, "visible");
        var enabled = ReadTrayMenuBoolean(node, "enabled");
        yield return new TrayMenuItemEvidence(node.Id, label, visible, enabled);
        foreach (var child in node.Children)
            foreach (var evidence in FlattenTrayMenu(child))
                yield return evidence;
    }

    private static bool ReadTrayMenuBoolean(TrayMenuNode node, string property)
    {
        if (!node.Properties.TryGetValue(property, out var rawValue)) return true;
        var value = UnwrapVariant(rawValue);
        Check(value.Type == VariantValueType.Bool, $"菜单项 {node.Id} 的 {property} 属性应为布尔值");
        return value.GetBool();
    }

    private static Task SendTrayMenuClickedAsync(DBusConnection connection, string service, string menuPath, int itemId)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(service, menuPath, "com.canonical.dbusmenu", "Event", "isvu");
        writer.WriteInt32(itemId);
        writer.WriteString("clicked");
        writer.WriteVariantString(string.Empty);
        writer.WriteUInt32(0);
        return connection.CallMethodAsync(writer.CreateMessage());
    }

    private static async Task<(bool Visible, int Clicks, string? Source)> WaitForTrayStateAsync(string root, bool visible, int minClicks, TimeSpan timeout)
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
                    var source = state.TryGetProperty("Source", out var sourceElement) ? sourceElement.GetString() : null;
                    if (state.GetProperty("Visible").GetBoolean() == visible && clicks >= minClicks)
                        return (visible, clicks, source);
                }
                catch (IOException) { /* 探针正在写入，稍后重读。 */ }
                catch (JsonException) { /* 文件尚未写完整，稍后重读。 */ }
            }
            await Task.Delay(100);
        }
        throw new TimeoutException($"托盘状态未在限定时间内变为 Visible={visible}, Clicks>={minClicks}");
    }

    private static async Task<(string Source, bool Visible, int Clicks)> WaitForMenuExitAsync(string root, TimeSpan timeout)
    {
        var path = Path.Combine(root, "exit-requested.json");
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path))
            {
                try
                {
                    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
                    var state = document.RootElement;
                    return (state.GetProperty("Source").GetString() ?? string.Empty,
                        state.GetProperty("Visible").GetBoolean(), state.GetProperty("Clicks").GetInt32());
                }
                catch (IOException) { /* 探针正在写入，稍后重读。 */ }
                catch (JsonException) { /* 文件尚未写完整，稍后重读。 */ }
            }
            await Task.Delay(100);
        }
        throw new TimeoutException("D-Bus 菜单退出事件未触发探针退出请求");
    }

    private static async Task<TrayProbeResult> WaitForTrayProbeResultAsync(string root, TimeSpan timeout)
    {
        var path = Path.Combine(root, "result.json");
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path))
            {
                try
                {
                    return JsonSerializer.Deserialize<TrayProbeResult>(await File.ReadAllTextAsync(path))
                        ?? throw new InvalidDataException("托盘探针结果为空");
                }
                catch (IOException) { /* 探针正在写入，稍后重读。 */ }
                catch (JsonException) { /* 文件尚未写完整，稍后重读。 */ }
            }
            await Task.Delay(100);
        }
        throw new TimeoutException("托盘探针未在限定时间内写出 result.json");
    }

    private sealed record TrayMenuLayout(uint Revision, TrayMenuNode Root);
    private sealed record TrayMenuNode(int Id, Dictionary<string, VariantValue> Properties, TrayMenuNode[] Children);
    private sealed record TrayMenuItemEvidence(int Id, string Label, bool Visible, bool Enabled);
    private sealed record TrayProbeResult(bool Passed, int Clicks, bool LastVisible, bool MenuExitRequested, bool InputInjected);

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
