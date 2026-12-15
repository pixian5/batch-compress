using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Localization;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：来源先隔离再验证；Windows共享保护与Linux读租约分别保护产物，关键步骤复核路径身份。
internal sealed class CompressionPostProcessGuard(string source, string output,
    CompressionSourceSnapshot snapshot, Action<string> warn, Action<string>? trace = null) : IPostProcessGuard
{
    private readonly Dictionary<string, string> _outputHashes = new(StringComparer.Ordinal);

    internal async Task CaptureOutputsAsync(string stagedOutput, CancellationToken token)
    {
        foreach (var file in ArchiveVolumeResolver.ResolveOutputFiles(stagedOutput))
        {
            await using var stream = File.OpenRead(file);
            _outputHashes[Path.GetFileName(file)] = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
        }
    }

    public IReadOnlyList<string> Apply(PostProcessRequest request, CancellationToken token)
    {
        using var phase = new PhaseMeasurement("compress.postprocess", source, warn);
        var locks = new HashSet<ProtectedFile>();
        string? quarantine = null;
        var moved = false;
        var succeeded = false;
        var deletionStarted = false;
        var root = "";
        CompressionWorkspaceRegistration? registration = null;
        try
        {
            token.ThrowIfCancellationRequested();
            // Windows和已原生验证的Linux使用各自保护器，其他宿主保留来源并明确报告。
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return Fail("当前平台尚未支持受保护的来源后处理。");
            var outputs = ArchiveVolumeResolver.ResolveOutputFiles(output);
            if (_outputHashes.Count == 0 || outputs.Count != _outputHashes.Count) return Fail("已发布归档组缺失或发生变化。");
            foreach (var file in outputs)
            {
                token.ThrowIfCancellationRequested();
                var guard = ProtectedFile.Open(file, false, false); locks.Add(guard);
                if (!_outputHashes.TryGetValue(Path.GetFileName(file), out var hash) || Hash(guard.Stream!, token) != hash)
                    return Fail("已发布归档内容发生变化。");
            }
            var outputLocks = locks.ToArray();
            var moveTarget = Path.Combine(Path.GetDirectoryName(source)!, request.ProcessedFolderName, Path.GetFileName(source));
            if (request.Mode == PostProcessMode.Move && (File.Exists(moveTarget) || Directory.Exists(moveTarget)))
                return [string.Format(LocalizationService.Instance.Strings.PostProcessMoveTargetExists, request.ItemLabel, moveTarget)];
            quarantine = Path.Combine(Path.GetDirectoryName(source)!, ".batchcompress-source-" + Guid.NewGuid().ToString("N"));
            registration = new CompressionWorkspaceRegistration(output, quarantine, originalSource: source,
                recoverySnapshot: request.Mode == PostProcessMode.Delete ? snapshot : null);
            ApplicationDataDirectory.CreatePrivate(quarantine);
            root = Path.Combine(quarantine, Path.GetFileName(source));
            token.ThrowIfCancellationRequested();
            Move(source, root); moved = true;
            var actual = CompressionSourceSnapshot.Enumerate(root).ToDictionary(path => Path.GetRelativePath(root, path) == "." ? "" : Path.GetRelativePath(root, path), StringComparer.Ordinal);
            if (actual.Count != snapshot.Entries.Count) return Fail("来源成员已变化。");
            var sourceLocks = new List<(string Relative, bool Directory, ProtectedFile Handle)>();
            foreach (var entry in snapshot.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (!actual.TryGetValue(entry.RelativePath, out var path) ||
                    File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) || Directory.Exists(path) != entry.IsDirectory)
                    return Fail("来源路径或类型已变化。");
                var guard = ProtectedFile.Open(path, entry.IsDirectory, request.Mode == PostProcessMode.Delete);
                locks.Add(guard); sourceLocks.Add((entry.RelativePath, entry.IsDirectory, guard));
                entry.Metadata.Verify(path, entry.FullData is not null);
                if (entry.FullData is not null) FullDataFingerprint.Verify(path, entry.FullData, token);
                if (!entry.IsDirectory && Hash(guard.Stream!, token) != entry.Hash) return Fail("来源内容已变化，未归档的新内容已保留。");
            }
            token.ThrowIfCancellationRequested();
            foreach (var handle in locks) handle.Validate();
            if (request.Mode == PostProcessMode.Move)
            {
                // 已隔离来源关闭验证句柄后整体移动；原路径出现的新文件不会被移动。
                foreach (var entry in sourceLocks) { entry.Handle.Dispose(); locks.Remove(entry.Handle); }
                Directory.CreateDirectory(Path.GetDirectoryName(moveTarget)!);
                token.ThrowIfCancellationRequested();
                Move(root, moveTarget); moved = false;
            }
            else
            {
                // 逐项删除期间仍可取消；中途取消或失败时 finally 会从冻结副本恢复整棵来源树。
                token.ThrowIfCancellationRequested();
                trace?.Invoke($"来源删除提交开始：{source}；成员：{sourceLocks.Count}");
                foreach (var entry in sourceLocks.OrderBy(entry => entry.Directory).ThenByDescending(entry => entry.Relative.Length))
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var outputLock in outputLocks) outputLock.Validate();
                    entry.Handle.Validate();
                    trace?.Invoke($"来源删除成员开始：{entry.Relative}");
                    token.ThrowIfCancellationRequested();
                    entry.Handle.Delete();
                    deletionStarted = true;
                    entry.Handle.Dispose(); locks.Remove(entry.Handle);
                    trace?.Invoke($"来源删除成员完成：{entry.Relative}");
                }
                token.ThrowIfCancellationRequested();
                foreach (var outputLock in outputLocks) outputLock.Validate();
                moved = false;
            }
            succeeded = true;
            return [];
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { return Fail(ex.Message); }
        finally
        {
            foreach (var handle in locks) handle.Dispose();
            try
            {
                // 一旦已经删除成员就必须整树恢复。取消只停止提交，不可中断归还动作。
                if (moved && deletionStarted) SourceRecovery.Restore(registration!.Record, warn, CancellationToken.None);
                else if (moved) Move(root, source);
                if (quarantine is not null && Directory.Exists(quarantine)) Directory.Delete(quarantine, false);
            }
            catch (Exception ex)
            {
                registration?.Preserve();
                warn($"来源或隔离区需继续检查，保留登记：{source}；隔离位置：{quarantine}；{ex.Message}");
            }
            finally { registration?.Dispose(); }
            if (succeeded) warn($"来源后处理已验证归档组与冻结内容：{source}");
        }
    }

    private IReadOnlyList<string> Fail(string detail)
    {
        var message = string.Format(LocalizationService.Instance.Strings.PostProcessVerificationFailed, detail);
        warn($"{source}：{message}");
        return [message];
    }
    private static string Hash(Stream stream, CancellationToken token)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        int count;
        while ((count = stream.Read(buffer)) > 0) { token.ThrowIfCancellationRequested(); digest.AppendData(buffer, 0, count); }
        return Convert.ToHexString(digest.GetHashAndReset());
    }
    private static void Move(string from, string to) { if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to); }
}
