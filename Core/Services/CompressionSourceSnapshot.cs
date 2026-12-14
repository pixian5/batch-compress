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
    internal static async Task<CompressionSourceSnapshot> CopyAsync(string source, string parent, CancellationToken token)
    {
        Directory.CreateDirectory(parent);
        var target = System.IO.Path.Combine(parent, System.IO.Path.GetFileName(source));
        var entries = new List<CompressionSourceEntry>();
        var directory = Directory.Exists(source);
        await Copy(source, target, "", entries, token).ConfigureAwait(false);
        return new CompressionSourceSnapshot(target, directory, entries);
    }

    private static async Task Copy(string source, string target, string relative,
        List<CompressionSourceEntry> entries, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var attributes = File.GetAttributes(source);
        FileSafetyMetadata.EnsureNoAlternateStreams(source);
        var metadata = FileSafetyMetadata.Read(source);
        // 需要破坏性后处理时保守拒绝链接，避免复制跟随链接而删除了未收入的树。
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException($"来源含链接，无法确认安全后处理：{source}");
        if (attributes.HasFlag(FileAttributes.Directory))
        {
            Directory.CreateDirectory(target);
            entries.Add(new(relative, true, "", metadata));
            foreach (var child in Directory.EnumerateFileSystemEntries(source).Order(StringComparer.Ordinal))
                await Copy(child, System.IO.Path.Combine(target, System.IO.Path.GetFileName(child)),
                    System.IO.Path.Combine(relative, System.IO.Path.GetFileName(child)), entries, token).ConfigureAwait(false);
            metadata.Verify(source);
            Directory.SetLastWriteTimeUtc(target, metadata.LastWriteUtc);
        }
        else
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await input.CopyToAsync(output, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            metadata.Verify(source);
            File.SetLastWriteTimeUtc(target, metadata.LastWriteUtc);
            await using var copied = File.OpenRead(target);
            entries.Add(new(relative, false, Convert.ToHexString(await SHA256.HashDataAsync(copied, token).ConfigureAwait(false)), metadata));
        }
    }

    internal static IEnumerable<string> Enumerate(string root)
    {
        yield return root;
        if (!Directory.Exists(root)) yield break;
        var pending = new Stack<string>(); pending.Push(root);
        while (pending.TryPop(out var directory))
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            yield return entry;
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint)) pending.Push(entry);
        }
    }
}

internal sealed record CompressionSourceEntry(string RelativePath, bool IsDirectory, string Hash, FileSafetyMetadata Metadata);
