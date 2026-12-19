using System;
using System.Collections.Generic;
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
        SourceManifest manifest, string verificationDirectory, CancellationToken token, Action<string>? trace = null)
    {
        bool Fail(string detail) { trace?.Invoke("归档内容证明失败：" + detail); return false; }
        try
        {
            var files = ArchiveVolumeResolver.ResolveOutputFiles(output);
            var archive = files.FirstOrDefault();
            if (archive is null) return Fail("没有归档产物");
            Directory.CreateDirectory(verificationDirectory);
            if (options.PreserveFullData && OperatingSystem.IsWindows())
                WindowsFullMetadata.PreparePrivateExtractionDirectory(verificationDirectory);
            var result = await engine.ExtractAsync(archive, verificationDirectory, new ArchiveOptions
            {
                ArchiveFormat = options.ArchiveFormat, Password = options.Password,
                ExistingFileMode = ExistingFileMode.Overwrite, StrictExtract = true, PreserveFullData = options.PreserveFullData
            }, token).ConfigureAwait(false);
            if (!result.Success || result.HasWarnings) return Fail("解包未通过：" + result.ErrorMessage + " " + result.StandardError);
            var root = Path.Combine(verificationDirectory, Path.GetFileName(manifest.Root));
            foreach (var entry in manifest.Entries)
            {
                token.ThrowIfCancellationRequested();
                var target = string.IsNullOrEmpty(entry.RelativePath) ? root : Path.Combine(root, entry.RelativePath);
                if (!FileSystemPathIdentity.IsSameOrDescendant(FileSystemPathIdentity.ResolveBestEffort(target),
                    FileSystemPathIdentity.ResolveBestEffort(verificationDirectory), verificationDirectory)) return Fail("成员越界：" + entry.RelativePath);
                if (!File.Exists(target) && !Directory.Exists(target)) return Fail("成员缺失：" + entry.RelativePath);
                var attributes = File.GetAttributes(target);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) != entry.IsDirectory)
                    return Fail("成员类型变化：" + entry.RelativePath);
                if (entry.FullData is not null)
                {
                    var actualFullData = await FullDataFingerprint.ReadAsync(target, token).ConfigureAwait(false);
                    if (actualFullData != entry.FullData)
                    {
                        // 测试版记录原生权限差异，定位引擎或目录继承造成的数据证明失败。
                        trace?.Invoke($"扩展数据证明差异：成员={entry.RelativePath}；预期摘要={entry.FullData}；实际摘要={actualFullData}；来源权限={FullDataPolicy.Fingerprint(manifest.Resolve(entry))}；提取权限={FullDataPolicy.Fingerprint(target)}");
                        return Fail("完整元数据或备用流不同：" + entry.RelativePath);
                    }
                    entry.Metadata.Verify(target, true);
                }
                if (entry.IsDirectory) continue;
                await using var stream = File.OpenRead(target);
                if (Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)) != entry.Hash)
                    return Fail("主数据不同：" + entry.RelativePath);
            }
            if (options.PreserveFullData)
            {
                // 扩展数据模式只允许归档完整收入当前来源，目录外或目录内的额外成员都会破坏该证明。
                var expected = new HashSet<string>(FileSystemPathIdentity.GetComparer(verificationDirectory))
                { Path.GetFullPath(verificationDirectory) };
                foreach (var entry in manifest.Entries)
                {
                    var target = string.IsNullOrEmpty(entry.RelativePath) ? root : Path.Combine(root, entry.RelativePath);
                    expected.Add(Path.GetFullPath(target));
                }
                foreach (var path in FileTree.Enumerate(verificationDirectory))
                {
                    token.ThrowIfCancellationRequested();
                    if (!expected.Remove(Path.GetFullPath(path))) return Fail("出现来源清单外成员：" + path);
                }
                if (expected.Count > 0) return Fail("扩展数据提取成员集合不完整");
            }
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return Fail(ex.Message); }
    }
}
