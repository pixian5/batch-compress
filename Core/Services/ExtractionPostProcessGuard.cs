using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BatchCompress.Avalonia.Localization;

namespace BatchCompress.Avalonia.Core.Services;

// 先检查整组分卷和最终输出，随后逐卷操作。移动失败时尝试回移原件。
internal sealed class ExtractionPostProcessGuard(string output, ExtractionContentProof proof,
    Func<string, string> finalPath, IReadOnlyList<SourceManifest> inputs,
    Action<string> warn, Action<string>? trace = null) : IPostProcessGuard
{
    public IReadOnlyList<string> Apply(PostProcessRequest request, CancellationToken token)
    {
        using var phase = new PhaseMeasurement("extract.postprocess", output, trace ?? warn);
        var moved = new Stack<(string Source, string Target)>();
        string? current = null;
        string Target(string path) => Path.Combine(Path.GetDirectoryName(path)!, request.ProcessedFolderName, Path.GetFileName(path));
        try
        {
            foreach (var input in inputs)
            {
                token.ThrowIfCancellationRequested();
                if (request.Mode == PostProcessMode.Move && (File.Exists(Target(input.Root)) || Directory.Exists(Target(input.Root))))
                    return [string.Format(LocalizationService.Instance.Strings.PostProcessArchiveTargetExists, Target(input.Root))];
            }
            proof.Verify(output, finalPath, token);
            foreach (var input in inputs) input.Verify(token);
            trace?.Invoke($"解压结果和分卷核对完成：{output}，卷数：{inputs.Count}，操作：{request.Mode}");
            foreach (var input in inputs)
            {
                current = input.Root;
                token.ThrowIfCancellationRequested();
                if (request.Mode == PostProcessMode.Move)
                {
                    var target = Target(current);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    token.ThrowIfCancellationRequested();
                    File.Move(current, target);
                    moved.Push((current, target));
                    trace?.Invoke($"解压来源卷已移动：{current} -> {target}");
                }
                else if (request.Mode == PostProcessMode.Delete)
                {
                    File.Delete(current);
                    trace?.Invoke($"解压来源卷删除完成：{current}");
                }
            }
            return [];
        }
        catch (Exception ex)
        {
            var errors = new List<string>();
            while (moved.TryPop(out var pair))
            {
                try { File.Move(pair.Target, pair.Source); }
                catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
                {
                    errors.Add(string.Format(LocalizationService.Instance.Strings.PostProcessMoveFailed,
                        request.ItemLabel, pair.Target, pair.Source, rollback.Message));
                }
            }
            // 正常取消只传播取消信号，回移本身失败时仍需记录真实错误。
            if (ex is OperationCanceledException && token.IsCancellationRequested)
            {
                foreach (var error in errors) warn(error);
                throw;
            }
            var strings = LocalizationService.Instance.Strings;
            errors.Insert(0, current is null
                ? string.Format(strings.PostProcessVerificationFailed, ex.Message)
                : string.Format(strings.PostProcessHandleArchiveFailed, current, ex.Message));
            foreach (var error in errors) warn(error);
            return errors;
        }
    }
}
