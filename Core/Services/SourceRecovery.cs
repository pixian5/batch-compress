using System;
using System.Collections.Generic;
using System.ComponentModel;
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
        Action<string> warn, CancellationToken token) =>
        TryReadOriginal(path, record.RecoveryPreserveFullData, warn, token) is { } entries && Digest(entries) == record.RecoveryDigest;

    private static List<CompressionSourceEntry>? TryReadOriginal(string path, bool full, Action<string> warn, CancellationToken token)
    {
        try { return Exists(path) ? ReadTree(path, full, token) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            warn($"无法证明原件完整，改用冻结副本并保留现场：{path}。{ex.Message}");
            return null;
        }
    }

    internal static void Restore(CompressionWorkspaceRegistration.Registration record, Action<string> warn, CancellationToken token)
    {
        using var phase = new PhaseMeasurement("source.restore", record.OriginalSource!, warn);
        try { RestoreCore(record, warn, token); }
        catch (IOException ex) when (IsDiskFull(ex))
        {
            throw new IOException($"来源恢复磁盘空间不足，已保留隔离区及冻结副本，请释放空间后重试。隔离位置：{record.Workspace}。{ex.Message}", ex);
        }
    }

    private static bool IsDiskFull(IOException error)
    {
        // 托管文件写入返回系统错误码，扩展数据复制的原生错误保留在内部异常中。
        if (!OperatingSystem.IsWindows()) return error.HResult == 28;
        var code = error.InnerException is Win32Exception native ? native.NativeErrorCode : error.HResult & 0xffff;
        return code is 39 or 112;
    }

    private static void RestoreCore(CompressionWorkspaceRegistration.Registration record, Action<string> warn, CancellationToken token)
    {
        var source = record.OriginalSource!;
        var snapshot = record.RecoverySnapshot!;
        var full = record.RecoveryPreserveFullData;
        var isolated = Path.Combine(record.Workspace, Path.GetFileName(source));
        token.ThrowIfCancellationRequested();
        List<CompressionSourceEntry> verified;
        if (Exists(source))
        {
            verified = ReadTree(source, full, token);
            if (Digest(verified) != record.RecoveryDigest)
                throw new IOException("原路径已被其他内容占用，保留隔离区及冻结副本：" + source);
        }
        else
        {
            var remaining = TryReadOriginal(isolated, full, warn, token);
            if (remaining is not null && Digest(remaining) == record.RecoveryDigest)
            {
                // 进程可能刚隔离来源便退出，整棵内容尚在时直接归还，保留原文件身份。
                token.ThrowIfCancellationRequested();
                Move(isolated, source);
                warn("已归还完整的隔离来源：" + source);
                return;
            }
            if (!Exists(snapshot) || !VolumeAwarePathComparer.Instance.Equals(snapshot, FileSystemPathIdentity.ResolveBestEffort(snapshot)))
                throw new IOException("来源恢复副本缺失或指向其他位置：" + snapshot);

            // 暂存与原件并列放在本条隔离目录里。进程退出后，按隔离路径找到并回收未完成的复制。
            using var stage = new CompressionUpdateWorkspace(isolated, warn);
            if (full && OperatingSystem.IsWindows()) WindowsFullMetadata.PreparePrivateExtractionDirectory(stage.TemporaryDirectory);
            var incremental = remaining is { Count: > 0 } && remaining[0].IsDirectory &&
                TryCompleteDirectory(record, isolated, remaining, stage.TemporaryDirectory, warn, token);
            var candidate = incremental ? isolated : CopySnapshot(snapshot, stage.TemporaryDirectory, full, warn, token);
            verified = ReadTree(candidate, full, token);
            if (Digest(verified) != record.RecoveryDigest)
                throw new IOException("恢复结果与原始清单不符，未发布恢复结果：" + candidate);
            token.ThrowIfCancellationRequested();
            // 同卷无覆盖改名，即使复制时原路径被重新创建也不能挪走它。
            if (incremental) Move(candidate, source);
            else MoveStagedCopy(candidate, source);
            warn((incremental ? "已补齐并核验完整来源：" : "已从冻结副本核验并恢复完整来源：") + source);
            if (incremental) return;
        }

        if (Exists(isolated)) RemoveVerifiedRemainder(isolated, verified, full, token);
    }

    private static bool TryCompleteDirectory(CompressionWorkspaceRegistration.Registration record, string isolated,
        List<CompressionSourceEntry> remaining, string staging, Action<string> warn, CancellationToken token)
    {
        var snapshot = record.RecoverySnapshot!;
        var full = record.RecoveryPreserveFullData;
        // 登记只保存整树摘要。先重建并核对冻结清单，再据此判定哪些原件可以复用。
        var entries = ReadTree(snapshot, full, token, frozen: true);
        if (Digest(entries) != record.RecoveryDigest)
            throw new IOException("冻结副本与原始清单不符，未发布恢复结果：" + snapshot);
        var expected = entries.ToDictionary(e => e.RelativePath, StringComparer.Ordinal);
        foreach (var entry in remaining)
        {
            if (MatchesRemainder(entry, expected)) continue;
            warn("隔离区含新增或变更内容，改在独立目录完整恢复：" + Path.Combine(isolated, entry.RelativePath));
            return false;
        }

        // 只复制父目录仍在的缺失项。整棵缺失子树在暂存区一次构建，避免在隔离区留下半个文件。
        var present = remaining.Select(e => e.RelativePath).ToHashSet(StringComparer.Ordinal);
        warn($"来源恢复复用已核验成员：{present.Count}，缺失成员：{entries.Count - present.Count}，位置：{isolated}");
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var relative = entry.RelativePath;
            if (present.Contains(relative) || !present.Contains(Path.GetDirectoryName(relative)!)) continue;
            var target = Path.Combine(isolated, relative);
            var copy = CopySnapshot(Path.Combine(snapshot, relative), staging, full, warn, token);
            // 冻结内容可能在初次校验后变化，改名前复核已复制的每个成员。
            foreach (var staged in ReadTree(copy, full, token))
            {
                var name = staged.RelativePath.Length == 0 ? relative : Path.Combine(relative, staged.RelativePath);
                if (!expected.TryGetValue(name, out var original) || staged with { RelativePath = name } != original)
                    throw new IOException("补齐成员与原始清单不符：" + name);
            }
            token.ThrowIfCancellationRequested();
            CheckDirectory(Path.GetDirectoryName(target)!);
            MoveStagedCopy(copy, target);
            warn("来源恢复补齐完成：" + relative);
        }

        // 仅还原既有目录因删除、补齐子项而变化的时间。最终仍须通过整树摘要才能归还。
        foreach (var entry in remaining.Where(e => e.IsDirectory).Reverse())
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(isolated, entry.RelativePath);
            CheckDirectory(path);
            var stamp = expected[entry.RelativePath].Metadata.LastWriteUtc;
            if (Directory.GetLastWriteTimeUtc(path) != stamp) Directory.SetLastWriteTimeUtc(path, stamp);
        }
        return true;
    }

    private static void CheckDirectory(string path)
    {
        if (!CheckedAttributes(path).HasFlag(FileAttributes.Directory) ||
            !VolumeAwarePathComparer.Instance.Equals(path, FileSystemPathIdentity.ResolveBestEffort(path)))
            throw new IOException("来源恢复目录已变化，保留现场：" + path);
    }

    private static string CopySnapshot(string snapshot, string staging, bool full, Action<string> warn, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        warn("来源恢复复制开始：" + snapshot);
        if (full && OperatingSystem.IsWindows()) CopyWindowsSnapshot(snapshot, staging, token);
        else CompressionSourceSnapshot.CopyAsync(snapshot, staging, token, full,
            (file, bytes) => warn($"来源恢复复制进度：{file}，已写入字节：{bytes}")).GetAwaiter().GetResult();
        var result = Path.Combine(staging, Path.GetFileName(snapshot));
        warn("来源恢复复制完成：" + result);
        return result;
    }

    private static void CopyWindowsSnapshot(string snapshot, string staging, CancellationToken token)
    {
        // 扩展 WIM 冻结树已有内部权限流。按原样复制，再仅在暂存树解码并清除该流。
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
            else WindowsFullMetadata.CopyStreams(path, copy, token);
        }
        WindowsArchiveSecurityMetadata.Restore(staging, token);
    }

    private static List<CompressionSourceEntry> ReadTree(string root, bool full, CancellationToken token, bool frozen = false)
    {
        var entries = new List<CompressionSourceEntry>();
        foreach (var path in CompressionSourceSnapshot.Enumerate(root))
        {
            token.ThrowIfCancellationRequested();
            var directory = CheckedAttributes(path).HasFlag(FileAttributes.Directory);
            using var stream = directory ? null : File.OpenRead(path);
            entries.Add(ReadEntry(root, path, stream, full, token, frozen));
        }
        return entries;
    }

    private static CompressionSourceEntry ReadEntry(string root, string path, Stream? stream, bool full, CancellationToken token, bool frozen = false)
    {
        var metadata = FileSafetyMetadata.Read(path);
        var hash = stream is null ? "" : ExtractionContentProof.Hash(stream, token);
        var original = metadata;
        byte[]? descriptor = null;
        if (frozen && full && OperatingSystem.IsWindows()) (descriptor, original) = WindowsArchiveSecurityMetadata.Read(path);
        var extra = full ? FullDataFingerprint.ReadAsync(path, token, descriptor).GetAwaiter().GetResult() : null;
        metadata.Verify(path, full);
        return new(path == root ? "" : Path.GetRelativePath(root, path), stream is null, hash, original, extra);
    }

    private static bool MatchesRemainder(CompressionSourceEntry entry, Dictionary<string, CompressionSourceEntry> expected)
    {
        if (!expected.TryGetValue(entry.RelativePath, out var original)) return false;
        // 移除子项会改变父目录的修改时间，其他属性、内容与扩展数据仍须一致。
        if (entry.IsDirectory)
            original = original with { Metadata = original.Metadata with { LastWriteUtc = entry.Metadata.LastWriteUtc } };
        return entry == original;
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
                    if (!MatchesRemainder(entry, expected)) throw new IOException("隔离区含新增或变更内容，保留供检查：" + path);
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

    private static void MoveStagedCopy(string path, string target)
    {
        // 只有本次从冻结副本重建的目录可短暂放开所有者写入位，不改隔离原件或目标父目录。
        if (OperatingSystem.IsLinux() && CheckedAttributes(path).HasFlag(FileAttributes.Directory) &&
            !File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserWrite))
        {
            using var directory = new LinuxProtectedFile(path, directory: true, delete: false);
            directory.WithWritableStagedDirectory(path, _ => Directory.Move(path, target));
        }
        else Move(path, target);
    }

    private static void Move(string path, string target)
    {
        if (CheckedAttributes(path).HasFlag(FileAttributes.Directory)) Directory.Move(path, target);
        else File.Move(path, target);
    }
}
