using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

// GPT-6：路径身份仅在一次预检内缓存；执行时重新核实，避免把文件系统变化永久缓存。
internal sealed class CompressionPathCache(CancellationToken token = default)
{
    private readonly Dictionary<string, string> _resolved = new(StringComparer.Ordinal);

    public string Resolve(string path)
    {
        token.ThrowIfCancellationRequested();
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (_resolved.TryGetValue(full, out var known)) return known;
        var parent = Path.GetDirectoryName(full);
        var candidate = parent is null ? full : Path.Combine(Resolve(parent), Path.GetFileName(full));
        try
        {
            var attributes = File.GetAttributes(candidate);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                FileSystemInfo entry = attributes.HasFlag(FileAttributes.Directory)
                    ? new DirectoryInfo(candidate) : new FileInfo(candidate);
                candidate = entry.ResolveLinkTarget(true)?.FullName ?? candidate;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        return _resolved[full] = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
    }
}

// 按父目录和名称前缀索引来源/输出族，避免每个输出都扫描全部来源并查询磁盘。
internal sealed class CompressionPathIndex
{
    internal sealed record Entry(string Path, string Owner, bool IsDirectory);
    private readonly Dictionary<string, List<Entry>> _byDirectory = new(VolumeAwarePathComparer.Instance);
    private readonly Dictionary<string, Entry> _exact = new(VolumeAwarePathComparer.Instance);
    private readonly Dictionary<string, Entry> _directories = new(VolumeAwarePathComparer.Instance);

    public CompressionPathIndex(IEnumerable<Entry> entries, CancellationToken token = default)
    {
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            _exact.TryAdd(entry.Path, entry);
            if (entry.IsDirectory) _directories.TryAdd(entry.Path, entry);
            var parent = Path.GetDirectoryName(entry.Path);
            if (parent is null) continue;
            if (!_byDirectory.TryGetValue(parent, out var group)) _byDirectory[parent] = group = [];
            group.Add(entry);
        }
        foreach (var group in _byDirectory.Values)
            group.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a.Path), Path.GetFileName(b.Path)));
    }

    public Entry? Exact(string path) => _exact.GetValueOrDefault(path);

    public Entry? ContainingDirectory(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if (_directories.TryGetValue(current, out var entry)) return entry;
        return null;
    }

    public IEnumerable<Entry> OutputCandidates(string output)
    {
        var directory = Path.GetDirectoryName(output);
        if (directory is null || !_byDirectory.TryGetValue(directory, out var group)) yield break;
        var extension = Path.GetExtension(output);
        var prefix = extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(output) : Path.GetFileName(output);
        var start = 0;
        var end = group.Count;
        while (start < end)
        {
            var middle = start + (end - start) / 2;
            if (StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(group[middle].Path), prefix) < 0) start = middle + 1;
            else end = middle;
        }
        for (var index = start; index < group.Count; index++)
        {
            if (!Path.GetFileName(group[index].Path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) yield break;
            yield return group[index];
        }
    }

    public bool ContainsDescendant(string parent) =>
        _exact.Keys.Any(path => FileSystemPathIdentity.IsSameOrDescendant(path, parent, parent));
}
