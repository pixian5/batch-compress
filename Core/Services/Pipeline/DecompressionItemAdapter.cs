using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Localization;
using Microsoft.Extensions.Logging;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

/// <summary>
/// 解压条目：携带分卷解析结果；解压输出由每项独立事务管理。
/// </summary>
internal sealed class PreparedDecompressionItem : PreparedBatchItem
{
    /// <summary>已解析的首卷路径（引擎实际调用的归档入口）。</summary>
    public required string ArchivePath { get; init; }

    /// <summary>分卷组解析结果，含后处理使用的整组文件集合。</summary>
    public required ArchiveVolumeResolveResult Resolved { get; init; }

    /// <summary>原始 TXT 条目（保留条目密码与列表大小回退）。</summary>
    public required FileEntry Entry { get; init; }
    public IPostProcessGuard? PostProcessGuard { get; set; }

    public override string BuildFailedLogMessage(string? errorMessage) =>
        $"Extraction failed: {DisplayName} - {errorMessage}";
}

/// <summary>
/// 解压循环适配器。
/// GLM-5.3, 2026-11-04：批次 2 阶段 1 从 BatchOperationService.BatchDecompressAsync
/// 迁移出的逐项准备与执行逻辑；行为与迁移前逐字等价，由解压循环表征测试锁定。
/// 每个批次创建一个实例：跨条目的重复任务去重集合保存在实例字段中。
/// </summary>
internal sealed class DecompressionItemAdapter : IBatchItemAdapter<FileEntry>
{
    private readonly IArchiveEngine _archiveEngine;
    private readonly BatchOperationOptions _options;
    private readonly ILogger? _logger;
    private readonly ProtectedArchiveInputs? _protectedInputs;
    private readonly HashSet<string> _processedArchives = new(VolumeAwarePathComparer.Instance);

    // 报告给界面与命令行的逐项状态消息跟随当前界面语言。
    private static LanguageStrings L => LocalizationService.Instance.Strings;

    public DecompressionItemAdapter(
        IArchiveEngine archiveEngine,
        BatchOperationOptions options,
        ILogger? logger = null,
        ProtectedArchiveInputs? protectedInputs = null)
    {
        _archiveEngine = archiveEngine;
        _options = options;
        _logger = logger;
        _protectedInputs = protectedInputs;
    }

    private void Log(LogLevel level, string message)
    {
        _logger?.Log(level, message);
    }

    public string BuildBatchCompletedLogMessage(OperationProgressInfo progressInfo) =>
        $"Batch decompression complete. Success: {progressInfo.SuccessCount}, Failed: {progressInfo.FailCount}";

    // 解压侧历史上在关机前输出这条诊断日志。
    public string? ShutdownRequestLogMessage => "Shutdown requested after completion";

    public Task<PreparedBatchItem?> PrepareAsync(
        FileEntry entry,
        BatchOperationOptions options,
        OperationProgressInfo progressInfo,
        IProgress<OperationProgressInfo> progress)
    {
        // GPT-5, 2026-08-05：TXT 列表可由用户编辑，因此执行时再次实施相同的元数据过滤。
        if (SystemMetadataFileFilter.ShouldSkip(entry.FilePath))
        {
            Log(LogLevel.Debug, $"Skipping system metadata archive: {entry.FilePath}");
            return Task.FromResult<PreparedBatchItem?>(null);
        }

        var inspection = BatchPreflightService.InspectDecompressionPath(entry.FilePath);
        if (inspection.Status == DecompressionPathStatus.Missing)
        {
            Log(LogLevel.Warning, $"Archive not found: {entry.FilePath}");
            progressInfo.NonExistCount++;
            progressInfo.Message = string.Format(L.ItemNotFound, entry.FilePath);
            progressInfo.IsError = true;
            progress.Report(progressInfo);
            return Task.FromResult<PreparedBatchItem?>(null);
        }

        if (inspection.Status == DecompressionPathStatus.ResolutionError)
        {
            Log(LogLevel.Warning, $"无法解析归档：{entry.FilePath}：{inspection.ErrorMessage}");
            progressInfo.NonExistCount++;
            progressInfo.Message = BatchOperationService.FormatDecompressionIssue(inspection, entry.FilePath);
            progressInfo.IsError = true;
            progress.Report(progressInfo);
            return Task.FromResult<PreparedBatchItem?>(null);
        }

        if (inspection.Status is DecompressionPathStatus.CaseAmbiguity or DecompressionPathStatus.DuplicateVolumes)
        {
            progressInfo.AmbiguousArchiveCount++;
            progressInfo.IgnoreCount++;
            progressInfo.Message = BatchOperationService.FormatDecompressionIssue(inspection, entry.FilePath);
            progressInfo.IsError = true;
            Log(LogLevel.Warning, progressInfo.Message);
            progress.Report(progressInfo);
            return Task.FromResult<PreparedBatchItem?>(null);
        }

        if (inspection.Status == DecompressionPathStatus.IncompleteVolumes)
        {
            progressInfo.IncompleteVolumeCount++;
            progressInfo.IgnoreCount++;
            progressInfo.Message = BatchOperationService.FormatDecompressionIssue(inspection, entry.FilePath);
            progressInfo.IsError = true;
            Log(LogLevel.Warning, progressInfo.Message);
            progress.Report(progressInfo);
            return Task.FromResult<PreparedBatchItem?>(null);
        }

        var resolved = inspection.Resolved!;
        var archivePath = inspection.ArchivePath!;

        if (!_processedArchives.Add(Path.GetFullPath(archivePath)))
        {
            Log(LogLevel.Debug, $"Skipping duplicate archive task: {archivePath}");
            progressInfo.IgnoreCount++;
            // WorkBuddy, 2026-11-16：0.8.13——串行路径改用克隆快照后，只加计数不上报
            // 会让消费者完全看不到这次跳过；这里显式上报一次。
            progressInfo.Message = string.Format(L.DuplicateArchiveSkipped, archivePath);
            progressInfo.IsError = false;
            progress.Report(progressInfo);
            return Task.FromResult<PreparedBatchItem?>(null);
        }

        var archiveName = Path.GetFileName(archivePath);
        progressInfo.CurrentFile = archiveName;
        progressInfo.CurrentSourcePath = archivePath;
        Log(LogLevel.Debug, $"Processing: {archiveName}");

        // 按选项跳过已经完成解压的归档。
        if (options.SkipAlreadyProcessed && archiveName.Contains("【已解压】"))
        {
            Log(LogLevel.Debug, $"Skipping already processed: {archiveName}");
            progressInfo.IgnoreCount++;
            return Task.FromResult<PreparedBatchItem?>(null);
        }

        // 优先使用 TXT 条目密码，再使用全局密码策略。
        string? password = entry.Password;
        if (string.IsNullOrEmpty(password) && options.UseRandomPassword)
        {
            var passwordName = PasswordUtility.GetPasswordSourceName(
                resolved.LogicalArchiveName,
                options.PasswordNameMode);
            password = PasswordUtility.GenerateDecompressionPassword(passwordName);
        }
        else if (string.IsNullOrEmpty(password) && !string.IsNullOrEmpty(options.CustomPassword))
        {
            password = options.CustomPassword;
        }

        // 将批处理选项转换为归档引擎选项。
        var archiveOptions = new ArchiveOptions
        {
            // GPT-5, 2026-08-07：统一解析器已经处理数字分卷，不能让 Path.GetExtension 把 .001 当成格式。
            ArchiveFormat = resolved.ActualExtension.Length > 0
                ? resolved.ActualExtension
                : options.Extension,
            Password = password,
            ExistingFileMode = options.ExistingFileMode,
            StrictExtract = options.StrictExtract,
            PreserveFullData = options.PreserveFullData
        };

        return Task.FromResult<PreparedBatchItem?>(new PreparedDecompressionItem
        {
            DisplayName = archiveName,
            CurrentSourcePath = archivePath,
            Options = archiveOptions,
            StartedMessage = string.Format(L.ExtractionStarted, archiveName),
            StartedLogMessage = $"Extraction started: {archiveName}",
            SucceededLogMessage = $"Extraction successful: {archiveName}",
            CommandLabel = L.ExtractionCommandLabel,
            ArchivePath = archivePath,
            Resolved = resolved,
            Entry = entry
        });
    }

    public async Task<ArchiveResult> ExecuteAsync(PreparedBatchItem item, CancellationToken cancellationToken)
    {
        var prepared = (PreparedDecompressionItem)item;

        ArchiveResult? result = null;
        try
        {
            var outputDirectory = OutputPathResolver.Resolve(_options.OutputPath, prepared.ArchivePath);
            var engine = FullDataPolicy.Engine(_archiveEngine, prepared.Options);
            using var transaction = new ExtractionOutputTransaction(
                outputDirectory, message => Log(LogLevel.Warning, message), message => Log(LogLevel.Debug, message),
                protectedInputs: _protectedInputs, preserveFullData: prepared.Options.PreserveFullData);
            // GPT-6：需要移除归档时只读取冻结整组副本，来源变化不能影响已完成的提取证明。
            var inputWorkspace = prepared.Workspace = _options.DeleteSourceAfter || _options.MoveSourceAfter || prepared.Options.PreserveFullData
                ? new CompressionUpdateWorkspace(prepared.ArchivePath, message => Log(LogLevel.Warning, message)) : null;
            var inputs = new List<(string Source, CompressionSourceSnapshot Snapshot)>();
            var entryPath = prepared.ArchivePath;
            if (inputWorkspace is not null)
            {
                using var freezePhase = new PhaseMeasurement("extract.freeze", prepared.ArchivePath, message => Log(LogLevel.Debug, message));
                foreach (var source in prepared.Resolved.FilesForPostProcessing)
                {
                    var snapshot = await CompressionSourceSnapshot.CopyAsync(source,
                        Path.Combine(Path.GetDirectoryName(inputWorkspace.OutputPath)!, "inputs"), cancellationToken).ConfigureAwait(false);
                    inputs.Add((source, snapshot));
                    if (VolumeAwarePathComparer.Instance.Equals(source, prepared.ArchivePath)) entryPath = snapshot.Path;
                }
            }
            // GPT-6, 2026-12-12：引擎失败/取消只影响私有暂存目录，绝不扫描并清理共享输出。
            using (new PhaseMeasurement("extract.engine", prepared.ArchivePath, message => Log(LogLevel.Debug, message)))
                result = await engine.ExtractAsync(entryPath, transaction.StagingDirectory, prepared.Options, cancellationToken);
            if (result.Success)
            {
                ExtractionContentProof? proof = null;
                string? preservation = null;
                if (prepared.Options.PreserveFullData)
                    FullDataPolicy.EnsureNewTargets(transaction.StagingDirectory, outputDirectory);
                if (inputWorkspace is not null)
                {
                    using var proofPhase = new PhaseMeasurement("extract.manifest", prepared.ArchivePath, message => Log(LogLevel.Debug, message));
                    try { proof = await ExtractionContentProof.CaptureAsync(transaction.StagingDirectory, cancellationToken, prepared.Options.PreserveFullData).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                    { preservation = ex.Message; }
                }
                using (new PhaseMeasurement("extract.publish", prepared.ArchivePath, message => Log(LogLevel.Debug, message)))
                    await transaction.CommitAsync(prepared.Options.ExistingFileMode, result.RenameConflictingExtractedFiles, cancellationToken);
                if (proof is not null)
                    prepared.PostProcessGuard = new ExtractionPostProcessGuard(outputDirectory, proof,
                        relative => transaction.ResolvePublishedPath(relative), inputs, message => Log(LogLevel.Warning, message),
                        message => Log(LogLevel.Debug, message));
                if (preservation is not null) result = result with { SourcePreservationReason = preservation };
            }
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (result ?? new ArchiveResult()) with
            {
                Success = false,
                ExitCode = -5,
                ErrorMessage = $"解压或提交结果失败：{ex.Message}"
            };
        }
    }

    public long MeasuredBytes(PreparedBatchItem item, double processedSizeGBBefore)
    {
        var prepared = (PreparedDecompressionItem)item;

        // 以当前归档大小累计处理量。
        // GLM-5.3, 2026-11-03：防御解压成功后、统计前分卷被外部删除（杀毒或用户操作）
        // 的竞态；统计失败回退到列表大小。
        try
        {
            return prepared.Resolved.FilesForPostProcessing.Count > 0
                ? prepared.Resolved.FilesForPostProcessing.Sum(path => new FileInfo(path).Length)
                : prepared.Entry.FileSize;
        }
        catch (Exception ex)
        {
            Log(LogLevel.Warning, $"统计归档大小失败，回退到列表大小：{prepared.Entry.FilePath}：{ex.Message}");
            return prepared.Entry.FileSize;
        }
    }

    public PostProcessRequest BuildPostProcessRequest(PreparedBatchItem item, BatchOperationOptions options)
    {
        var prepared = (PreparedDecompressionItem)item;

        // 直接使用解压前已经校验过的整组文件集合（避免后处理阶段解析出不同结果）；
        // 移动前整组预检语义保留：任一目标冲突即保留整组、只计一次失败。
        return new PostProcessRequest(
            options.DeleteSourceAfter ? PostProcessMode.Delete :
            options.MoveSourceAfter ? PostProcessMode.Move : PostProcessMode.None,
            prepared.Resolved.FilesForPostProcessing,
            "【已解压】",
            L.PostProcessItemDecompressionArchive,
            PostProcessItemKind.DecompressionArchive,
            PreflightWholeGroup: true) { Guard = prepared.PostProcessGuard };
    }

    public void OnExecutionFailed(PreparedBatchItem item)
    {
        // 发布事务自行回滚，冻结工作区由条目统一释放。
    }
}
