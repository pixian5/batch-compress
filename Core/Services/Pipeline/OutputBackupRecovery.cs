using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

/// <summary>
/// 覆盖写入的备份恢复：进程被强杀时可能留下 *.batchcompress-backup，
/// 下一次进入同一输出目录时先把它们恢复/清理，避免旧归档以备份名“消失”。
/// </summary>
internal static class OutputBackupRecovery
{
    internal const string BackupSuffix = ".batchcompress-backup";

    internal static void RecoverDirectory(string directory, ProtectedCompressionSources? protection = null)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        // GPT-6, 2026-12-12：先记录已有备份。新事务先写记录再生成备份，不会被本轮当作旧版备份恢复。
        var existingBackups = Directory.GetFiles(directory, "*" + BackupSuffix, SearchOption.TopDirectoryOnly);
        var ownedBackups = new HashSet<string>(FileSystemPathIdentity.GetComparer(directory));
        var hasActiveTransaction = false;
        foreach (var journalPath in Directory.EnumerateFiles(directory,
                     "*" + CompressionOutputTransaction.JournalSuffix, SearchOption.TopDirectoryOnly).ToArray())
        {
            hasActiveTransaction |= !CompressionOutputTransaction.Recover(journalPath, ownedBackups, protection);
        }

        // 存活事务的记录可能正在更新，不读取它猜测所有权；本轮暂缓旧版散落备份恢复。
        if (hasActiveTransaction) return;
        foreach (var backupPath in existingBackups)
        {
            if (ownedBackups.Contains(backupPath)) continue;
            var originalPath = backupPath[..^BackupSuffix.Length];
            protection?.EnsureUnprotected(backupPath);
            protection?.EnsureUnprotected(originalPath);
            TryRecoverPair(originalPath, backupPath);
        }
    }

    /// <summary>
    /// GPT-6, 2026-12-12：旧版无事务记录的备份无法证明是否成功，保留新文件再恢复旧副本。
    /// 新版由整组事务的 committed 状态决定清理，绝不依赖修改时间。
    /// </summary>
    internal static void TryRecoverPair(string originalPath, string backupPath)
    {
        if (!File.Exists(backupPath))
        {
            return;
        }

        if (File.Exists(originalPath))
        {
            File.Move(originalPath, originalPath + $".batchcompress-interrupted-{Guid.NewGuid():N}");
        }
        // 恢复失败向上报告，阻止后续覆盖破坏仍保留的副本。
        File.Move(backupPath, originalPath);
    }
}
