using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

// GPT-6, 2026-12-13：压缩、恢复及残片清理共用来源保护，不把输入误当旧输出或备份。
internal sealed class ProtectedCompressionSources
{
    private readonly CompressionPathIndex _lexical;
    private readonly CompressionPathIndex _resolved;

    public ProtectedCompressionSources(IEnumerable<string> paths, CompressionPathCache? cache = null,
        CancellationToken token = default)
    {
        cache ??= new CompressionPathCache(token);
        var sources = paths.Select(path =>
        {
            token.ThrowIfCancellationRequested();
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return (Path: full, Resolved: cache.Resolve(full), IsDirectory: Directory.Exists(full));
        }).ToArray();
        _lexical = new CompressionPathIndex(sources.Select(source =>
            new CompressionPathIndex.Entry(source.Path, source.Path, source.IsDirectory)), token);
        _resolved = new CompressionPathIndex(sources.Select(source =>
            new CompressionPathIndex.Entry(source.Resolved, source.Path, source.IsDirectory)), token);
    }

    public string? FindOutputConflict(string outputPath, CompressionPathCache? cache = null)
    {
        var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputPath));
        var resolved = (cache ?? new CompressionPathCache()).Resolve(output);
        return Find(_lexical, output) ?? Find(_resolved, resolved);
    }

    private static string? Find(CompressionPathIndex index, string output) =>
        index.ContainingDirectory(output)?.Owner ?? index.OutputCandidates(output)
            .FirstOrDefault(source => ArchiveVolumeResolver.IsOutputMember(output, source.Path))?.Owner;

    public void EnsureOutputSafe(string outputPath)
    {
        if (FindOutputConflict(outputPath) is { } source)
            throw new IOException($"压缩输出组与本批次来源冲突，已保留来源：{source}；输出：{outputPath}");
    }

    public void EnsureUnprotected(string path, bool includeDescendants = false)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var resolved = new CompressionPathCache().Resolve(full);
        if (_lexical.Exact(full) is not null || _resolved.Exact(resolved) is not null ||
            _lexical.ContainingDirectory(full) is not null || _resolved.ContainingDirectory(resolved) is not null ||
            includeDescendants && (_lexical.ContainsDescendant(full) || _resolved.ContainsDescendant(resolved)))
            throw new IOException($"归档恢复或清理目标是本批次来源，操作已停止：{path}");
    }
}
