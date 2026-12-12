using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

// GPT-6, 2026-12-13：压缩、恢复及残片清理共用来源保护，不把输入误当旧输出或备份。
internal sealed class ProtectedCompressionSources
{
    private readonly Source[] _sources;

    public ProtectedCompressionSources(IEnumerable<string> paths) => _sources = paths.Select(path =>
    {
        var full = Path.GetFullPath(path);
        return new Source(full, FileSystemPathIdentity.ResolveBestEffort(full), Directory.Exists(full));
    }).ToArray();

    public string? FindOutputConflict(string outputPath)
    {
        var output = Path.GetFullPath(outputPath);
        var resolved = FileSystemPathIdentity.ResolveBestEffort(output);
        foreach (var source in _sources)
        {
            if (ArchiveVolumeResolver.IsOutputMember(output, source.Path) ||
                ArchiveVolumeResolver.IsOutputMember(resolved, source.Resolved) ||
                source.IsDirectory && (FileSystemPathIdentity.IsSameOrDescendant(output, source.Path, source.Path) ||
                    FileSystemPathIdentity.IsSameOrDescendant(resolved, source.Resolved, source.Resolved)))
                return source.Path;
        }
        return null;
    }

    public void EnsureOutputSafe(string outputPath)
    {
        if (FindOutputConflict(outputPath) is { } source)
            throw new IOException($"压缩输出组与本批次来源冲突，已保留来源：{source}；输出：{outputPath}");
    }

    public void EnsureUnprotected(string path, bool includeDescendants = false)
    {
        var full = Path.GetFullPath(path);
        var resolved = FileSystemPathIdentity.ResolveBestEffort(full);
        foreach (var source in _sources)
        {
            var comparer = FileSystemPathIdentity.GetComparer(source.Path);
            if (comparer.Equals(full, source.Path) || comparer.Equals(resolved, source.Resolved) ||
                includeDescendants && (FileSystemPathIdentity.IsSameOrDescendant(source.Path, full, full) ||
                    FileSystemPathIdentity.IsSameOrDescendant(source.Resolved, resolved, resolved)) ||
                source.IsDirectory && (FileSystemPathIdentity.IsSameOrDescendant(full, source.Path, source.Path) ||
                    FileSystemPathIdentity.IsSameOrDescendant(resolved, source.Resolved, source.Resolved)))
                throw new IOException($"归档恢复或清理目标是本批次来源，操作已停止：{path}");
        }
    }

    private sealed record Source(string Path, string Resolved, bool IsDirectory);
}
