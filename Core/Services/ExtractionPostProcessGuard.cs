using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BatchCompress.Avalonia.Localization;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：先保护最终提取结果、隔离并验证整组输入，再执行删除或移动；失败归还剩余来源。
internal sealed class ExtractionPostProcessGuard(string output, ExtractionContentProof proof,
    Func<string, string> finalPath, IReadOnlyList<(string Source, CompressionSourceSnapshot Snapshot)> inputs,
    Action<string> warn) : IPostProcessGuard
{
    public IReadOnlyList<string> Apply(PostProcessRequest request, CancellationToken token)
    {
        var outputs = new List<ProtectedFile>();
        using var phase = new PhaseMeasurement("extract.postprocess", output, warn);
        var sources = new List<(Quarantine Item, ProtectedFile Handle, CompressionSourceEntry Entry)>();
        var isolated = new List<Quarantine>();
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
                var item = new Quarantine(input.Source, warn); isolated.Add(item);
                var handle = ProtectedFile.Open(item.Path, false, request.Mode == PostProcessMode.Delete);
                var entry = input.Snapshot.Entries.Single();
                sources.Add((item, handle, entry));
                entry.Metadata.Verify(item.Path);
                if (ExtractionContentProof.Hash(handle.Stream!, token) != entry.Hash)
                    throw new IOException(LocalizationService.Instance.Strings.SafetySourceChanged + " " + input.Source);
            }
            foreach (var handle in outputs.Concat(sources.Select(item => item.Handle))) handle.Validate();
            foreach (var source in sources)
            {
                token.ThrowIfCancellationRequested();
                foreach (var handle in outputs) handle.Validate();
                source.Handle.Validate();
                source.Entry.Metadata.Verify(source.Item.Path);
                if (request.Mode == PostProcessMode.Delete) source.Handle.Delete();
                source.Handle.Dispose();
                if (request.Mode == PostProcessMode.Move)
                {
                    var target = MoveTarget(source.Item.Source, request);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    token.ThrowIfCancellationRequested();
                    File.Move(source.Item.Path, target);
                }
                source.Item.Finished = true;
            }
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
        internal string Source { get; }
        internal string Path { get; }
        internal bool Finished;
        internal Quarantine(string source, Action<string> warn)
        {
            Source = source; _warn = warn;
            _directory = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source)!, ".batchcompress-source-" + Guid.NewGuid().ToString("N"));
            Path = System.IO.Path.Combine(_directory, System.IO.Path.GetFileName(source));
            _registration = new CompressionWorkspaceRegistration(source, _directory, originalSource: source);
            try { ApplicationDataDirectory.CreatePrivate(_directory); File.Move(source, Path); }
            catch { Dispose(); throw; }
        }
        public void Dispose()
        {
            try
            {
                if (!Finished && File.Exists(Path))
                {
                    if (File.Exists(Source) || Directory.Exists(Source)) _warn($"原路径被占用，隔离来源保留：{Path}");
                    else File.Move(Path, Source);
                }
                if (Directory.Exists(_directory) && !Directory.EnumerateFileSystemEntries(_directory).Any()) Directory.Delete(_directory);
            }
            catch (Exception ex) { _warn($"来源归还待重试：{Path}；{ex.Message}"); }
            finally { _registration.Dispose(); }
        }
    }
}
