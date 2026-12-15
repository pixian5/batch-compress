using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Localization;

namespace BatchCompress.Avalonia.Core.Services;

// 输出及来源逐个读取、立即关闭。全部核验通过前不移动或删除任何成员。
internal sealed class CompressionPostProcessGuard(string output, SourceManifest manifest,
    Action<string> warn, Action<string>? trace = null) : IPostProcessGuard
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
        var source = manifest.Root;
        using var phase = new PhaseMeasurement("compress.postprocess", source, trace ?? warn);
        string? deleting = null;
        try
        {
            token.ThrowIfCancellationRequested();
            var outputs = ArchiveVolumeResolver.ResolveOutputFiles(output);
            if (_outputHashes.Count == 0 || outputs.Count != _outputHashes.Count) throw new IOException("已发布归档组缺失或发生变化。");
            foreach (var file in outputs)
            {
                token.ThrowIfCancellationRequested();
                using var stream = File.OpenRead(file);
                if (!_outputHashes.TryGetValue(Path.GetFileName(file), out var hash) || ExtractionContentProof.Hash(stream, token) != hash)
                    throw new IOException("已发布归档内容发生变化：" + file);
            }
            manifest.Verify(token);
            trace?.Invoke($"归档与来源核对完成：{source}，成员数：{manifest.Entries.Count}，操作：{request.Mode}");
            token.ThrowIfCancellationRequested();
            if (request.Mode == PostProcessMode.Move)
            {
                var target = Path.Combine(Path.GetDirectoryName(source)!, request.ProcessedFolderName, Path.GetFileName(source));
                if (File.Exists(target) || Directory.Exists(target))
                    return [string.Format(LocalizationService.Instance.Strings.PostProcessMoveTargetExists, request.ItemLabel, target)];
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                token.ThrowIfCancellationRequested();
                if (manifest.Entries[0].IsDirectory) Directory.Move(source, target);
                else File.Move(source, target);
                trace?.Invoke($"来源已整体移动：{source} -> {target}");
            }
            else if (request.Mode == PostProcessMode.Delete)
            {
                // 清单总是先记录父目录，逆序只删除已核对的成员，不递归清空用户目录。
                foreach (var entry in manifest.Entries.Reverse())
                {
                    deleting = manifest.Resolve(entry);
                    token.ThrowIfCancellationRequested();
                    if (entry.IsDirectory) Directory.Delete(deleting, false);
                    else File.Delete(deleting);
                    trace?.Invoke($"来源删除成员完成：{deleting}");
                }
            }
            return [];
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // 删除阶段直接报告出错的路径，不能沿用核验阶段的整组保留说明。
            var message = deleting is null
                ? string.Format(LocalizationService.Instance.Strings.PostProcessVerificationFailed, ex.Message)
                : string.Format(LocalizationService.Instance.Strings.PostProcessDeleteSourceFailed, deleting, ex.Message);
            warn($"{source}：{message}");
            return [message];
        }

    }
}
