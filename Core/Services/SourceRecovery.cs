using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using BatchCompress.Avalonia.Core.Services.Pipeline;

namespace BatchCompress.Avalonia.Core.Services;

// 立即回滚与重启恢复共用同一条路径。只发布完整来源，不用残缺目录替换原路径。
internal static class SourceRecovery
{
    // 摘要从冻结时的清单生成，无需在正常执行路径再读一遍主数据。
    internal static string Digest(IEnumerable<CompressionSourceEntry> entries)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in entries.OrderBy(e => e.RelativePath, StringComparer.Ordinal))
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(entry));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static bool CanReturnOriginal(string path, CompressionWorkspaceRegistration.Registration record,
        Action<string> warn, CancellationToken token)
    {
        try { return Exists(path) && Digest(ReadTree(path, record.RecoveryPreserveFullData, token)) == record.RecoveryDigest; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            warn($"无法证明原件完整，改用冻结副本并保留现场：{path}。{ex.Message}");
            return false;
        }
    }

    internal static void Restore(CompressionWorkspaceRegistration.Registration record, Action<string> warn, CancellationToken token)
    {
        var source = record.OriginalSource!;
        var snapshot = record.RecoverySnapshot!;
        var full = record.RecoveryPreserveFullData;
        var isolated = Path.Combine(record.Workspace, Path.GetFileName(source));
        using var phase = new PhaseMeasurement("source.restore", source, warn);
        List<CompressionSourceEntry> verified;
        if (Exists(source))
        {
            verified = ReadTree(source, full, token);
            if (Digest(verified) != record.RecoveryDigest)
                throw new IOException("原路径已被其他内容占用，保留隔离区及冻结副本：" + source);
        }
        else if (CanReturnOriginal(isolated, record, warn, token))
        {
            // 进程可能刚隔离来源便退出，整棵内容尚在时直接归还，保留原文件身份。
            token.ThrowIfCancellationRequested();
            Move(isolated, source);
            warn("已归还完整的隔离来源：" + source);
            return;
        }
        else
        {
            if (!Exists(snapshot) || !VolumeAwarePathComparer.Instance.Equals(snapshot, FileSystemPathIdentity.ResolveBestEffort(snapshot)))
                throw new IOException("来源恢复副本缺失或指向其他位置：" + snapshot);
            // 独立登记同卷暂存区。复制被取消或磁盘写满时只清理临时结果，重试不受残片影响。
            using var stage = new CompressionUpdateWorkspace(source, warn);
            var candidate = stage.OutputPath;
            var staging = Path.GetDirectoryName(candidate)!;
            if (full && OperatingSystem.IsWindows()) CopyWindowsSnapshot(snapshot, staging, token);
            else CompressionSourceSnapshot.CopyAsync(snapshot, staging, token, full).GetAwaiter().GetResult();
            verified = ReadTree(candidate, full, token);
            if (Digest(verified) != record.RecoveryDigest)
                throw new IOException("冻结副本与原始清单不符，未发布恢复结果：" + staging);
            token.ThrowIfCancellationRequested();
            // 同卷无覆盖改名，即使复制时原路径被重新创建也不能挪走它。
            Move(candidate, source);
            warn("已从冻结副本核验并恢复完整来源：" + source);
        }

        if (Exists(isolated)) RemoveVerifiedRemainder(isolated, verified, full, token);
    }

    private static void CopyWindowsSnapshot(string snapshot, string staging, CancellationToken token)
    {
        // 扩展 WIM 冻结树已有内部权限流。按原样复制，再仅在暂存树解码并清除该流。
        WindowsFullMetadata.PreparePrivateExtractionDirectory(staging);
        var target = Path.Combine(staging, Path.GetFileName(snapshot));
        foreach (var path in CompressionSourceSnapshot.Enumerate(snapshot))
        {
            token.ThrowIfCancellationRequested();
            var attributes = CheckedAttributes(path);
            var copy = path == snapshot ? target : Path.Combine(target, Path.GetRelativePath(snapshot, path));
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                Directory.CreateDirectory(copy);
                CompressionSourceSnapshot.CopyDirectoryStreams(path, copy, token);
            }
            else File.Copy(path, copy, overwrite: false);
        }
        WindowsArchiveSecurityMetadata.Restore(staging, token);
    }

    private static List<CompressionSourceEntry> ReadTree(string root, bool full, CancellationToken token)
    {
        var entries = new List<CompressionSourceEntry>();
        foreach (var path in CompressionSourceSnapshot.Enumerate(root))
        {
            token.ThrowIfCancellationRequested();
            var directory = CheckedAttributes(path).HasFlag(FileAttributes.Directory);
            using var stream = directory ? null : File.OpenRead(path);
            entries.Add(ReadEntry(root, path, stream, full, token));
        }
        return entries;
    }

    private static CompressionSourceEntry ReadEntry(string root, string path, Stream? stream, bool full, CancellationToken token)
    {
        var metadata = FileSafetyMetadata.Read(path);
        var hash = stream is null ? "" : ExtractionContentProof.Hash(stream, token);
        var extra = full ? FullDataFingerprint.ReadAsync(path, token).GetAwaiter().GetResult() : null;
        metadata.Verify(path, full);
        return new(path == root ? "" : Path.GetRelativePath(root, path), stream is null, hash, metadata, extra);
    }

    private static void RemoveVerifiedRemainder(string root, List<CompressionSourceEntry> verified, bool full, CancellationToken token)
    {
        var expected = verified.ToDictionary(e => e.RelativePath, StringComparer.Ordinal);
        var locked = new List<ProtectedFile>();
        try
        {
            foreach (var path in CompressionSourceSnapshot.Enumerate(root))
            {
                token.ThrowIfCancellationRequested();
                var directory = CheckedAttributes(path).HasFlag(FileAttributes.Directory);
                var handle = ProtectedFile.Open(path, directory, true);
                try
                {
                    var entry = ReadEntry(root, path, handle.Stream, full, token);
                    // 移除子项会改变父目录的修改时间，其他属性、内容与扩展数据仍须一致。
                    if (expected.TryGetValue(entry.RelativePath, out var original) && directory)
                        original = original with { Metadata = original.Metadata with { LastWriteUtc = entry.Metadata.LastWriteUtc } };
                    if (entry != original) throw new IOException("隔离区含新增或变更内容，保留供检查：" + path);
                    locked.Add(handle);
                }
                catch { handle.Dispose(); throw; }
            }
            // 仅按已核验的句柄自底向上删除。后来插入的文件会阻止非空目录删除。
            foreach (var handle in locked.AsEnumerable().Reverse())
            {
                token.ThrowIfCancellationRequested();
                handle.Validate();
                handle.Delete();
                handle.Dispose();
            }
        }
        finally { foreach (var handle in locked) handle.Dispose(); }
    }

    private static FileAttributes CheckedAttributes(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("恢复不跟随链接：" + path);
        return attributes;
    }

    internal static bool Exists(string path)
    {
        try { CheckedAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void Move(string path, string target)
    {
        if (CheckedAttributes(path).HasFlag(FileAttributes.Directory)) Directory.Move(path, target);
        else File.Move(path, target);
    }
}
