using System;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Core.Services;

namespace BatchCompress.Avalonia.ViewModels;

// WorkBuddy, 2026-11-16：0.8.12——Windows 不随包分发 7-Zip，
// 界面启动后在后台检查并按需从官方渠道下载安装；同一进程内只尝试一次。
public partial class MainWindowViewModel
{
    private Task<SevenZipProvisionResult>? _archiveToolingTask;
    private CancellationTokenSource _archiveToolingCancellation = new();

    /// <summary>
    /// 确保当前平台具备归档程序。非 Windows 直接返回；Windows 首次调用时在后台安装，
    /// 后续调用复用同一个任务，不会重复下载。
    /// </summary>
    internal Task<SevenZipProvisionResult> EnsureArchiveToolingAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows() && _toolingProvisioner is null)
        {
            return Task.FromResult(new SevenZipProvisionResult(
                true, true, null, "No provisioning required on this platform."));
        }

        if (_archiveToolingTask?.IsCompleted == true &&
            (_archiveToolingTask.IsCanceled || _archiveToolingTask.IsFaulted || !_archiveToolingTask.Result.Success))
        {
            _archiveToolingCancellation.Dispose();
            _archiveToolingCancellation = new CancellationTokenSource();
            _archiveToolingTask = null;
        }
        _archiveToolingTask ??= RunArchiveToolingProvisionAsync();
        return AwaitToolingCleanupAsync(_archiveToolingTask, cancellationToken);
    }

    private async Task<SevenZipProvisionResult> AwaitToolingCleanupAsync(Task<SevenZipProvisionResult> task,
        CancellationToken cancellationToken)
    {
        try { return await task.WaitAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // GPT-6：会话结束信号必须晚于下载/安装进程实际退出，关窗不能抢先释放。
            _archiveToolingCancellation.Cancel();
            try { await task; }
            catch (OperationCanceledException) { }
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    private async Task<SevenZipProvisionResult> RunArchiveToolingProvisionAsync()
    {
        try
        {
            // Progress 必须在这里创建，才能把回调投递回界面线程。
            var progress = new Progress<string>(message => { if (!_disposed) AppendCommandLog($"[7-Zip] {message}\n"); });
            var preparationToken = _archiveToolingCancellation.Token;
            var result = await Task.Run(() => _toolingProvisioner is not null
                ? _toolingProvisioner(preparationToken)
                : SevenZipProvisioner.EnsureAsync(progress, preparationToken));
            if (_disposed) return result;
            AppendCommandLog($"[7-Zip] {result.Message}\n");

            if (!result.Success)
            {
                _systemIntegration.ShowNotification(
                    "7-Zip",
                    string.Format(L.SevenZipAutoInstallFailed, result.Message));
            }
            else if (!result.AlreadyAvailable)
            {
                _systemIntegration.ShowNotification(
                    "7-Zip",
                    string.Format(L.SevenZipAutoInstalled, result.ExecutablePath ?? string.Empty));
            }

            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (_disposed) return new SevenZipProvisionResult(false, false, null, ex.Message);
            AppendCommandLog($"[7-Zip] {ex.Message}\n");
            _systemIntegration.ShowNotification(
                "7-Zip",
                string.Format(L.SevenZipAutoInstallFailed, ex.Message));
            return new SevenZipProvisionResult(false, false, null, ex.Message);
        }
    }
}
