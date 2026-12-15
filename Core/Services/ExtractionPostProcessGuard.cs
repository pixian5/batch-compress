using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BatchCompress.Avalonia.Localization;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：先保护最终提取结果、隔离并验证整组输入，再执行删除或移动；失败时归还整组来源。
internal sealed class ExtractionPostProcessGuard(string output, ExtractionContentProof proof,
    Func<string, string> finalPath, IReadOnlyList<(string Source, CompressionSourceSnapshot Snapshot)> inputs,
    Action<string> warn, Action<string>? trace = null) : IPostProcessGuard
{
    public IReadOnlyList<string> Apply(PostProcessRequest request, CancellationToken token)
    {
        var outputs = new List<ProtectedFile>();
        using var phase = new PhaseMeasurement("extract.postprocess", output, warn);
        var sources = new List<(Quarantine Item, ProtectedFile Handle, CompressionSourceEntry Entry)>();
        var isolated = new List<Quarantine>();
        Guid? volumeGroup = inputs.Count > 1 ? Guid.NewGuid() : null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (request.Mode == PostProcessMode.Move && inputs.Select(input => MoveTarget(input.Source, request))
                .FirstOrDefault(path => File.Exists(path) || Directory.Exists(path)) is { } conflicting)
                throw new IOException(string.Format(LocalizationService.Instance.Strings.PostProcessArchiveTargetExists, conflicting));
            proof.Protect(output, finalPath, outputs, token);
            foreach (var input in inputs)
            {
                token.ThrowIfCancellationRequested();
                var entry = input.Snapshot.Entries.Single();
                var item = new Quarantine(inputs[0].Source, input.Source, input.Snapshot, volumeGroup, warn);
                isolated.Add(item);
                var handle = ProtectedFile.Open(item.Path, false, request.Mode == PostProcessMode.Delete);
                sources.Add((item, handle, entry));
                entry.Metadata.Verify(item.Path);
                if (ExtractionContentProof.Hash(handle.Stream!, token) != entry.Hash)
                    throw new IOException(LocalizationService.Instance.Strings.SafetySourceChanged + " " + input.Source);
            }
            foreach (var handle in outputs.Concat(sources.Select(item => item.Handle))) handle.Validate();
            // 整组验证后逐卷提交；取消或失败时 finally 按冻结副本归还已处理的卷。
            token.ThrowIfCancellationRequested();
            foreach (var source in sources)
            {
                token.ThrowIfCancellationRequested();
                foreach (var handle in outputs) handle.Validate();
                source.Handle.Validate();
                source.Entry.Metadata.Verify(source.Item.Path);
                if (request.Mode == PostProcessMode.Move)
                {
                    var target = MoveTarget(source.Item.Source, request);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    token.ThrowIfCancellationRequested();
                    source.Handle.Dispose();
                    File.Move(source.Item.Path, target);
                    source.Item.MovedTarget = target;
                    trace?.Invoke($"解压来源卷已移动：{source.Item.Source} -> {target}");
                }
                else
                {
                    trace?.Invoke($"解压来源卷删除开始：{source.Item.Source}");
                    token.ThrowIfCancellationRequested();
                    source.Handle.Delete();
                    source.Item.Deleted = true;
                    source.Handle.Dispose();
                    trace?.Invoke($"解压来源卷删除完成：{source.Item.Source}");
                }
            }
            token.ThrowIfCancellationRequested();
            foreach (var handle in outputs) handle.Validate();
            if (volumeGroup is { } group) CompressionWorkspaceRegistration.CommitVolumeGroup(inputs[0].Snapshot.Path, group);
            foreach (var item in isolated) item.Finished = true;
            warn($"解压后处理已验证输入组与最终输出：{output}；归档数：{inputs.Count}");
            return [];
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            warn($"解压后处理保留来源：{ex.Message}");
            return [string.Format(LocalizationService.Instance.Strings.PostProcessVerificationFailed, ex.Message)];
        }
        finally
        {
            foreach (var source in sources) source.Handle.Dispose();
            foreach (var handle in outputs) handle.Dispose();
            foreach (var item in isolated.AsEnumerable().Reverse()) item.Dispose();
        }
    }

    private static string MoveTarget(string source, PostProcessRequest request) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source)!, request.ProcessedFolderName, System.IO.Path.GetFileName(source));

    private sealed class Quarantine : IDisposable
    {
        private readonly string _directory;
        private readonly CompressionWorkspaceRegistration _registration;
        private readonly Action<string> _warn;
        private bool _isolated;
        internal string Source { get; }
        internal string Path { get; }
        internal bool Finished;
        internal bool Deleted;
        internal string? MovedTarget;
        internal Quarantine(string archive, string source, CompressionSourceSnapshot snapshot, Guid? group, Action<string> warn)
        {
            Source = source; _warn = warn;
            _directory = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source)!, ".batchcompress-source-" + Guid.NewGuid().ToString("N"));
            Path = System.IO.Path.Combine(_directory, System.IO.Path.GetFileName(source));
            _registration = new CompressionWorkspaceRegistration(archive, _directory, originalSource: source,
                recoverySnapshot: snapshot, volumeGroup: group);
            try { ApplicationDataDirectory.CreatePrivate(_directory); File.Move(source, Path); _isolated = true; }
            catch { Dispose(); throw; }
        }
        public void Dispose()
        {
            try
            {
                if (!Finished && _isolated)
                {
                    // 未提交的卷归还原件。已移动的卷仅当仍与原始清单一致时才移回。
                    if (!Deleted && MovedTarget is null && SourceRecovery.Exists(Path)) File.Move(Path, Source);
                    else if (MovedTarget is not null &&
                        SourceRecovery.CanReturnOriginal(MovedTarget, _registration.Record, _warn, CancellationToken.None))
                        File.Move(MovedTarget, Source);
                    else SourceRecovery.Restore(_registration.Record, _warn, CancellationToken.None);
                }
                if (Directory.Exists(_directory)) Directory.Delete(_directory, false);
            }
            catch (Exception ex)
            {
                _registration.Preserve();
                _warn($"来源归还待重试：{Path}；{ex.Message}");
            }
            finally { _registration.Dispose(); }
        }
    }
}
