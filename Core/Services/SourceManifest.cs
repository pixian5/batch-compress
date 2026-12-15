using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace BatchCompress.Avalonia.Core.Services;

// 只在内存中记录成员路径和摘要，校验后立即关闭文件。引擎始终使用原始输入路径。
internal sealed record SourceManifest(string Root, IReadOnlyList<SourceEntry> Entries)
{
    internal static async Task<SourceManifest> ReadAsync(string source, CancellationToken token, bool full = false)
    {
        var entries = new List<SourceEntry>();
        foreach (var path in FileTree.Enumerate(source))
        {
            token.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("来源含链接：" + path);
            if (!full) FileSafetyMetadata.EnsureNoAlternateStreams(path);
            else if (OperatingSystem.IsWindows()) WindowsArchiveSecurityMetadata.EnsureNoReservedStream(path);
            var metadata = FileSafetyMetadata.Read(path);
            var directory = attributes.HasFlag(FileAttributes.Directory);
            // 扩展模式须在打开主数据前拒绝特殊文件，避免从管道阻塞读取。
            var extra = full ? await FullDataFingerprint.ReadAsync(path, token).ConfigureAwait(false) : null;
            var hash = "";
            if (!directory)
            {
                await using var input = File.OpenRead(path);
                hash = Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
            }
            entries.Add(new(path == source ? "" : Path.GetRelativePath(source, path), directory,
                hash, metadata, extra));
        }
        return new(source, entries);
    }

    internal string Resolve(SourceEntry entry) => entry.RelativePath.Length == 0 ? Root : Path.Combine(Root, entry.RelativePath);

    // 先完整核对，再进入不可逆删除。仅保留路径清单，不长期占用文件或目录句柄。
    internal void Verify(CancellationToken token)
    {
        var pending = new Dictionary<string, SourceEntry>(StringComparer.Ordinal);
        foreach (var entry in Entries)
        {
            token.ThrowIfCancellationRequested();
            pending.Add(Resolve(entry), entry);
        }
        foreach (var path in FileTree.Enumerate(Root))
        {
            token.ThrowIfCancellationRequested();
            if (!pending.Remove(path, out var entry) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("来源成员已变化：" + path);
            entry.Metadata.Verify(path, entry.FullData is not null);
            if (entry.FullData is not null) FullDataFingerprint.Verify(path, entry.FullData, token);
            if (entry.IsDirectory) continue;
            using var stream = File.OpenRead(path);
            if (ExtractionContentProof.Hash(stream, token) != entry.Hash)
                throw new IOException("来源内容已变化：" + path);
        }
        if (pending.Count > 0) throw new IOException("来源缺少成员：" + pending.Keys.First());
    }
}

internal sealed record SourceEntry(string RelativePath, bool IsDirectory, string Hash, FileSafetyMetadata Metadata, string? FullData);

internal static class FileTree
{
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
