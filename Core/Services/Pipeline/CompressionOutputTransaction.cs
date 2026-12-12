using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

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

    public void LockOutput()
    {
        _lease ??= AcquireLease(_journalPath);
        if (File.Exists(_journalPath))
            throw new IOException($"归档还有未恢复的覆盖事务：{_journalPath}");
    }

    public void Begin(IEnumerable<string>? originals = null)
    {
        LockOutput();
        if (originals is not null)
            _journal.OriginalNames = originals.Select(path => Path.GetFileName(path)).ToArray();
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

    private void Restore()
    {
        if (_journal.State == "writing")
        {
            // 在删除新残片前确认旧卷均可恢复；备份缺失时保留现状并阻止继续覆盖。
            foreach (var name in _journal.OriginalNames)
            {
                if (!File.Exists(Path.Combine(_directory, name) + OutputBackupRecovery.BackupSuffix))
                    throw new IOException($"覆盖事务缺少备份：{name}；请检查 {_journalPath}");
            }

            foreach (var output in ArchiveVolumeResolver.ResolveOutputFiles(_outputPath))
                File.Delete(output);
        }

        if (_journal.State is "writing" or "backing-up")
        {
            foreach (var name in _journal.OriginalNames)
            {
                var original = Path.Combine(_directory, name);
                var backup = original + OutputBackupRecovery.BackupSuffix;
                if (!File.Exists(backup)) continue; // 备份阶段中断，尚未移动的旧卷仍在原位。
                // 直到 rolled-back 状态持久化之前保留备份，恢复中再次中断也能安全重试。
                File.Copy(backup, original, overwrite: true);
                using var restored = new FileStream(original, FileMode.Open, FileAccess.Write, FileShare.Read);
                restored.Flush(flushToDisk: true);
            }

            SetState("rolled-back");
        }

        CleanupCompletedTransaction();
    }

    private void CleanupCompletedTransaction()
    {
        try
        {
            foreach (var name in _journal.OriginalNames)
                File.Delete(Path.Combine(_directory, name) + OutputBackupRecovery.BackupSuffix);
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

    internal static bool Recover(string journalPath, ISet<string> ownedBackups, ProtectedCompressionSources? protection = null)
    {
        var directory = Path.GetDirectoryName(journalPath)!;
        using var transaction = new CompressionOutputTransaction(
            journalPath[..^JournalSuffix.Length], []);
        try
        {
            transaction._lease = AcquireLease(journalPath);
        }
        catch (IOException)
        {
            // 其它仍存活的批次拥有租约，不能恢复其在途文件。
            return false;
        }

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
            transaction.Restore();
        return true;
    }

    private static Journal ReadJournal(string path)
    {
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(path))
            ?? throw new IOException($"覆盖事务记录为空：{path}");
        static bool IsFileName(string? value) => !string.IsNullOrWhiteSpace(value) &&
            value is not "." and not ".." && !Path.IsPathRooted(value) &&
            value.IndexOfAny(new[] { '/', '\\', ':' }) < 0;

        if (journal.Version != 1 || !IsFileName(journal.OutputName) ||
            journal.OriginalNames is null || journal.OriginalNames.Length == 0 ||
            journal.OriginalNames.Any(name => !IsFileName(name)) ||
            journal.State is not ("backing-up" or "writing" or "committed" or "rolled-back") ||
            !string.Equals(Path.GetFileName(path), journal.OutputName + JournalSuffix, StringComparison.Ordinal))
        {
            throw new IOException($"覆盖事务记录无效，保留备份等待检查：{path}");
        }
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
        public string State { get; set; } = "backing-up";
    }
}
