using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Core.Interfaces;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：归档完整性与输入收入证明分开；更新后从私有归档提取逐文件验证，不依赖时间戳。
internal static class ArchiveSourceVerification
{
    internal static async Task<bool> MatchesAsync(IArchiveEngine engine, string output, ArchiveOptions options,
        CompressionSourceSnapshot snapshot, string verificationDirectory, CancellationToken token)
    {
        try
        {
            var files = ArchiveVolumeResolver.ResolveOutputFiles(output);
            var archive = files.FirstOrDefault();
            if (archive is null) return false;
            Directory.CreateDirectory(verificationDirectory);
            var result = await engine.ExtractAsync(archive, verificationDirectory, new ArchiveOptions
            {
                ArchiveFormat = options.ArchiveFormat, Password = options.Password,
                ExistingFileMode = ExistingFileMode.Overwrite, StrictExtract = true
            }, token).ConfigureAwait(false);
            if (!result.Success || result.HasWarnings) return false;
            var root = Path.Combine(verificationDirectory, Path.GetFileName(snapshot.Path));
            foreach (var entry in snapshot.Entries)
            {
                token.ThrowIfCancellationRequested();
                var target = string.IsNullOrEmpty(entry.RelativePath) ? root : Path.Combine(root, entry.RelativePath);
                if (!FileSystemPathIdentity.IsSameOrDescendant(FileSystemPathIdentity.ResolveBestEffort(target),
                    FileSystemPathIdentity.ResolveBestEffort(verificationDirectory), verificationDirectory)) return false;
                if (!File.Exists(target) && !Directory.Exists(target)) return false;
                var attributes = File.GetAttributes(target);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) != entry.IsDirectory) return false;
                if (entry.IsDirectory) continue;
                await using var stream = File.OpenRead(target);
                if (Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)) != entry.Hash) return false;
            }
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }
}
