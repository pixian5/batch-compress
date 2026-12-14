using System;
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
        foreach (var path in CompressionSourceSnapshot.Enumerate(staging).Skip(1))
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

    internal void Protect(string output, Func<string, string> finalPath, List<ProtectedFile> handles, CancellationToken token)
    {
        if (_entries.Count == 0) throw new IOException(LocalizationService.Instance.Strings.SafetyOutputChanged);
        var root = Path.GetFullPath(output);
        var directories = new HashSet<string>(VolumeAwarePathComparer.Instance);
        foreach (var entry in _entries)
        {
            token.ThrowIfCancellationRequested();
            var path = finalPath(entry.Path);
            if (!FileSystemPathIdentity.IsStrictDescendant(path, root, root) ||
                !VolumeAwarePathComparer.Instance.Equals(path, FileSystemPathIdentity.ResolveBestEffort(path)))
                throw new IOException(LocalizationService.Instance.Strings.SafetyOutputChanged + " " + path);
            for (var parent = Path.GetDirectoryName(path); parent is not null &&
                 FileSystemPathIdentity.IsSameOrDescendant(parent, root, root); parent = Path.GetDirectoryName(parent))
            {
                if (directories.Add(parent)) handles.Add(ProtectedFile.Open(parent, true, false));
            }
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) != entry.Directory)
                throw new IOException(LocalizationService.Instance.Strings.SafetyOutputChanged + " " + path);
            var handle = ProtectedFile.Open(path, entry.Directory, false);
            handles.Add(handle);
            if (entry.FullData is not null)
            {
                entry.Metadata.Verify(path, true);
                FullDataFingerprint.Verify(path, entry.FullData, token);
            }
            if (!entry.Directory && Hash(handle.Stream!, token) != entry.Hash)
                throw new IOException(LocalizationService.Instance.Strings.SafetyOutputChanged + " " + path);
        }
    }

    internal static string Hash(Stream stream, CancellationToken token)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        int count;
        while ((count = stream.Read(buffer)) > 0) { token.ThrowIfCancellationRequested(); digest.AppendData(buffer, 0, count); }
        return Convert.ToHexString(digest.GetHashAndReset());
    }
}
