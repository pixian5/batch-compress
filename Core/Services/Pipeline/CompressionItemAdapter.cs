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
/// 压缩条目：携带引擎调用与附件暂存目录清理所需的路径信息。
/// </summary>
internal sealed class PreparedCompressionItem : PreparedBatchItem
{
    /// <summary>待压缩的源文件或源目录。</summary>
    public required string SourcePath { get; init; }

    /// <summary>输出归档基础路径（可能由引擎生成多个分卷）。</summary>
    public required string OutputPath { get; init; }

    /// <summary>附件暂存目录；无附件或附件全部存在时为 null。</summary>
    public required string? StagingDirectory { get; init; }

    // WorkBuddy, 2026-11-17：0.8.15——覆盖模式先把旧卷改名备份，成功后再删除；
    // 失败或取消时按备份路径恢复，避免新归档失败导致新旧全失。
    public CompressionOutputTransaction? OutputTransaction { get; set; }
    public bool CleanupCompleted { get; set; }
    public bool ExecutionStarted { get; set; }
    public bool RequiresSourceProtection { get; init; }
    public CompressionPostProcessGuard? PostProcessGuard { get; set; }

    public override string BuildFailedLogMessage(string? errorMessage) =>
        $"Compression failed: {DisplayName} - {errorMessage}";

}

/// <summary>
/// 压缩循环适配器。
/// GLM-5.3, 2026-11-04：批次 2 阶段 1 从 BatchOperationService.BatchCompressAsync
/// 迁移出的逐项准备与执行逻辑；行为与迁移前逐字等价，由压缩循环表征测试锁定。
/// </summary>
internal sealed class CompressionItemAdapter : IBatchItemAdapter<string>
{
    private readonly IArchiveEngine _archiveEngine;
    private readonly string _normalizedFormat;
    private readonly ArchiveFormatDefinition _formatDefinition;
    private readonly ILogger? _logger;
    private readonly ProtectedCompressionSources? _protectedSources;

    // 报告给界面与命令行的逐项状态消息跟随当前界面语言。
    private static LanguageStrings L => LocalizationService.Instance.Strings;

    public CompressionItemAdapter(
        IArchiveEngine archiveEngine,
        string normalizedFormat,
        ArchiveFormatDefinition formatDefinition,
        ILogger? logger = null,
        ProtectedCompressionSources? protectedSources = null)
    {
        _archiveEngine = archiveEngine;
        _normalizedFormat = normalizedFormat;
        _formatDefinition = formatDefinition;
        _logger = logger;
        _protectedSources = protectedSources;
    }

    private void Log(LogLevel level, string message)
    {
        _logger?.Log(level, message);
    }

    public string BuildBatchCompletedLogMessage(OperationProgressInfo progressInfo) =>
        $"Batch compression complete. Success: {progressInfo.SuccessCount}, Failed: {progressInfo.FailCount}";

    // 压缩侧历史上在关机前没有诊断日志。
    public string? ShutdownRequestLogMessage => null;

    public Task<PreparedBatchItem?> PrepareAsync(
        string sourcePath,
        BatchOperationOptions options,
        OperationProgressInfo progressInfo,
        IProgress<OperationProgressInfo> progress)
    {
        // GPT-5, 2026-08-05：防御手工编辑列表绕过正常枚举的情况。
        if (SystemMetadataFileFilter.ShouldSkip(sourcePath))
        {
            Log(LogLevel.Debug, $"Skipping system metadata path: {sourcePath}");
            return Task.FromResult<PreparedBatchItem?>(null);
        }

        // 手工编辑列表后仍需再次检查文件或目录是否存在。
        if (!File.Exists(sourcePath) && !Directory.Exists(sourcePath))
        {
            Log(LogLevel.Warning, $"Source not found: {sourcePath}");
            progressInfo.NonExistCount++;
            progressInfo.Message = string.Format(L.ItemNotFound, sourcePath);
            progressInfo.IsError = true;
            progress.Report(progressInfo);
            return Task.FromResult<PreparedBatchItem?>(null);
        }

        var name = Path.GetFileName(sourcePath);
        progressInfo.CurrentFile = name;
        progressInfo.CurrentSourcePath = sourcePath;
        Log(LogLevel.Debug, $"Processing: {name}");

        // 按选项跳过已经完成压缩的项目。
        if (options.SkipAlreadyProcessed && name.Contains("【已压缩】"))
        {
            Log(LogLevel.Debug, $"Skipping already processed: {name}");
            progressInfo.IgnoreCount++;
            return Task.FromResult<PreparedBatchItem?>(null);
        }

        // 使用来源项目名称构造输出归档名称。
        var outputPath = BuildOutputPath(options.OutputPath, sourcePath, _normalizedFormat);
        var outputDirectory = Path.GetDirectoryName(outputPath) ?? Directory.GetCurrentDirectory();
        _protectedSources?.EnsureOutputSafe(outputPath);
        Directory.CreateDirectory(outputDirectory);
        var outputFileName = Path.GetFileName(outputPath);

        // 根据用户选择处理已有输出文件。分卷输出可能没有基础文件，必须检查全部卷。
        var existingOutputFiles = ArchiveVolumeResolver.ResolveOutputFiles(outputPath);
        if (existingOutputFiles.Count > 0)
        {
            if (options.ExistingFileMode == ExistingFileMode.Skip)
            {
                Log(LogLevel.Debug, $"Skipping existing output: {outputPath}");
                progressInfo.IgnoreCount++;
                progressInfo.Message = string.Format(L.SkipExistingOutput, outputFileName);
                progressInfo.IsError = false;
                progress.Report(progressInfo);
                return Task.FromResult<PreparedBatchItem?>(null);
            }
            else if (options.ExistingFileMode == ExistingFileMode.Overwrite)
            {
                // WorkBuddy, 2026-11-17：0.8.15——不再在准备阶段删除旧归档。
                // 真正执行时先把旧卷改名备份，成功后再删除，失败则恢复。
                Log(LogLevel.Debug, $"Overwrite requested for existing output: {outputPath}");
            }
        }

        // 按当前选项生成单个归档的密码。
        string? password = null;
        if (options.UseRandomPassword && _formatDefinition.SupportsPassword)
        {
            var passwordName = PasswordUtility.GetPasswordSourceName(outputFileName, options.PasswordNameMode);
            password = PasswordUtility.GenerateCompressionPassword(passwordName);
        }
        else if (!string.IsNullOrEmpty(options.CustomPassword))
        {
            password = options.CustomPassword;
        }

        // GPT-5, 2026-08-05：每个来源项目只转换一次批处理默认值到更窄的引擎契约。
        var archiveOptions = new ArchiveOptions
        {
            ArchiveFormat = _normalizedFormat,
            Password = password,
            CompressionLevel = options.CompressionLevel,
            SolidArchive = options.SolidArchive,
            QuickOpen = options.QuickOpen,
            TestArchive = options.TestArchive,
            PreserveFullData = options.PreserveFullData,
            CommentFile = options.CommentFile,
            TempDirectory = string.IsNullOrWhiteSpace(options.TempDirectory)
                ? outputDirectory
                : options.TempDirectory,
            ExistingFileMode = options.ExistingFileMode,
            RecoveryRecordPercent = options.RecoveryRecordPercent,
            LockArchive = options.LockArchive,
            RarStoreOnlyExtensions = _normalizedFormat.Equals("rar", StringComparison.OrdinalIgnoreCase)
                ? options.RarStoreOnlyExtensions
                : null,
            VolumeSize = !string.IsNullOrEmpty(options.VolumeSize) ?
                options.VolumeSize + options.VolumeSizeUnit : null
        };

        // GPT-5, 2026-08-06：附件直接作为额外输入交给归档程序。存在的路径保留其 basename，
        // 不存在的路径只在临时暂存目录创建空目录，避免修改用户源目录。
        var stagingDirectory = CreateAttachmentInputs(options, out var attachmentInputs);
        archiveOptions.AdditionalInputs = attachmentInputs;

        return Task.FromResult<PreparedBatchItem?>(new PreparedCompressionItem
        {
            DisplayName = name,
            CurrentSourcePath = sourcePath,
            Options = archiveOptions,
            StartedMessage = string.Format(L.CompressionStarted, name),
            StartedLogMessage = $"Compression started: {name} -> {outputFileName}",
            SucceededLogMessage = $"Compression successful: {name} -> {outputFileName}",
            CommandLabel = L.CompressionCommandLabel,
            SourcePath = sourcePath,
            OutputPath = outputPath,
            StagingDirectory = stagingDirectory,
            RequiresSourceProtection = options.DeleteSourceAfter || options.MoveSourceAfter
        });
    }

    public async Task<ArchiveResult> ExecuteAsync(PreparedBatchItem item, CancellationToken cancellationToken)
    {
        var prepared = (PreparedCompressionItem)item;
        using var outputTransaction = new CompressionOutputTransaction(prepared.OutputPath, [],
            message => Log(LogLevel.Warning, message), message => Log(LogLevel.Debug, message));
        prepared.OutputTransaction = outputTransaction;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 只恢复当前归档组，无关坏记录不再阻断同目录任务。
            OutputBackupRecovery.RecoverDirectory(Path.GetDirectoryName(prepared.OutputPath)!, _protectedSources,
                prepared.OutputPath, message => Log(LogLevel.Warning, message));
            CompressionWorkspaceRegistration.Recover(prepared.OutputPath, message => Log(LogLevel.Warning, message),
                _protectedSources, cancellationToken);
            // GPT-6, 2026-12-12：输出主文件暂时不存在也可能有覆盖任务在途，先锁定后再读取归档组。
            outputTransaction.LockOutput(recoverPending: true, protection: _protectedSources);
            _protectedSources?.EnsureOutputSafe(prepared.OutputPath);
            // 更新副本共用解压发布日志，下一次压缩同样先恢复中断提交。
            using (var recovery = new ExtractionOutputTransaction(Path.GetDirectoryName(prepared.OutputPath)!,
                       message => Log(LogLevel.Warning, message), message => Log(LogLevel.Debug, message),
                       protectedCompressionSources: _protectedSources))
                await recovery.RecoverOnlyAsync(cancellationToken).ConfigureAwait(false);
            var existingArchives = ArchiveVolumeResolver.ResolveOutputFiles(prepared.OutputPath);
            foreach (var path in existingArchives) _protectedSources?.EnsureUnprotected(path);
            // 准备与获得输出租约之间可能有另一批次完成，必须重新应用跳过策略。
            if (prepared.Options.ExistingFileMode == ExistingFileMode.Skip && existingArchives.Count > 0)
                return new ArchiveResult { Success = false, ExitCode = -5,
                    ErrorMessage = "输出已被其他任务创建，未覆盖现有归档，来源已保留。" };
            var updating = prepared.Options.ExistingFileMode == ExistingFileMode.Update && existingArchives.Count > 0;
            if (updating && (!string.IsNullOrWhiteSpace(prepared.Options.VolumeSize) ||
                existingArchives.Count != 1 || !FileSystemPathIdentity.GetComparer(prepared.OutputPath)
                    .Equals(existingArchives[0], prepared.OutputPath)))
            {
                return new ArchiveResult { Success = false, ExitCode = -5, ErrorMessage = L.UpdateVolumeUnsupported };
            }

            prepared.ExecutionStarted = true;
            var result = await ExecuteWorkspaceAsync(prepared, outputTransaction, existingArchives,
                updating, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (!result.Success)
            {
                OnExecutionFailed(prepared);
            }
            else
            {
                prepared.CleanupCompleted = true;
            }

            return result;
        }
        catch (IOException ex) when (!prepared.ExecutionStarted)
        {
            OnExecutionFailed(prepared);
            Log(LogLevel.Warning, $"输出准备失败：{prepared.OutputPath}。{ex.Message}");
            return new ArchiveResult { Success = false, ExitCode = -5, ErrorMessage = ex.Message };
        }
        catch (Exception)
        {
            OnExecutionFailed(prepared);
            throw;
        }
        finally
        {
            // 取消或异常路径同样必须清理附件暂存目录（表征测试：取消传播场景 2）。
            if (prepared.StagingDirectory != null)
            {
                try { Directory.Delete(prepared.StagingDirectory, recursive: true); }
                catch (Exception ex) { Log(LogLevel.Warning, $"清理附件暂存目录失败：{ex.Message}"); }
            }
        }
    }

    private async Task<ArchiveResult> ExecuteWorkspaceAsync(PreparedCompressionItem item,
        CompressionOutputTransaction transaction, IReadOnlyList<string> originals,
        bool updating, CancellationToken cancellationToken)
    {
        var workspace = item.Workspace = new CompressionUpdateWorkspace(item.OutputPath, message => Log(LogLevel.Warning, message),
            item.Options.TempDirectory);
        item.Options.TempDirectory = workspace.TemporaryDirectory;
        Log(LogLevel.Debug, $"压缩任务私有目录：{item.OutputPath} -> {workspace.OutputPath}；更新：{updating}");
        if (updating) await workspace.CopyInputsAsync(originals, cancellationToken).ConfigureAwait(false);
        // 更新会替换唯一旧归档，真实引擎必须完成完整性校验后才能发布。
        if (updating) item.Options.TestArchive = true;
        var input = item.SourcePath;
        var engine = FullDataPolicy.Engine(_archiveEngine, item.Options);
        CompressionSourceSnapshot? frozen = null;
        if (item.RequiresSourceProtection || item.Options.PreserveFullData)
        {
            CompressionSourceSnapshot snapshot;
            try
            {
                using var freezePhase = new PhaseMeasurement("compress.freeze", item.SourcePath, message => Log(LogLevel.Debug, message));
                snapshot = await CompressionSourceSnapshot.CopyAsync(item.SourcePath,
                    Path.Combine(Path.GetDirectoryName(workspace.OutputPath)!, "inputs"), cancellationToken, item.Options.PreserveFullData).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log(LogLevel.Warning, $"来源冻结失败，未归档且保留来源：{item.SourcePath}；{ex.Message}");
                return new ArchiveResult { Success = false, ExitCode = -5, ErrorMessage = ex.Message };
            }
            frozen = snapshot;
            if (item.RequiresSourceProtection)
                item.PostProcessGuard = new CompressionPostProcessGuard(item.SourcePath, item.OutputPath,
                    snapshot, message => Log(LogLevel.Warning, message), message => Log(LogLevel.Debug, message));
            input = snapshot.Path;
        }
        ArchiveResult result;
        using (new PhaseMeasurement("compress.engine", item.SourcePath, message => Log(LogLevel.Debug, message)))
            result = await engine.CompressAsync(input, workspace.OutputPath, item.Options, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Success)
        {
            // 更新可能跳过部分输入，只有逐成员解包内容一致才授予来源删除/移动资格。
            string? updatePreservation = null;
            if (item.Options.PreserveFullData || updating && item.PostProcessGuard is not null)
            {
                using var proofPhase = new PhaseMeasurement("compress.proof", item.SourcePath, message => Log(LogLevel.Debug, message));
                var complete = await ArchiveSourceVerification.MatchesAsync(engine, workspace.OutputPath,
                    item.Options, frozen!,
                    Path.Combine(Path.GetDirectoryName(workspace.OutputPath)!, "verify"), cancellationToken,
                    message => Log(LogLevel.Warning, message)).ConfigureAwait(false);
                if (!complete && item.Options.PreserveFullData)
                    return result with { Success = false, ExitCode = -5, ErrorMessage = L.FullDataVerificationFailed };
                if (!complete) updatePreservation = L.PostProcessSkippedUpdate;
            }
            if (item.PostProcessGuard is not null)
                await item.PostProcessGuard.CaptureOutputsAsync(workspace.OutputPath, cancellationToken).ConfigureAwait(false);
            _protectedSources?.EnsureOutputSafe(item.OutputPath);
            using (new PhaseMeasurement("compress.publish", item.SourcePath, message => Log(LogLevel.Debug, message)))
                await workspace.PublishAsync(item.OutputPath, transaction, _protectedSources, cancellationToken).ConfigureAwait(false);
            Log(LogLevel.Debug, $"压缩私有结果发布完成：{item.OutputPath}");
            // 工具返回0不等于收入证明；已要求后处理且逐成员验证通过时，才解除更新来源保留限制。
            if (updating) result = result with { SourcePreservationReason = item.PostProcessGuard is null
                ? L.PostProcessSkippedUpdate : updatePreservation };
        }
        return result;
    }

    public long MeasuredBytes(PreparedBatchItem item, double processedSizeGBBefore)
    {
        var prepared = (PreparedCompressionItem)item;
        var outputBytes = CalculateArchiveOutputBytes(prepared.OutputPath);
        if (outputBytes > 0)
        {
            var sizeGB = outputBytes / (1024.0 * 1024.0 * 1024.0);
            Log(LogLevel.Debug,
                $"Output size: {sizeGB:F3} GB ({outputBytes} bytes), Total processed: {processedSizeGBBefore + sizeGB:F3} GB");
        }

        return outputBytes;
    }

    public PostProcessRequest BuildPostProcessRequest(PreparedBatchItem item, BatchOperationOptions options)
    {
        var prepared = (PreparedCompressionItem)item;
        return new PostProcessRequest(
            options.DeleteSourceAfter ? PostProcessMode.Delete :
            options.MoveSourceAfter ? PostProcessMode.Move : PostProcessMode.None,
            [prepared.SourcePath],
            "【已压缩】",
            L.PostProcessItemCompressionSource,
            PostProcessItemKind.CompressionSource,
            PreflightWholeGroup: false) { Guard = prepared.PostProcessGuard };
    }

    /// <summary>按执行器的统一命名规则计算输出路径，不创建目录。</summary>
    public static string BuildOutputPath(string? configuredOutputPath, string sourcePath, string normalizedFormat)
    {
        var outputDirectory = OutputPathResolver.Resolve(configuredOutputPath, sourcePath);
        var outputFileName = Path.GetFileName(sourcePath) + "." + normalizedFormat;
        return Path.Combine(outputDirectory, outputFileName);
    }

    // Antigravity, 2026-11-07：批次 13——压缩失败或取消时回滚本次新增的在途未完成文件与分卷残片。
    public void OnExecutionFailed(PreparedBatchItem item)
    {
        var prepared = (PreparedCompressionItem)item;
        if (prepared.CleanupCompleted) return;
        // 引擎仅写私有目录；共享输出目录不再按前缀扫描删除。
        prepared.OutputTransaction?.Rollback();
        prepared.CleanupCompleted = true;
    }

    private static string? CreateAttachmentInputs(BatchOperationOptions options, out string[] inputs)
    {
        inputs = [];
        if (!options.AddEnclosures || options.EnclosureDirectories is not { Length: > 0 })
        {
            return null;
        }

        string? stagingDirectory = null;
        var result = new List<string>();
        foreach (var rawPath in options.EnclosureDirectories)
        {
            var path = rawPath.Trim();
            if (path.Length == 0 || SystemMetadataFileFilter.ShouldSkip(path))
            {
                continue;
            }

            if (File.Exists(path) || Directory.Exists(path))
            {
                result.Add(Path.GetFullPath(path));
                continue;
            }

            stagingDirectory ??= Path.Combine(Path.GetTempPath(), $"batch-compress-attachments-{Guid.NewGuid():N}");
            var safeName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(safeName) || safeName is "." or "..")
            {
                safeName = "附件";
            }

            var emptyDirectory = Path.Combine(stagingDirectory, safeName);
            Directory.CreateDirectory(emptyDirectory);
            result.Add(emptyDirectory);
        }

        inputs = result.Distinct(VolumeAwarePathComparer.Instance).ToArray();
        return stagingDirectory;
    }

    private static long CalculateArchiveOutputBytes(string outputPath)
    {
        try
        {
            var files = ArchiveVolumeResolver.ResolveOutputFiles(outputPath)
                .Where(File.Exists)
                .Distinct(FileSystemPathIdentity.GetComparer(outputPath))
                .ToArray();
            if (files.Length > 0)
            {
                return files.Sum(path => new FileInfo(path).Length);
            }

            return File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
        }
        catch
        {
            // 归档已成功时统计失败不应改变成功结果；记录后回退到基础路径。
            return File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
        }
    }
}
