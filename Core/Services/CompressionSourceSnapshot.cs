using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：仅在需要删除/移动时复制来源；归档读取冻结副本，随后用内容摘要核对原来源。
internal sealed record CompressionSourceSnapshot(string Path, bool IsDirectory, IReadOnlyList<CompressionSourceEntry> Entries)
{
    internal static async Task<CompressionSourceSnapshot> CopyAsync(string source, string parent, CancellationToken token,
        bool preserveFullData = false, Action<string, long>? copyProgress = null)
    {
        Directory.CreateDirectory(parent);
        var target = System.IO.Path.Combine(parent, System.IO.Path.GetFileName(source));
        var entries = new List<CompressionSourceEntry>();
        var directory = Directory.Exists(source);
        await Copy(source, target, "", entries, token, preserveFullData, copyProgress).ConfigureAwait(false);
        return new CompressionSourceSnapshot(target, directory, entries);
    }

    private static async Task Copy(string source, string target, string relative,
        List<CompressionSourceEntry> entries, CancellationToken token, bool full, Action<string, long>? copyProgress)
    {
        token.ThrowIfCancellationRequested();
        var attributes = File.GetAttributes(source);
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException($"来源含链接，无法确认安全后处理：{source}");
        if (full && OperatingSystem.IsWindows()) WindowsArchiveSecurityMetadata.EnsureNoReservedStream(source);
        if (!full) FileSafetyMetadata.EnsureNoAlternateStreams(source);
        var metadata = FileSafetyMetadata.Read(source);
        var extra = full ? await FullDataFingerprint.ReadAsync(source, token).ConfigureAwait(false) : null;
        if (attributes.HasFlag(FileAttributes.Directory))
        {
            Directory.CreateDirectory(target);
            entries.Add(new(relative, true, "", metadata, extra));
            foreach (var child in Directory.EnumerateFileSystemEntries(source).Order(StringComparer.Ordinal))
                await Copy(child, System.IO.Path.Combine(target, System.IO.Path.GetFileName(child)),
                    System.IO.Path.Combine(relative, System.IO.Path.GetFileName(child)), entries, token, full, copyProgress).ConfigureAwait(false);
            metadata.Verify(source, full);
            if (full) CopyFullMetadata(source, target, token);
            // GPT-6：目录流写入会更新时间；所有流与权限复制结束后再恢复冻结时间。
            Directory.SetLastWriteTimeUtc(target, metadata.LastWriteUtc);
            if (!full) ApplyBasicAttributes(target, metadata.Attributes);
            if (full && extra != await FullDataFingerprint.ReadAsync(source, token).ConfigureAwait(false))
                throw new IOException("来源完整元数据在冻结期间变化：" + source);
        }
        else
        {
            string hash;
            if (full && OperatingSystem.IsWindows())
            {
                await Task.Run(() => WindowsFullMetadata.Copy(source, target, token), token).ConfigureAwait(false);
                await using var copied = File.OpenRead(target);
                hash = Convert.ToHexString(await SHA256.HashDataAsync(copied, token).ConfigureAwait(false));
            }
            else
            {
                // GPT-6：复制与摘要共用一次读取，避免冻结后再次完整读取大文件。
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var buffer = new byte[81920];
                    long nextReport = 0;
                    int count;
                    while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                        digest.AppendData(buffer, 0, count);
                        // 恢复时记录首个写入块及后续大文件进度，普通冻结不启用回调。
                        if (copyProgress is not null && output.Position >= nextReport)
                        {
                            copyProgress(target, output.Position);
                            token.ThrowIfCancellationRequested();
                            nextReport = output.Position + 16 * 1024 * 1024;
                        }
                    }
                    await output.FlushAsync(token).ConfigureAwait(false);
                }
                hash = Convert.ToHexString(digest.GetHashAndReset());
                if (full) CopyFullMetadata(source, target, token);
            }
            metadata.Verify(source, full);
            File.SetLastWriteTimeUtc(target, metadata.LastWriteUtc);
            if (!full) ApplyBasicAttributes(target, metadata.Attributes);
            if (full && extra != await FullDataFingerprint.ReadAsync(source, token).ConfigureAwait(false))
                throw new IOException("来源完整元数据在冻结期间变化：" + source);
            entries.Add(new(relative, false, hash, metadata, extra));
        }
    }

    private static void CopyFullMetadata(string source, string target, CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
        {
            // 目录流由CopyFileEx之外单独复制，文件流已经由系统复制。
            if (Directory.Exists(source))
                CopyDirectoryStreams(source, target, token);
            WindowsArchiveSecurityMetadata.Write(source, target);
            File.SetAttributes(target, File.GetAttributes(source));
            WindowsFullMetadata.ApplySecurity(target, WindowsFullMetadata.ReadSecurity(source));
        }
        else if (OperatingSystem.IsLinux()) LinuxFullMetadata.Read(source).Apply(target);
        else throw new PlatformNotSupportedException();
    }

    internal static void CopyDirectoryStreams(string source, string target, CancellationToken token)
    {
        foreach (var stream in FileSafetyMetadata.AlternateStreams(source))
        {
            // 目录备用流不能用CopyFile，按独立文件流复制原始字节。
            using var input = File.OpenRead(source + stream);
            using var output = new FileStream(target + stream, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            int count;
            while ((count = input.Read(buffer)) > 0) { token.ThrowIfCancellationRequested(); output.Write(buffer, 0, count); }
        }
    }

    private static void ApplyBasicAttributes(string target, FileAttributes sourceAttributes)
    {
        const FileAttributes tracked = FileAttributes.ReadOnly | FileAttributes.Hidden |
            FileAttributes.System | FileAttributes.Archive;
        var current = File.GetAttributes(target);
        var desired = (current & ~tracked) | (sourceAttributes & tracked);
        if (desired != current) File.SetAttributes(target, desired);
    }

    internal static IEnumerable<string> Enumerate(string root)
    {
        yield return root;
        if (!Directory.Exists(root) || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) yield break;
        var pending = new Stack<string>(); pending.Push(root);
        while (pending.TryPop(out var directory))
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            yield return entry;
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint)) pending.Push(entry);
        }
    }

    // 清理只处理本程序私有工作区；遇到链接时仅删除链接本身，不跟随链接目标。
    internal static void DeleteTree(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }

        // 链接只能移除链接本身，不能清理其指向对象的只读属性或递归进入目标。
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            if (attributes.HasFlag(FileAttributes.Directory)) Directory.Delete(path, false);
            else File.Delete(path);
            return;
        }

        if (attributes.HasFlag(FileAttributes.Directory))
        {
            if (attributes.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            foreach (var child in Directory.EnumerateFileSystemEntries(path).ToArray()) DeleteTree(child);
            Directory.Delete(path, false);
            return;
        }

        // Linux 删除文件只需父目录可写，避免更改指向同一文件的其他硬链接权限。
        if (!OperatingSystem.IsLinux() && attributes.HasFlag(FileAttributes.ReadOnly))
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }
}

internal sealed record CompressionSourceEntry(string RelativePath, bool IsDirectory, string Hash, FileSafetyMetadata Metadata, string? FullData = null);
