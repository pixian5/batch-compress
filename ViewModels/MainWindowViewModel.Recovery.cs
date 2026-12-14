using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BatchCompress.Avalonia.ViewModels;

public partial class MainWindowViewModel
{
    public ObservableCollection<RecoveryRecord> RecoveryRecords { get; } = new();
    [ObservableProperty] private RecoveryRecord? _selectedRecovery;
    [ObservableProperty] private string _recoveryMessage = "";
    public Func<Task>? ShowRecoveryRequested { get; set; }
    public Func<string, Task<bool>>? ConfirmRecoveryRequested { get; set; }
    private readonly RecoveryManagementService _recoveryManagement = new();
    private bool _recoveryScanSucceeded;

    [RelayCommand]
    private async Task ShowRecoveryAsync()
    {
        if (IsOperating) return;
        await ScanRecoveryAsync();
        if (_recoveryScanSucceeded && !_disposed && ShowRecoveryRequested is not null) await ShowRecoveryRequested();
    }
    [RelayCommand]
    private async Task ScanRecoveryAsync()
    {
        if (IsOperating) return;
        _recoveryScanSucceeded = false;
        IsOperating = true;
        var cancellation = BeginOperationCancellation();
        try
        {
            // GPT-6：先让界面提交运行状态，再派发扫描；立即取消不依赖磁盘扫描耗时。
            await Task.Yield();
            await RefreshRecoveryRecordsAsync(cancellation.Token);
            _recoveryScanSucceeded = true;
            AppendCommandLog($"[{L.RecoveryTitle}] {RecoveryMessage}\n");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { RecoveryMessage = L.RecoveryChanged; }
        catch (Exception ex) { RecoveryMessage = ex.Message; AppendCommandLog($"[{L.RecoveryTitle}] {ex.Message}\n"); }
        finally { EndOperationCancellation(); IsOperating = false; }
    }
    private async Task RefreshRecoveryRecordsAsync(System.Threading.CancellationToken token)
    {
        var output = string.IsNullOrWhiteSpace(OutputPath) ? AppContext.BaseDirectory : Path.GetFullPath(OutputPath);
        var records = await _recoveryManagement.ScanAsync(output, token);
        token.ThrowIfCancellationRequested();
        if (_disposed) return;
        RecoveryRecords.Clear(); foreach (var record in records) RecoveryRecords.Add(record);
        SelectedRecovery = null;
        RecoveryMessage = records.Count == 0 ? L.RecoveryNoRecords : string.Format(L.RecoveryCount, records.Count);
    }
    [RelayCommand]
    private async Task RestoreRecoveryAsync()
    {
        if (IsOperating || SelectedRecovery is not { CanRestore: true } selected) return;
        if (ConfirmRecoveryRequested is null || !await ConfirmRecoveryRequested(selected.Summary)) return;
        IsOperating = true;
        var cancellation = BeginOperationCancellation();
        try
        {
            var result = await _recoveryManagement.RestoreAsync(selected, cancellation.Token);
            await RefreshRecoveryRecordsAsync(cancellation.Token);
            RecoveryMessage = string.Join(Environment.NewLine, result.Messages);
            AppendCommandLog($"[{L.RecoveryTitle}] {RecoveryMessage}\n");
        }
        catch (Exception ex) { RecoveryMessage = ex.Message; AppendCommandLog($"[{L.RecoveryTitle}] {ex.Message}\n"); }
        finally { EndOperationCancellation(); IsOperating = false; }
    }
}
