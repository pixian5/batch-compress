using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Localization;
using BatchCompress.Avalonia.Views;

internal static partial class Program
{
    private static string _nativeRoot = "";
    private static string _nativeLanguage = "zh-CN";
    private static double _nativeScale = 1;
    private static int RunNativeBackground(string root, string language, double scale)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("原生后台验收仅支持Windows或隔离的Linux虚拟显示");
        if (OperatingSystem.IsLinux())
        {
            var release = File.ReadAllText("/proc/sys/kernel/osrelease");
            if (RuntimeInformation.OSArchitecture != Architecture.X64 ||
                release.Contains("microsoft", StringComparison.OrdinalIgnoreCase) ||
                Environment.GetEnvironmentVariable("BATCHCOMPRESS_TEST_VIRTUAL_DISPLAY") != "1" ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
                throw new PlatformNotSupportedException("Linux界面验收仅允许原生x64服务器的隔离虚拟显示");
        }
        _nativeRoot = Path.GetFullPath(root); _nativeLanguage = language; _nativeScale = scale;
        Directory.CreateDirectory(_nativeRoot);
        return AppBuilder.Configure<NativeTestApplication>().UsePlatformDetect().StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }
    private sealed class NativeTestApplication : Application
    {
        public override void Initialize() => Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        public override void OnFrameworkInitializationCompleted()
        {
            base.OnFrameworkInitializationCompleted();
            if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
            Dispatcher.UIThread.Post(async () =>
            {
                var initialForeground = OperatingSystem.IsWindows() ? Foreground() : IntPtr.Zero;
                try
                {
                    LocalizationService.Instance.CurrentLanguage = _nativeLanguage;
                    using var vm = CreateViewModel(_nativeRoot, new UiEngine());
                    vm.SelectedLanguage = _nativeLanguage; vm.ActiveTab = 2;
                    var window = new MainWindow(new WindowStateService(Path.Combine(_nativeRoot, "window.json")))
                    { DataContext = vm, ShowActivated = false, ShowInTaskbar = true, Width = 1240, Height = 780,
                        WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(30, 30) };
                    var content = (Control)window.Content!; window.Content = null;
                    window.Content = new LayoutTransformControl { Child = content, LayoutTransform = new ScaleTransform(_nativeScale, _nativeScale) };
                    // 测试程序自身将自有窗口放到底层；不调用系统输入、不切换用户前台。
                    if (OperatingSystem.IsWindows()) window.Opened += (_, _) => Bottom(window);
                    window.Show();
                    if (OperatingSystem.IsWindows()) Bottom(window);
                    await Task.Delay(300);
                    var foregroundPreserved = !OperatingSystem.IsWindows() || Foreground() == initialForeground;
                    Check(foregroundPreserved, "后台窗口不能取得用户焦点");
                    var buttons = window.GetVisualDescendants().OfType<Button>().Count();
                    Check(buttons > 10 && window.ClientSize.Width > 0 && window.IsVisible, "原生窗口应实际布局与渲染");
                    using (var bitmap = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height)))
                    {
                        bitmap.Render((Visual)window.Content!);
                        bitmap.Save(Path.Combine(_nativeRoot, "application-render.png"), PngBitmapEncoderOptions.Default);
                    }
                    window.Title = $"BatchCompress Native {_nativeLanguage} {_nativeScale:0.0}";
                    File.WriteAllText(Path.Combine(_nativeRoot, "ready.json"), JsonSerializer.Serialize(new
                    { window.Title, Language = _nativeLanguage, Scale = _nativeScale, Buttons = buttons,
                        window.RenderScaling, Width = window.ClientSize.Width, Height = window.ClientSize.Height,
                        ForegroundCheckAvailable = OperatingSystem.IsWindows(), ForegroundPreserved = foregroundPreserved }));
                    // 由计算机操作技能只读捕获遮挡窗口。文件指令由本测试程序消费，超时自动退出。
                    var limit = DateTime.UtcNow.AddMinutes(5);
                    while (!File.Exists(Path.Combine(_nativeRoot, "close")) && DateTime.UtcNow < limit) await Task.Delay(100);
                    window.Close();
                    File.WriteAllText(Path.Combine(_nativeRoot, "result.json"), "{\"Passed\":true,\"InputInjected\":false}");
                    desktop.Shutdown(0);
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(_nativeRoot, "error.txt"), ex.ToString()); desktop.Shutdown(1); }
            });
        }
    }
    private static void Bottom(Window window)
    {
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle != IntPtr.Zero) SetWindowPos(handle, new IntPtr(1), 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002);
    }
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] private static extern IntPtr Foreground();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
