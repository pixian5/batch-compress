using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    private readonly string _registryDirectory;
    private readonly ProtectedArchiveInputs? _protectedInputs;
    private readonly ProtectedCompressionSources? _protectedCompressionSources;
    private readonly bool _preserveFullData;
    private readonly List<Replacement> _replacements = new();
    private readonly List<string> _createdDirectories = new();
    private bool _preserveWorkspace;
    private ExtractionRecoveryJournal? _journal;
    private readonly Dictionary<string, string> _publishedNames = new(StringComparer.Ordinal);

    public string StagingDirectory { get; }
    internal string ResolvePublishedPath(string relative) => _publishedNames.TryGetValue(relative, out var target)
        ? target : Path.Combine(_outputDirectory, relative);

    public ExtractionOutputTransaction(string outputDirectory, Action<string> warn, Action<string>? trace = null,
        string? registryDirectory = null, ProtectedArchiveInputs? protectedInputs = null,
        ProtectedCompressionSources? protectedCompressionSources = null, bool preserveFullData = false)
    {
        _outputDirectory = Path.TrimEndingDirectorySeparator(FileSystemPathIdentity.ResolveBestEffort(outputDirectory));
        _warn = warn;
        _trace = trace;
        _registryDirectory = registryDirectory ?? ExtractionRecoveryJournal.DefaultRegistryDirectory();
        _protectedInputs = protectedInputs;
        _protectedCompressionSources = protectedCompressionSources;
        _preserveFullData = preserveFullData;
        // 暂存目录放在目标卷的最近既有父目录，既不提前创建最终输出，也避免跨卷移动。
        var parent = _outputDirectory;
        while (!Directory.Exists(parent))
        {
            parent = Path.GetDirectoryName(parent)
                ?? throw new DirectoryNotFoundException(outputDirectory);
        }

        _workspaceDirectory = Path.Combine(parent, ExtractionRecoveryJournal.WorkspacePrefix + Guid.NewGuid().ToString("N"));
        if (!OperatingSystem.IsWindows())
            Directory.CreateDirectory(_workspaceDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        StagingDirectory = Path.Combine(_workspaceDirectory, "files");
        Directory.CreateDirectory(StagingDirectory);
        if (preserveFullData && OperatingSystem.IsWindows())
            WindowsFullMetadata.PreparePrivateExtractionDirectory(StagingDirectory);
        _trace?.Invoke($"已创建解压暂存目录：{StagingDirectory}；最终输出：{_outputDirectory}");
    }

    public Task CommitAsync(
        ExistingFileMode mode,
        bool renameConflicts,
        CancellationToken cancellationToken) =>
        Task.Run(() => CommitOnWorkerAsync(mode, renameConflicts, cancellationToken), cancellationToken);

    internal Task RecoverOnlyAsync(CancellationToken cancellationToken, string? selectedReference = null, Action? validateSelection = null) =>
        Task.Run(() => CommitOnWorkerAsync(ExistingFileMode.Overwrite, false, cancellationToken, recoverOnly: true,
            selectedReference, validateSelection), cancellationToken);

    private async Task CommitOnWorkerAsync(ExistingFileMode mode, bool renameConflicts, CancellationToken cancellationToken,
        bool recoverOnly = false, string? selectedReference = null, Action? validateSelection = null)
    {
        var elapsed = Stopwatch.StartNew();
        await CommitGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var lease = ExtractionRecoveryJournal.Lock(cancellationToken);
            _trace?.Invoke($"解压提交锁已获得：{_outputDirectory}；等待毫秒：{elapsed.ElapsedMilliseconds}");
            try
            {
                validateSelection?.Invoke(); // 持有跨进程提交锁后，才接受用户选择的记录版本。
                RecoverPending(cancellationToken, selectedReference);
                if (recoverOnly) return;
                _protectedInputs?.Validate(StagingDirectory, _outputDirectory, cancellationToken);
                CommitWithJournal(mode, renameConflicts, cancellationToken);
            }
            finally
            {
                lease.ReleaseMutex();
                _trace?.Invoke($"解压提交工作线程结束：{_outputDirectory}；总毫秒：{elapsed.ElapsedMilliseconds}");
            }
        }
        finally
        {
            CommitGate.Release();
        }
    }

    private void CommitWithJournal(ExistingFileMode mode, bool renameConflicts, CancellationToken cancellationToken)
    {
        var journal = new ExtractionRecoveryJournal(_workspaceDirectory, _outputDirectory);
        _journal = journal;
        string? registration = null;
        // 带记录的目录仅在持有提交锁时清理。失败时留给下次恢复。
        _preserveWorkspace = true;
        var finished = false;
        try
        {
            // GPT-6：在跨进程提交锁内复查全新目标，防止两个完整数据任务合并覆盖。
            ExtractionContentProof? fullProof = null;
            if (_preserveFullData)
            {
                FullDataPolicy.EnsureNewTargets(StagingDirectory, _outputDirectory);
                fullProof = ExtractionContentProof.CaptureAsync(StagingDirectory, cancellationToken, true).GetAwaiter().GetResult();
            }
            registration = ExtractionRecoveryJournal.Register(_registryDirectory, _workspaceDirectory, _outputDirectory);
            _trace?.Invoke($"开始提交解压输出：{_outputDirectory}；已有文件策略：{mode}；冲突重命名：{renameConflicts}");
            cancellationToken.ThrowIfCancellationRequested();
            EnsureDirectory(_outputDirectory);
            MergeDirectory(StagingDirectory, _outputDirectory, mode, renameConflicts, cancellationToken);
            // 发布后的数据、流及权限须与暂存证明一致；不一致仍可回滚本事务。
            if (fullProof is not null)
            {
                var handles = new List<ProtectedFile>();
                try { fullProof.Protect(_outputDirectory, ResolvePublishedPath, handles, cancellationToken); }
                finally { foreach (var handle in handles) handle.Dispose(); }
            }
            cancellationToken.ThrowIfCancellationRequested();
            journal.MarkCommitted();
            finished = true;
        }
        catch (Exception commitError)
        {
            _warn($"解压提交失败，开始回滚：{_outputDirectory}；原因：{commitError.Message}");
            var rollbackErrors = Rollback();
            if (rollbackErrors.Count > 0)
            {
                // 恢复失败时保留备份；Dispose 绝不能再把唯一旧副本一起清掉。
                throw new IOException(
                    $"提交解压结果失败，部分备份保留在 {_workspaceDirectory}",
                    new AggregateException(new[] { commitError }.Concat(rollbackErrors)));
            }

            finished = true;
            throw;
        }
        finally
        {
            foreach (var replacement in _replacements) replacement.ReadOnlyDirectory?.Dispose();
            _journal = null;
            journal.Dispose();
            if (finished || registration is null) CleanupWorkspace(_workspaceDirectory, _warn, registration);
        }
        _trace?.Invoke($"解压输出提交成功：{_outputDirectory}，文件变更：{_replacements.Count}，新增目录：{_createdDirectories.Count}");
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
                var directoryExists = TryGetAttributes(target, out var existing);
                if (!directoryExists)
                {
                    // 新目录整棵原子移动，保留权限、隐藏属性、扩展属性和目录时间。
                    PublishEntry(source, target, targetExists: false);
                    continue;
                }
                if (!existing.HasFlag(FileAttributes.Directory) && mode == ExistingFileMode.Skip)
                {
                    continue;
                }

                EnsureDirectory(target);
                MergeDirectory(source, target, mode, renameConflicts, cancellationToken);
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

            _protectedInputs?.EnsureUnprotected(target);
            PublishEntry(source, target, targetExists);
        }
    }

    private void PublishEntry(string source, string target, bool targetExists)
    {
        _publishedNames[Path.GetRelativePath(StagingDirectory, source)] = target;
        _protectedCompressionSources?.EnsureUnprotected(target,
            includeDescendants: File.GetAttributes(source).HasFlag(FileAttributes.Directory));
        _protectedInputs?.EnsureUnprotected(target,
            includeDescendants: File.GetAttributes(source).HasFlag(FileAttributes.Directory));
        var replacement = new Replacement(source, target,
            targetExists ? Path.Combine(_workspaceDirectory, $"backup-{_replacements.Count}") : null);
        _replacements.Add(replacement);
        if (_preserveFullData && OperatingSystem.IsLinux() && !targetExists && Directory.Exists(source) &&
            !File.GetUnixFileMode(source).HasFlag(UnixFileMode.UserWrite))
            replacement.ReadOnlyDirectory = new LinuxProtectedFile(source, directory: true, delete: false);
        _journal!.Append(new ExtractionRecoveryJournal.Entry("move", target, source, replacement.BackupPath,
            replacement.ReadOnlyDirectory?.StagedIdentity));
        if (replacement.BackupPath is not null)
        {
            MoveEntry(target, replacement.BackupPath);
            replacement.BackupMoved = true;
        }

        void Publish()
        {
            MoveEntry(source, target);
            replacement.OutputMoved = true;
        }
        if (replacement.ReadOnlyDirectory is { } directory)
        {
            // 留下原目录句柄直到事务结束，取消回滚时只对同一个目录短暂恢复写入权。
            directory.WithWritableStagedDirectory(source, _ => Publish());
            _trace?.Invoke("只读暂存目录已移动并还原权限：" + target);
        }
        else Publish();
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
        _journal!.Append(new ExtractionRecoveryJournal.Entry("mkdir", directory));
        Directory.CreateDirectory(directory);
        _createdDirectories.Add(directory);
    }

    private void RecoverPending(CancellationToken cancellationToken, string? selectedReference = null)
    {
        // 手动恢复仅解析用户确认的记录，不能顺便隔离或恢复其他登记。
        var candidates = selectedReference is null
            ? ExtractionRecoveryJournal.Find(_registryDirectory, _outputDirectory, _warn)
            : [ExtractionRecoveryJournal.ReadPending(selectedReference)];
        foreach (var pending in candidates)
        {
            if (selectedReference is not null && pending.Reference != selectedReference) continue;
            cancellationToken.ThrowIfCancellationRequested();
            ValidatePending(pending);
            if (!pending.Committed)
            {
                foreach (var entry in pending.Entries)
                    if (entry.Target is not null)
                    {
                        _protectedInputs?.EnsureUnprotected(entry.Target, includeDescendants: true);
                        _protectedCompressionSources?.EnsureUnprotected(entry.Target, includeDescendants: true);
                    }
                _warn($"发现未完成的解压提交，正在恢复：{pending.Workspace}");
                foreach (var entry in pending.Entries.Reverse())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Kind == "move")
                        ReverseMove(entry.Source!, entry.Target!, entry.Backup, entry.ReadOnlyDirectory);
                    else
                        RemoveEmptyDirectory(entry.Target!);
                }
            }
            CleanupWorkspace(pending.Workspace, _warn, pending.Reference, requireRetirement: true);
            _trace?.Invoke($"解压提交恢复完成：{pending.Workspace}");
        }
    }

    internal static void ValidatePending(ExtractionRecoveryJournal.Pending pending)
    {
        var staging = Path.Combine(pending.Workspace, "files");
        var parent = Path.GetDirectoryName(pending.Workspace)!;
        foreach (var entry in pending.Entries)
        {
            var target = entry.Target;
            if (entry.ReadOnlyDirectory is { } identity && (!OperatingSystem.IsLinux() || entry.Kind != "move" ||
                entry.Backup is not null || (identity.Mode & 0xf000) != 0x4000 || (identity.Mode & (int)UnixFileMode.UserWrite) != 0))
                throw new IOException("只读目录恢复记录无效，保留暂存目录：" + pending.Workspace);
            if (entry.Kind == "mkdir" && IsRecoveryPath(target, parent) &&
                (FileSystemPathIdentity.IsSameOrDescendant(target!, pending.Output, parent) ||
                 FileSystemPathIdentity.IsSameOrDescendant(pending.Output, target!, parent)))
                continue;

            if (entry.Kind == "move" && IsRecoveryPath(target, pending.Output) &&
                IsRecoveryPath(entry.Source, staging) &&
                (entry.Backup is null || IsRecoveryPath(entry.Backup, pending.Workspace) &&
                 Path.GetDirectoryName(entry.Backup) == pending.Workspace &&
                 Path.GetFileName(entry.Backup).StartsWith("backup-", StringComparison.Ordinal)) &&
                !FileSystemPathIdentity.IsSameOrDescendant(target!, pending.Workspace, parent))
                continue;

            throw new IOException($"解压恢复记录包含无效路径，已保留暂存目录：{pending.Workspace}");
        }
    }

    private static bool IsRecoveryPath(string? path, string root)
    {
        if (path is null || !Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path ||
            !FileSystemPathIdentity.IsStrictDescendant(path, root, root))
            return false;

        // 文件本身可以是链接，但恢复不能经由链接目录操作目标卷以外的位置。
        var parent = Path.GetDirectoryName(path)!;
        return FileSystemPathIdentity.GetComparer(root).Equals(
            FileSystemPathIdentity.ResolveBestEffort(parent), parent);
    }

    private static void ReverseMove(string source, string target, string? backup,
        LinuxProtectedFile.DirectoryIdentity? readOnlyDirectory)
    {
        var sourceExists = TryGetAttributes(source, out _);
        if (readOnlyDirectory is not null)
        {
            // 进程退出后原句柄已丢失。先确认仍是已登记的目录，再将其移回私有暂存区。
            if (sourceExists || !TryGetAttributes(target, out _)) return;
            using var directory = new LinuxProtectedFile(target, directory: true, delete: false);
            var current = directory.StagedIdentity;
            var writable = readOnlyDirectory with { Mode = (ushort)(readOnlyDirectory.Mode | (int)UnixFileMode.UserWrite) };
            if (current != readOnlyDirectory && current != writable)
                throw new IOException("只读目录已被替换或修改，保留恢复登记：" + target);
            directory.WithWritableStagedDirectory(target, _ => Directory.Move(target, source));
            return;
        }
        if (backup is null)
        {
            if (!sourceExists && TryGetAttributes(target, out _)) MoveEntry(target, source);
            return;
        }

        if (!TryGetAttributes(backup, out _))
        {
            if (sourceExists && TryGetAttributes(target, out _)) return;
            throw new IOException($"无法确认旧文件的位置：{target}，请检查备份：{backup}");
        }

        if (!sourceExists && TryGetAttributes(target, out _)) MoveEntry(target, source);
        // 源仍在暂存区而目标被占用时，不覆盖目标或旧备份。
        MoveEntry(backup, target);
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
                    void Undo() => MoveEntry(replacement.TargetPath, replacement.SourcePath);
                    if (replacement.ReadOnlyDirectory is { } directory)
                        directory.WithWritableStagedDirectory(replacement.TargetPath, _ => Undo());
                    else Undo();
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
                RemoveEmptyDirectory(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(ex);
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

    private static void RemoveEmptyDirectory(string path)
    {
        if (!TryGetAttributes(path, out var attributes)) return;
        if (attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint) &&
            !Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path, recursive: false);
    }

    public void Dispose()
    {
        if (_preserveWorkspace) return;
        CleanupWorkspace(_workspaceDirectory, _warn);
    }

    private static void CleanupWorkspace(string workspace, Action<string> warn, string? reference = null,
        bool requireRetirement = false)
    {
        var retired = workspace + ".cleanup";
        try
        {
            // 先将已完成的目录移出恢复扫描，防止删除途中退出后再次回放。
            if (Directory.Exists(workspace)) Directory.Move(workspace, retired);
            if (reference is not null) File.Delete(reference + ".scope");
            if (reference is not null) File.Delete(reference);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (requireRetirement) throw;
            warn($"清理解压暂存目录失败：{workspace}：{ex.Message}");
            return;
        }
        try
        {
            // 解压失败或目标冲突时，私有暂存树可能仍含只读目录。清理不能跟随链接。
            if (OperatingSystem.IsLinux()) CompressionSourceSnapshot.DeleteTree(retired);
            else if (Directory.Exists(retired)) Directory.Delete(retired, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn($"清理已结束的解压暂存目录失败：{retired}：{ex.Message}");
        }
    }

    private sealed class Replacement(string sourcePath, string targetPath, string? backupPath)
    {
        public string SourcePath { get; } = sourcePath;
        public string TargetPath { get; } = targetPath;
        public string? BackupPath { get; } = backupPath;
        public bool BackupMoved { get; set; }
        public LinuxProtectedFile? ReadOnlyDirectory { get; set; }
        public bool OutputMoved { get; set; }
    }
}
