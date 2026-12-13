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

    [RelayCommand]
    private async Task ShowRecoveryAsync()
    {
        if (IsOperating) return;
        await ScanRecoveryAsync();
        if (ShowRecoveryRequested is not null) await ShowRecoveryRequested();
    }
    [RelayCommand]
    private async Task ScanRecoveryAsync()
    {
        if (IsOperating) return;
        try
        {
            var output = string.IsNullOrWhiteSpace(OutputPath) ? AppContext.BaseDirectory : Path.GetFullPath(OutputPath);
            var records = await _recoveryManagement.ScanAsync(output);
            RecoveryRecords.Clear(); foreach (var record in records) RecoveryRecords.Add(record);
            RecoveryMessage = records.Count == 0 ? L.RecoveryNoRecords : string.Format(L.RecoveryCount, records.Count);
            AppendCommandLog($"[{L.RecoveryTitle}] {RecoveryMessage}\n");
        }
        catch (Exception ex) { RecoveryMessage = ex.Message; AppendCommandLog($"[{L.RecoveryTitle}] {ex.Message}\n"); }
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
            var messages = await _recoveryManagement.RestoreAsync(selected, cancellation.Token);
            RecoveryMessage = string.Join(Environment.NewLine, messages);
            AppendCommandLog($"[{L.RecoveryTitle}] {RecoveryMessage}\n");
        }
        catch (Exception ex) { RecoveryMessage = ex.Message; AppendCommandLog($"[{L.RecoveryTitle}] {ex.Message}\n"); }
        finally { EndOperationCancellation(); IsOperating = false; }
    }
}
