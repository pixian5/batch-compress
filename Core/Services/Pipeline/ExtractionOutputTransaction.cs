using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Core.Interfaces;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

/// <summary>
/// GPT-6, 2026-12-12：每项独立解压，成功后才合并输出；回滚只撤销本次提交拥有的路径。
/// 引擎可并发运行，短暂的提交/回滚阶段串行，避免同目录及嵌套目录交叉覆盖。
/// </summary>
internal sealed class ExtractionOutputTransaction : IDisposable
{
    private static readonly SemaphoreSlim CommitGate = new(1, 1);
    private readonly string _outputDirectory;
    private readonly string _workspaceDirectory;
    private readonly Action<string> _warn;
    private readonly Action<string>? _trace;
    private readonly List<Replacement> _replacements = new();
    private readonly List<string> _createdDirectories = new();
    private bool _preserveWorkspace;

    public string StagingDirectory { get; }

    public ExtractionOutputTransaction(string outputDirectory, Action<string> warn, Action<string>? trace = null)
    {
        _outputDirectory = Path.GetFullPath(outputDirectory);
        _warn = warn;
        _trace = trace;
        // 暂存目录放在目标卷的最近既有父目录，既不提前创建最终输出，也避免跨卷移动。
        var parent = _outputDirectory;
        while (!Directory.Exists(parent))
        {
            parent = Path.GetDirectoryName(parent)
                ?? throw new DirectoryNotFoundException(outputDirectory);
        }

        _workspaceDirectory = Path.Combine(parent, $".batchcompress-extract-{Guid.NewGuid():N}");
        StagingDirectory = Path.Combine(_workspaceDirectory, "files");
        Directory.CreateDirectory(StagingDirectory);
        _trace?.Invoke($"已创建解压暂存目录：{StagingDirectory}；最终输出：{_outputDirectory}");
    }

    public async Task CommitAsync(
        ExistingFileMode mode,
        bool renameConflicts,
        CancellationToken cancellationToken)
    {
        await CommitGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _trace?.Invoke($"开始提交解压输出：{_outputDirectory}；已有文件策略：{mode}；冲突重命名：{renameConflicts}");
            cancellationToken.ThrowIfCancellationRequested();
            EnsureDirectory(_outputDirectory);
            MergeDirectory(StagingDirectory, _outputDirectory, mode, renameConflicts, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _trace?.Invoke($"解压输出提交成功：{_outputDirectory}；文件变更：{_replacements.Count}；新增目录：{_createdDirectories.Count}");
        }
        catch (Exception commitError)
        {
            _warn($"解压提交失败，开始回滚：{_outputDirectory}；原因：{commitError.Message}");
            var rollbackErrors = Rollback();
            if (rollbackErrors.Count > 0)
            {
                // 恢复失败时保留备份；Dispose 绝不能再把唯一旧副本一起清掉。
                _preserveWorkspace = true;
                throw new IOException(
                    $"提交解压结果失败，部分备份保留在 {_workspaceDirectory}",
                    new AggregateException(new[] { commitError }.Concat(rollbackErrors)));
            }

            throw;
        }
        finally
        {
            CommitGate.Release();
        }
    }

    private void MergeDirectory(
        string sourceDirectory,
        string targetDirectory,
        ExistingFileMode mode,
        bool renameConflicts,
        CancellationToken cancellationToken)
    {
        foreach (var source in Directory.EnumerateFileSystemEntries(sourceDirectory).OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = Path.Combine(targetDirectory, Path.GetFileName(source));
            var attributes = File.GetAttributes(source);
            if (attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                if (TryGetAttributes(target, out var existing) && !existing.HasFlag(FileAttributes.Directory) && mode == ExistingFileMode.Skip)
                {
                    continue;
                }

                var existed = Directory.Exists(target);
                EnsureDirectory(target);
                MergeDirectory(source, target, mode, renameConflicts, cancellationToken);
                if (!existed)
                {
                    Directory.SetLastWriteTimeUtc(target, Directory.GetLastWriteTimeUtc(source));
                }
                continue;
            }

            var targetExists = TryGetAttributes(target, out var targetAttributes);
            if (targetExists && mode == ExistingFileMode.Skip)
            {
                continue;
            }

            if (targetExists && mode == ExistingFileMode.Update)
            {
                if (renameConflicts)
                {
                    target = FindAvailableName(target);
                    targetExists = false;
                }
                else if (File.GetLastWriteTimeUtc(source) <= File.GetLastWriteTimeUtc(target))
                {
                    continue;
                }
            }

            if (targetExists && targetAttributes.HasFlag(FileAttributes.Directory) &&
                !targetAttributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException($"解压目标与已有目录冲突：{target}");
            }

            var replacement = new Replacement(target,
                targetExists ? Path.Combine(_workspaceDirectory, $"backup-{_replacements.Count}") : null);
            _replacements.Add(replacement);
            if (replacement.BackupPath is not null)
            {
                MoveEntry(target, replacement.BackupPath);
                replacement.BackupMoved = true;
            }

            MoveEntry(source, target);
            replacement.OutputMoved = true;
        }
    }

    private void EnsureDirectory(string directory)
    {
        if (TryGetAttributes(directory, out var attributes))
        {
            if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException($"解压目标不是普通目录：{directory}");
            }
            return;
        }

        var parent = Path.GetDirectoryName(directory);
        if (parent is not null) EnsureDirectory(parent);
        Directory.CreateDirectory(directory);
        _createdDirectories.Add(directory);
    }

    private List<Exception> Rollback()
    {
        var errors = new List<Exception>();
        foreach (var replacement in _replacements.AsEnumerable().Reverse())
        {
            try
            {
                if (replacement.OutputMoved)
                {
                    DeleteEntry(replacement.TargetPath);
                }
                if (replacement.BackupMoved)
                {
                    MoveEntry(replacement.BackupPath!, replacement.TargetPath);
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        }

        foreach (var directory in _createdDirectories.AsEnumerable().Reverse())
        {
            try
            {
                Directory.Delete(directory, recursive: false);
            }
            catch (IOException)
            {
                // 只删除本次创建的空目录；外部新增内容必须保留。
            }
            catch (UnauthorizedAccessException ex)
            {
                _warn($"无法清理解压目录 {directory}：{ex.Message}");
            }
        }
        _trace?.Invoke($"解压提交回滚结束：{_outputDirectory}；恢复错误：{errors.Count}");
        return errors;
    }

    private static string FindAvailableName(string target)
    {
        var directory = Path.GetDirectoryName(target)!;
        var stem = Path.GetFileNameWithoutExtension(target);
        var extension = Path.GetExtension(target);
        for (var index = 1; ; index++)
        {
            var candidate = Path.Combine(directory, $"{stem}_{index}{extension}");
            if (!TryGetAttributes(candidate, out _)) return candidate;
        }
    }

    private static bool TryGetAttributes(string path, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        attributes = default;
        return false;
    }

    private static void MoveEntry(string source, string target)
    {
        if (File.GetAttributes(source).HasFlag(FileAttributes.Directory))
            Directory.Move(source, target);
        else
            File.Move(source, target);
    }

    private static void DeleteEntry(string path)
    {
        if (!TryGetAttributes(path, out var attributes)) return;
        if (attributes.HasFlag(FileAttributes.Directory))
            Directory.Delete(path, recursive: false);
        else
            File.Delete(path);
    }

    public void Dispose()
    {
        if (_preserveWorkspace) return;
        try
        {
            Directory.Delete(_workspaceDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _warn($"清理解压暂存目录失败：{_workspaceDirectory}：{ex.Message}");
        }
    }

    private sealed class Replacement(string targetPath, string? backupPath)
    {
        public string TargetPath { get; } = targetPath;
        public string? BackupPath { get; } = backupPath;
        public bool BackupMoved { get; set; }
        public bool OutputMoved { get; set; }
    }
}
