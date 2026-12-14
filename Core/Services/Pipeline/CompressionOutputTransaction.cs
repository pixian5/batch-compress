using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

/// <summary>
/// GPT-6, 2026-12-12：覆盖归档组先持久化事务记录，成功校验后写入提交状态，再清理备份。
/// 未提交的记录按整组回退；恢复可重复执行，不以文件时间戳判断成功。
/// </summary>
internal sealed class CompressionOutputTransaction : IDisposable
{
    internal const string JournalSuffix = ".batchcompress-transaction.json";
    private readonly string _outputPath;
    private readonly string _journalPath;
    private readonly string _directory;
    private readonly Action<string>? _warn;
    private readonly Action<string>? _trace;
    private FileStream? _lease;
    private bool _journalWritten;
    private Journal _journal;

    public CompressionOutputTransaction(string outputPath, IEnumerable<string> originals, Action<string>? warn = null, Action<string>? trace = null)
    {
        _outputPath = Path.GetFullPath(outputPath);
        _journalPath = _outputPath + JournalSuffix;
        _directory = Path.GetDirectoryName(_outputPath)!;
        _warn = warn;
        _trace = trace;
        _journal = new Journal
        {
            OutputName = Path.GetFileName(_outputPath),
            OriginalNames = originals.Select(path => Path.GetFileName(path)).ToArray()
        };
    }

    public void LockOutput(bool recoverPending = false, ProtectedCompressionSources? protection = null)
    {
        _lease ??= AcquireLease(_journalPath);
        if (recoverPending && File.Exists(_journalPath))
        {
            protection?.EnsureUnprotected(_journalPath);
            _journal = ReadJournal(_journalPath);
            protection?.EnsureOutputSafe(_outputPath);
            foreach (var name in _journal.OriginalNames)
            {
                protection?.EnsureUnprotected(Path.Combine(_directory, name));
                protection?.EnsureUnprotected(Path.Combine(_directory, name) + OutputBackupRecovery.BackupSuffix);
            }
            _journalWritten = true;
            if (_journal.State == "committed") CleanupCompletedTransaction();
            else Restore();
            _journalWritten = false;
            _journal = new Journal { OutputName = Path.GetFileName(_outputPath) };
        }
        if (File.Exists(_journalPath))
            throw new IOException($"归档还有未恢复的覆盖事务：{_journalPath}");
    }

    public void Begin(IEnumerable<string>? originals = null, IEnumerable<string>? outputs = null, string? stagingDirectory = null)
    {
        LockOutput();
        if (originals is not null)
            _journal.OriginalNames = originals.Select(path => Path.GetFileName(path)).ToArray();
        _journal.OutputNames = outputs?.Select(path => Path.GetFileName(path)).ToArray();
        _journal.StagingDirectory = stagingDirectory;
        foreach (var name in _journal.OriginalNames)
        {
            if (File.Exists(Path.Combine(_directory, name) + OutputBackupRecovery.BackupSuffix))
                throw new IOException($"存在尚未恢复的归档备份：{name}");
        }
        Save(createNew: true);
        _journalWritten = true;
        foreach (var name in _journal.OriginalNames)
        {
            var original = Path.Combine(_directory, name);
            File.Move(original, original + OutputBackupRecovery.BackupSuffix);
        }

        SetState("writing");
        _trace?.Invoke($"覆盖事务开始写入：{_outputPath}；已备份卷数：{_journal.OriginalNames.Length}；记录：{_journalPath}");
    }

    public bool HasJournal => _journalWritten;

    public void Commit()
    {
        SetState("committed");
        _trace?.Invoke($"覆盖事务已提交：{_outputPath}");
        CleanupCompletedTransaction();
    }

    public void Rollback()
    {
        if (!_journalWritten || _journal.State == "committed") return;
        _trace?.Invoke($"覆盖事务开始恢复：{_outputPath}；状态：{_journal.State}");
        Restore();
    }

    private void Restore(CancellationToken token = default)
    {
        using var phase = new PhaseMeasurement("recovery.restore", _outputPath, message => _trace?.Invoke(message));
        token.ThrowIfCancellationRequested();
        if (_journal.State == "writing")
        {
            // 在删除新残片前确认旧卷均可恢复；备份缺失时保留现状并阻止继续覆盖。
            foreach (var name in _journal.OriginalNames)
            {
                if (!File.Exists(Path.Combine(_directory, name) + OutputBackupRecovery.BackupSuffix))
                    throw new IOException($"覆盖事务缺少备份：{name}；请检查 {_journalPath}");
            }

            var newOutputs = _journal.OutputNames is null
                ? ArchiveVolumeResolver.ResolveOutputFiles(_outputPath)
                : _journal.OutputNames.Select(name => Path.Combine(_directory, name));
            foreach (var output in newOutputs)
            {
                token.ThrowIfCancellationRequested();
                // 私有源仍在说明发布移动尚未发生，不能删除此时由别的进程创建的目标。
                if (_journal.StagingDirectory is not null &&
                    File.Exists(Path.Combine(_journal.StagingDirectory, Path.GetFileName(output)))) continue;
                if (Directory.Exists(output)) continue;
                File.Delete(output);
            }
            // 新结果清理完成后先持久化阶段，重启不能再把已恢复的旧文件当作新结果删除。
            SetState("restoring");
        }

        if (_journal.State is "restoring" or "backing-up")
        {
            if (_journal.RestoreId is null) { _journal.RestoreId = Guid.NewGuid().ToString("N"); Save(); }
            foreach (var name in _journal.OriginalNames)
            {
                token.ThrowIfCancellationRequested();
                var original = Path.Combine(_directory, name);
                var backup = original + OutputBackupRecovery.BackupSuffix;
                if (!File.Exists(backup))
                {
                    if (_journal.State == "restoring") throw new IOException($"恢复阶段缺少旧包备份：{backup}");
                    continue; // 备份阶段中断，尚未移动的旧卷仍在原位。
                }
                // 发布前同名路径可能被另一进程抢占。只允许重试已经恢复的相同字节，
                // 不能为恢复旧包覆盖另一个进程刚写入的文件；备份与工作区留待检查。
                if (_journal.StagingDirectory is not null && (File.Exists(original) || Directory.Exists(original)))
                {
                    if (SameContent(original, backup, token)) continue;
                    throw new IOException($"归档恢复目标被其他内容占用，已保留目标、备份与工作区：{original}");
                }
                // 直到 rolled-back 状态持久化之前保留备份，恢复中再次中断也能安全重试。
                var temporary = original + ".batchcompress-restore-" + _journal.RestoreId;
                if (File.Exists(temporary)) File.Delete(temporary);
                _trace?.Invoke($"恢复副本开始复制：{temporary}");
                using (var source = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var restored = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[81920];
                    int count;
                    while ((count = source.Read(buffer)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        restored.Write(buffer, 0, count);
                        _trace?.Invoke($"恢复副本复制进度：{temporary}；字节：{restored.Position}");
                    }
                    restored.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                _trace?.Invoke($"恢复副本已落盘：{temporary}");
                // 私有目录事务必须拒绝外部占用；旧版无目录的记录按既有逻辑覆盖已知残片。
                File.Move(temporary, original, overwrite: _journal.StagingDirectory is null);
                _trace?.Invoke($"恢复副本已发布：{original}");
            }

            SetState("rolled-back");
        }

        CleanupCompletedTransaction();
    }

    private static bool SameContent(string left, string right, CancellationToken token)
    {
        if (!File.Exists(left)) return false;
        using var first = new FileStream(left, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var second = new FileStream(right, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (first.Length != second.Length) return false;
        var firstBuffer = new byte[81920];
        var secondBuffer = new byte[81920];
        while (first.Position < first.Length)
        {
            token.ThrowIfCancellationRequested();
            var size = (int)Math.Min(firstBuffer.Length, first.Length - first.Position);
            first.ReadExactly(firstBuffer.AsSpan(0, size));
            second.ReadExactly(secondBuffer.AsSpan(0, size));
            if (!firstBuffer.AsSpan(0, size).SequenceEqual(secondBuffer.AsSpan(0, size))) return false;
        }
        return true;
    }

    private void CleanupCompletedTransaction()
    {
        try
        {
            foreach (var name in _journal.OriginalNames)
            {
                File.Delete(Path.Combine(_directory, name) + OutputBackupRecovery.BackupSuffix);
                if (_journal.RestoreId is not null)
                    File.Delete(Path.Combine(_directory, name) + ".batchcompress-restore-" + _journal.RestoreId);
            }
            File.Delete(_journalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 已提交/已恢复状态仍在磁盘，下一次仅重试清理，不能回退已经成功的新归档。
            _warn?.Invoke($"覆盖事务清理待重试：{_journalPath}：{ex.Message}");
        }
    }

    private void Save(bool createNew = false)
    {
        var temporary = _journalPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, _journal);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _journalPath, overwrite: !createNew);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private void SetState(string state)
    {
        var previous = _journal.State;
        _journal.State = state;
        try { Save(); }
        catch
        {
            _journal.State = previous;
            throw;
        }
    }

    internal static bool Recover(string journalPath, ISet<string> ownedBackups, ProtectedCompressionSources? protection = null,
        CancellationToken token = default, Action? validateSelection = null, Action<string>? trace = null)
    {
        var directory = Path.GetDirectoryName(journalPath)!;
        using var transaction = new CompressionOutputTransaction(
            journalPath[..^JournalSuffix.Length], [], trace: trace);
        try
        {
            transaction._lease = AcquireLease(journalPath);
        }
        catch (IOException)
        {
            // 其它仍存活的批次拥有租约，不能恢复其在途文件。
            return false;
        }

        token.ThrowIfCancellationRequested();
        validateSelection?.Invoke();
        if (!File.Exists(journalPath)) return true;
        transaction._journal = ReadJournal(journalPath);
        protection?.EnsureUnprotected(journalPath);
        protection?.EnsureOutputSafe(transaction._outputPath);
        foreach (var name in transaction._journal.OriginalNames)
        {
            protection?.EnsureUnprotected(Path.Combine(directory, name));
            protection?.EnsureUnprotected(Path.Combine(directory, name) + OutputBackupRecovery.BackupSuffix);
        }
        foreach (var name in transaction._journal.OriginalNames)
            ownedBackups.Add(Path.Combine(directory, name) + OutputBackupRecovery.BackupSuffix);
        transaction._journalWritten = true;
        if (transaction._journal.State == "committed")
            transaction.CleanupCompletedTransaction();
        else
            transaction.Restore(token);
        return true;
    }

    internal static string Inspect(string path) => ReadJournal(path).State;

    private static Journal ReadJournal(string path)
    {
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(path))
            ?? throw new IOException($"覆盖事务记录为空：{path}");
        static bool IsFileName(string? value) => !string.IsNullOrWhiteSpace(value) &&
            value is not "." and not ".." && !Path.IsPathRooted(value) &&
            value.IndexOfAny(new[] { '/', '\\', ':' }) < 0;

        if (journal.Version != 1 || !IsFileName(journal.OutputName) ||
            journal.OriginalNames is null ||
            journal.OriginalNames.Any(name => !IsFileName(name)) ||
            journal.OriginalNames.Length == 0 && journal.OutputNames is not { Length: > 0 } ||
            journal.OutputNames is not null && journal.OutputNames.Any(name => !IsFileName(name)) ||
            journal.State is not ("backing-up" or "writing" or "restoring" or "committed" or "rolled-back") ||
            journal.RestoreId is not null && !Guid.TryParseExact(journal.RestoreId, "N", out _) ||
            !string.Equals(Path.GetFileName(path), journal.OutputName + JournalSuffix, StringComparison.Ordinal))
        {
            throw new IOException($"覆盖事务记录无效，保留备份等待检查：{path}");
        }
        if (journal.StagingDirectory is not null && (!Path.IsPathFullyQualified(journal.StagingDirectory) ||
            !FileSystemPathIdentity.GetComparer(path).Equals(Path.GetDirectoryName(journal.StagingDirectory), Path.GetDirectoryName(path)) ||
            !Path.GetFileName(journal.StagingDirectory).StartsWith(".batchcompress-update-", StringComparison.Ordinal)))
            throw new IOException($"覆盖事务私有目录无效，保留备份等待检查：{path}");
        if (journal.OriginalNames.Concat(journal.OutputNames ?? []).Any(name =>
                !ArchiveVolumeResolver.IsOutputMember(Path.Combine(Path.GetDirectoryName(path)!, journal.OutputName),
                    Path.Combine(Path.GetDirectoryName(path)!, name))))
            throw new IOException($"覆盖事务记录包含其他归档组，已保留记录与备份：{path}");
        return journal;
    }

    private static FileStream AcquireLease(string journalPath) =>
        new(journalPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    public void Dispose()
    {
        if (_lease is null) return;
        _lease.Dispose();
        _lease = null;
        // 租约文件保留以避免 Unix 上释放后 unlink 恰好删除下一位持有者的锁文件。
    }

    private sealed class Journal
    {
        public Journal() { }
        public int Version { get; set; } = 1;
        public string OutputName { get; set; } = string.Empty;
        public string[] OriginalNames { get; set; } = [];
        public string[]? OutputNames { get; set; }
        public string? StagingDirectory { get; set; }
        public string? RestoreId { get; set; }
        public string State { get; set; } = "backing-up";
    }
}
