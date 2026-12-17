using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Localization;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：提取内容清单独立于提交策略，跳过的成员也必须在最终输出证明存在。
internal sealed class ExtractionContentProof
{
    private readonly List<(string Path, bool Directory, string Hash, string? FullData, FileSafetyMetadata Metadata)> _entries = new();
    internal static async Task<ExtractionContentProof> CaptureAsync(string staging, CancellationToken token, bool full = false)
    {
        var proof = new ExtractionContentProof();
        foreach (var path in FileTree.Enumerate(staging).Skip(1))
        {
            token.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException(LocalizationService.Instance.Strings.SafetyOutputChanged);
            if (!full) FileSafetyMetadata.EnsureNoAlternateStreams(path);
            var directory = attributes.HasFlag(FileAttributes.Directory);
            var hash = "";
            if (!directory)
            {
                await using var stream = File.OpenRead(path);
                hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
            }
            proof._entries.Add((Path.GetRelativePath(staging, path), directory, hash,
                full ? await FullDataFingerprint.ReadAsync(path, token).ConfigureAwait(false) : null, FileSafetyMetadata.Read(path)));
        }
        return proof;
    }

    internal void Verify(string output, Func<string, string> finalPath, CancellationToken token)
    {
        if (_entries.Count == 0) throw new IOException(LocalizationService.Instance.Strings.SafetyOutputChanged);
        var root = Path.GetFullPath(output);
        foreach (var entry in _entries)
        {
            token.ThrowIfCancellationRequested();
            var path = finalPath(entry.Path);
            if (!FileSystemPathIdentity.IsStrictDescendant(path, root, root) ||
                !VolumeAwarePathComparer.Instance.Equals(path, FileSystemPathIdentity.ResolveBestEffort(path)))
                throw new IOException(LocalizationService.Instance.Strings.SafetyOutputChanged + " " + path);
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) != entry.Directory)
                throw new IOException(LocalizationService.Instance.Strings.SafetyOutputChanged + " " + path);
            if (entry.FullData is not null)
            {
                entry.Metadata.Verify(path, true);
                FullDataFingerprint.Verify(path, entry.FullData, token);
            }
            // 逐个读取发布文件，验证完成就在本次循环释放。
            if (entry.Directory) continue;
            using var stream = File.OpenRead(path);
            if (Hash(stream, token) != entry.Hash)
                throw new IOException(LocalizationService.Instance.Strings.SafetyOutputChanged + " " + path);
        }
    }

    internal static string Hash(Stream stream, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // 复用固定大小缓冲区，避免大目录逐文件校验时反复分配 80 KiB 数组。
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        var used = 0;
        try
        {
            int count;
            while ((count = stream.Read(buffer, 0, 81920)) > 0)
            {
                used = Math.Max(used, count);
                token.ThrowIfCancellationRequested();
                digest.AppendData(buffer, 0, count);
            }
            return Convert.ToHexString(digest.GetHashAndReset());
        }
        finally
        {
            // 归还共享缓冲池前清除已读取的最大范围，取消路径也会执行。
            CryptographicOperations.ZeroMemory(buffer.AsSpan(0, used));
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
