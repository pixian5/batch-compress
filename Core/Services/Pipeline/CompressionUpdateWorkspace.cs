using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Core.Interfaces;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

// GPT-6, 2026-12-13：更新只改私有副本，失败、取消或进程退出不会改变现有归档字节。
internal sealed class CompressionUpdateWorkspace : IDisposable
{
    private readonly string _directory;
    private readonly Action<string> _warn;
    public string OutputPath { get; }

    public CompressionUpdateWorkspace(string outputPath, Action<string> warn)
    {
        _warn = warn;
        var parent = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        _directory = Path.Combine(parent, ".batchcompress-update-" + Guid.NewGuid().ToString("N"));
        ApplicationDataDirectory.CreatePrivate(_directory);
        OutputPath = Path.Combine(_directory, Path.GetFileName(outputPath));
    }

    public async Task CopyInputsAsync(IEnumerable<string> originals, CancellationToken token)
    {
        foreach (var original in originals)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(_directory, Path.GetFileName(original));
            await using var source = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (var copy = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(copy, token).ConfigureAwait(false);
                await copy.FlushAsync(token).ConfigureAwait(false);
                copy.Flush(flushToDisk: true);
            }
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(original));
        }
    }

    public async Task PublishAsync(string destination, ProtectedCompressionSources? protection, CancellationToken token)
    {
        using var transaction = new ExtractionOutputTransaction(Path.GetDirectoryName(destination)!, _warn,
            protectedCompressionSources: protection);
        var files = ArchiveVolumeResolver.ResolveOutputFiles(OutputPath);
        if (files.Count == 0) throw new IOException("归档工具报告更新成功但没有生成结果，原包已保留。");
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetFileName(file));
            protection?.EnsureUnprotected(target);
            File.Move(file, Path.Combine(transaction.StagingDirectory, Path.GetFileName(file)));
        }
        await transaction.CommitAsync(ExistingFileMode.Overwrite, false, token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _warn($"清理归档更新副本失败，原包未受影响：{_directory}。{ex.Message}");
        }
    }
}
