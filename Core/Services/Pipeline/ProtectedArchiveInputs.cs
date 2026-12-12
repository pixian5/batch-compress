using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BatchCompress.Avalonia.Core.Models;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

// GPT-6, 2026-12-12：开始执行前保护整个批次及分卷，提交预检同时比较字面路径与链接解析后的路径。
internal sealed class ProtectedArchiveInputs
{
    private readonly HashSet<string> _paths = new(VolumeAwarePathComparer.Instance);

    public static ProtectedArchiveInputs Collect(IEnumerable<FileEntry> entries, CancellationToken cancellationToken)
    {
        var protection = new ProtectedArchiveInputs();
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(entry.FilePath)) continue;
            protection.Add(entry.FilePath);
            try
            {
                foreach (var path in ArchiveVolumeResolver.Resolve(entry.FilePath).FilesForPostProcessing)
                    protection.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new IOException($"无法确定源归档或分卷的保护范围，批次尚未开始：{entry.FilePath}", ex);
            }
        }
        return protection;
    }

    private void Add(string path)
    {
        var full = Path.GetFullPath(path);
        _paths.Add(full);
        _paths.Add(FileSystemPathIdentity.ResolveBestEffort(full));
    }

    public void Validate(string stagingDirectory, string outputDirectory, CancellationToken cancellationToken)
    {
        var directories = new Stack<(string Source, string Target)>();
        directories.Push((stagingDirectory, outputDirectory));
        while (directories.TryPop(out var directory))
        {
            foreach (var source in Directory.EnumerateFileSystemEntries(directory.Source))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = Path.Combine(directory.Target, Path.GetFileName(source));
                EnsureUnprotected(target);
                var attributes = File.GetAttributes(source);
                if (attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint))
                    directories.Push((source, target));
            }
        }
    }

    public void EnsureUnprotected(string path, bool includeDescendants = false)
    {
        var full = Path.GetFullPath(path);
        var resolved = FileSystemPathIdentity.ResolveBestEffort(full);
        var conflict = _paths.Contains(full) || _paths.Contains(resolved);
        if (!conflict && includeDescendants)
        {
            foreach (var input in _paths)
            {
                if (FileSystemPathIdentity.IsSameOrDescendant(input, full, full) ||
                    FileSystemPathIdentity.IsSameOrDescendant(input, resolved, resolved))
                {
                    conflict = true;
                    break;
                }
            }
        }
        if (conflict)
            throw new IOException($"解压目标与本批次源归档或分卷冲突，来源已保留：{path}");
    }
}
