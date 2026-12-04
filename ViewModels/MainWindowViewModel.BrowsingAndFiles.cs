using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Localization;
using CommunityToolkit.Mvvm.Input;

namespace BatchCompress.Avalonia.ViewModels;

// Antigravity, 2026-11-08：批次 15——拆分 MainWindowViewModel 超千行大文件。
// 本文件聚合文件系统浏览回调路由、目录与 TXT 清单加载、大小计算与刷新。
public partial class MainWindowViewModel
{
    [RelayCommand]
    private async Task BrowseSourceAsync()
    {
        if (BrowseSourceRequested != null)
        {
            await BrowseSourceRequested();
        }
    }

    [RelayCommand]
    private async Task BrowseOutputAsync()
    {
        if (BrowseOutputRequested != null)
        {
            await BrowseOutputRequested();
        }
    }

    [RelayCommand]
    private async Task BrowseTextFileAsync()
    {
        if (BrowseTextFileRequested != null)
        {
            await BrowseTextFileRequested();
        }
    }

    [RelayCommand]
    private async Task BrowseSaveFileAsync()
    {
        if (BrowseSaveFileRequested != null)
        {
            await BrowseSaveFileRequested();
        }
    }

    [RelayCommand]
    private async Task BrowseAttachmentAsync()
    {
        if (BrowseAttachmentRequested != null)
        {
            await BrowseAttachmentRequested();
        }
    }

    [RelayCommand]
    private async Task RefreshFileListAsync()
    {
        var (generation, token) = _refreshCoordinator.BeginNext();
        try
        {
            await RefreshFileListCoreAsync(generation, token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RefreshFileListCoreAsync(long generation, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || !_refreshCoordinator.IsCurrent(generation))
        {
            return;
        }

        var operationTab = CurrentOperationTab;
        var sourceMode = SourceMode;

        if (sourceMode == 0)
        {
            // 从 TXT 清单加载。
            await LoadFromTextFileAsync(operationTab, generation, cancellationToken);
        }
        else
        {
            // 从目录扫描加载。
            await LoadFromFolderAsync(operationTab, generation, cancellationToken);
        }

        // 刷新输出目录的已有大小统计。
        if (!cancellationToken.IsCancellationRequested &&
            _refreshCoordinator.IsCurrent(generation) &&
            IsCurrentOperationTab(operationTab) &&
            SourceMode == sourceMode)
        {
            await UpdateOutputSizeAsync(cancellationToken);
        }
    }

    private async Task LoadFromTextFileAsync(int operationTab, long generation, CancellationToken cancellationToken)
    {
        var textPath = SourcePath;
        var saveFilePath = SaveFilePath;
        var extension = Extension;
        var result = await Task.Run(() =>
        {
            if (string.IsNullOrEmpty(textPath) || !File.Exists(textPath))
            {
                return new TextFileImportResult();
            }

            if (operationTab == 0)
            {
                return _batchOperationService.LoadCompressionPathsFromTextFile(textPath);
            }

            return _batchOperationService.LoadFilesFromTextFileWithDiagnostics(
                textPath, saveFilePath, extension);
        }, cancellationToken);

        if (cancellationToken.IsCancellationRequested ||
            !_refreshCoordinator.IsCurrent(generation) ||
            !IsCurrentOperationTab(operationTab) ||
            SourceMode != 0)
        {
            return;
        }

        if (operationTab == 0)
        {
            SourceFileList = string.Join(Environment.NewLine, result.Paths);
            AppendTextImportDiagnostics(result, false);
            return;
        }

        var lines = new List<string>();
        foreach (var entry in result.Entries)
        {
            lines.Add(entry.FilePath);
            lines.Add(entry.Password ?? string.Empty);
        }

        SourceFileList = string.Join(Environment.NewLine, lines);
        AppendTextImportDiagnostics(result, true);
    }

    // GPT-5, 2026-08-06：导入诊断写入命令日志，保留旧版的匹配统计和分卷提示，但不阻塞批处理。
    // GPT-5, 2026-09-29：诊断文案改为读取本地化资源，跟随当前界面语言。
    private void AppendTextImportDiagnostics(TextFileImportResult result, bool passwordBook)
    {
        var type = passwordBook ? L.PasswordBookLabel : L.CompressionListLabel;
        var count = passwordBook ? result.Entries.Count : result.Paths.Count;
        var sizeGB = result.MatchedBytes / (1024.0 * 1024.0 * 1024.0);
        var estimatedSeconds = result.MatchedBytes / (1024.0 * 1024.0) / 40.0;
        AppendCommandLog(string.Format(
            L.TextImportSummary, type, result.RequestedCount, count,
            sizeGB.ToString("F3"), estimatedSeconds.ToString("F1")) + "\n");

        if (result.MissingEntries.Count > 0)
        {
            AppendCommandLog(string.Format(L.TextImportMissing, type, result.MissingEntries.Count) + "\n" +
                             string.Join(Environment.NewLine, result.MissingEntries) + Environment.NewLine);
        }

        if (result.IncompleteVolumes.Count > 0)
        {
            AppendCommandLog(string.Format(L.TextImportIncompleteVolumes, type, result.IncompleteVolumes.Count) + "\n" +
                             string.Join(Environment.NewLine, result.IncompleteVolumes) + Environment.NewLine);
        }

        if (result.AmbiguousEntries.Count > 0 || result.DuplicateVolumeEntries.Count > 0)
        {
            var ambiguous = result.AmbiguousEntries.Concat(result.DuplicateVolumeEntries);
            AppendCommandLog(string.Format(L.TextImportAmbiguous, type, ambiguous.Count()) + "\n" +
                             string.Join(Environment.NewLine, ambiguous) + Environment.NewLine);
        }

        if (!passwordBook)
        {
            return;
        }

        if (result.UnmatchedArchives.Count > 0)
        {
            AppendCommandLog(string.Format(L.PasswordBookUnmatched, result.UnmatchedArchives.Count) + "\n" +
                             string.Join(Environment.NewLine, result.UnmatchedArchives) + Environment.NewLine);
        }

        if (result.VolumeCandidates.Count > 0)
        {
            AppendCommandLog(string.Format(L.PasswordBookVolumeCandidates, result.VolumeCandidates.Count) + "\n" +
                             string.Join(Environment.NewLine, result.VolumeCandidates) + Environment.NewLine);
        }
    }

    private async Task LoadFromFolderAsync(int operationTab, long generation, CancellationToken cancellationToken)
    {
        var saveFilePath = SaveFilePath;
        var outputPath = OutputPath;
        var extension = Extension;
        var skipAlreadyProcessed = SkipAlreadyProcessed;
        var files = await Task.Run(() =>
        {
            if (string.IsNullOrEmpty(saveFilePath) || !Directory.Exists(saveFilePath))
            {
                return new List<string>();
            }

            return operationTab == 0
                ? _batchOperationService.LoadCompressionSourcesFromFolder(
                    saveFilePath, skipAlreadyProcessed, outputPath)
                : _batchOperationService.LoadArchivesFromFolder(
                    saveFilePath, extension, skipAlreadyProcessed);
        }, cancellationToken);

        if (!cancellationToken.IsCancellationRequested &&
            _refreshCoordinator.IsCurrent(generation) &&
            IsCurrentOperationTab(operationTab) &&
            SourceMode == 1)
        {
            SourceFileList = string.Join(Environment.NewLine, files);
        }
    }

    private async Task UpdateOutputSizeSafeAsync()
    {
        try
        {
            await UpdateOutputSizeAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"更新输出目录大小失败: {ex.Message}");
        }
    }

    private async Task UpdateOutputSizeAsync(CancellationToken cancellationToken = default)
    {
        var requestId = Interlocked.Increment(ref _outputSizeRequestId);
        var targetPath = OutputPath;
        var targetExtension = Extension;
        if (string.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
        {
            OutputSizeText = "0.0GB";
            return;
        }

        var size = await Task.Run(
            () => _batchOperationService.CalculateTotalSizeGB(targetPath, targetExtension),
            cancellationToken);
        if (cancellationToken.IsCancellationRequested ||
            requestId != Volatile.Read(ref _outputSizeRequestId) ||
            !string.Equals(OutputPath, targetPath, StringComparison.Ordinal) ||
            !string.Equals(Extension, targetExtension, StringComparison.Ordinal))
        {
            return;
        }

        OutputSizeText = $"{size:F1}GB";
    }

    [RelayCommand]
    private async Task OpenOutputFolderAsync()
    {
        if (!string.IsNullOrEmpty(OutputPath) && Directory.Exists(OutputPath))
        {
            await _systemIntegration.OpenFolderAsync(OutputPath);
        }
    }

    [RelayCommand]
    private async Task OpenSourceFolderAsync()
    {
        var sourceDirectory = !string.IsNullOrWhiteSpace(SaveFilePath) && Directory.Exists(SaveFilePath)
            ? SaveFilePath
            : File.Exists(SourcePath) ? Path.GetDirectoryName(Path.GetFullPath(SourcePath)) : SourcePath;

        if (!string.IsNullOrEmpty(sourceDirectory) && Directory.Exists(sourceDirectory))
        {
            await _systemIntegration.OpenFolderAsync(sourceDirectory);
        }
    }

    private async Task UpdateTotalSizeAsync(long generation, CancellationToken cancellationToken)
    {
        var targetPath = SaveFilePath;
        var calculation = await Task.Run(() => DirectorySizeCalculator.Calculate(targetPath), cancellationToken);
        if (cancellationToken.IsCancellationRequested ||
            !_refreshCoordinator.IsCurrent(generation) ||
            !string.Equals(SaveFilePath, targetPath, StringComparison.Ordinal))
        {
            return;
        }

        TotalSizeGB = calculation.Size / (1024.0 * 1024.0 * 1024.0);
        foreach (var error in calculation.Errors)
        {
            AppendCommandLog(error + "\n");
        }
    }

    private void QueueRefresh(bool includeTotalSize, bool delay = false)
    {
        var (generation, token) = _refreshCoordinator.BeginNext();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (delay)
                {
                    await Task.Delay(500, token);
                }

                if (token.IsCancellationRequested || !_refreshCoordinator.IsCurrent(generation))
                {
                    return;
                }

                await RefreshFileListCoreAsync(generation, token);
                if (includeTotalSize && !token.IsCancellationRequested && _refreshCoordinator.IsCurrent(generation))
                {
                    await UpdateTotalSizeAsync(generation, token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"队列刷新失败: {ex.Message}");
            }
        });
    }
}
