using System;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Localization;

namespace BatchCompress.Avalonia.ViewModels;

// WorkBuddy, 2026-11-16：0.8.13——界面状态类此前没有释放路径：
// 语言服务是静态单例，匿名订阅会一直持有 ViewModel；文件日志器也要等进程退出才释放。
// 这里实现幂等的 Dispose，由窗口关闭或数据上下文切换时调用。
public partial class MainWindowViewModel : IDisposable
{
    private readonly OperationCompletionSignal _operationCompletionSignal = new();
    private bool _disposed;

    /// <summary>等待当前批处理真正结束（OperationSession 的 finally 已执行）。</summary>
    public Task WaitForOperationCompletionAsync() => _operationCompletionSignal.WaitAsync();

    // CommunityToolkit 生成的 IsOperating 变更钩子：开始/结束批处理时同步完成信号。
    partial void OnIsOperatingChanged(bool value)
    {
        if (value)
        {
            _operationCompletionSignal.Begin();
        }
        else
        {
            _operationCompletionSignal.Complete();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        // GPT-6：关闭窗口同时取消后台下载和安装，不能让工具准备进程残留。
        _archiveToolingCancellation.Cancel();
        _archiveToolingCancellation.Dispose();

        // Gemini 4 Neon, 2026-11-27：批次 40——关闭窗口前先持久化安全用户偏好。
        SaveUserPreferences();

        // 批次 49：取消待执行防抖刷新，避免关窗后后台扫盘继续运行。
        _refreshCoordinator.Dispose();

        // 退订静态语言服务，避免关闭后的实例继续收到属性变更。
        LocalizationService.Instance.PropertyChanged -= _languageChangedHandler;

        // 释放界面专用文件日志器（设计器模式下为 null）。
        _fileLogger?.Dispose();
    }
}
