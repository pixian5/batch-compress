using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

// GPT-6, 2026-12-13：更新只改私有副本，失败、取消或进程退出不会改变现有归档字节。
internal sealed class CompressionUpdateWorkspace : IDisposable
{
    private readonly string _directory;
    private readonly Action<string> _warn;
    private readonly string? _temporaryDirectory;
    private bool _preserve;
    private bool _disposed;
    private readonly CompressionWorkspaceRegistration _registration;
    public string OutputPath { get; }
    public string TemporaryDirectory => _temporaryDirectory ?? _directory;

    public CompressionUpdateWorkspace(string outputPath, Action<string> warn, string? temporaryRoot = null)
    {
        _warn = warn;
        var parent = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        _directory = Path.Combine(parent, ".batchcompress-update-" + Guid.NewGuid().ToString("N"));
        OutputPath = Path.Combine(_directory, Path.GetFileName(outputPath));
        if (!string.IsNullOrWhiteSpace(temporaryRoot) && !VolumeAwarePathComparer.Instance.Equals(Path.GetFullPath(temporaryRoot), parent))
            _temporaryDirectory = Path.Combine(Path.GetFullPath(temporaryRoot), ".batchcompress-temp-" + Guid.NewGuid().ToString("N"));
        _registration = new CompressionWorkspaceRegistration(outputPath, _directory, _temporaryDirectory);
        try
        {
            ApplicationDataDirectory.CreatePrivate(_directory);
            if (_temporaryDirectory is not null) ApplicationDataDirectory.CreatePrivate(_temporaryDirectory);
        }
        catch { Dispose(); throw; }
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

    public Task PublishAsync(string destination, CompressionOutputTransaction transaction,
        ProtectedCompressionSources? protection, CancellationToken token)
    {
        var files = ArchiveVolumeResolver.ResolveOutputFiles(OutputPath);
        if (files.Count == 0) throw new IOException("归档工具报告成功但没有生成结果，来源及原包已保留。");
        // GPT-6：先确定发布成员，再备份旧组。旧卷退休和新卷发布共用持久事务。
        var originals = ArchiveVolumeResolver.ResolveOutputFiles(destination);
        foreach (var path in originals) protection?.EnsureUnprotected(path);
        foreach (var path in files)
        {
            protection?.EnsureUnprotected(Path.Combine(Path.GetDirectoryName(destination)!, Path.GetFileName(path)));
            if (Directory.Exists(Path.Combine(Path.GetDirectoryName(destination)!, Path.GetFileName(path))))
                throw new IOException($"归档发布目标是目录，来源及原包已保留：{Path.GetFileName(path)}");
        }
        try
        {
            transaction.Begin(originals, files.Select(path => Path.GetFileName(path)), _directory);
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetFileName(file));
                File.Move(file, target);
            }
            token.ThrowIfCancellationRequested();
            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); }
            catch { _preserve = true; throw; }
            throw;
        }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_temporaryDirectory is not null) Cleanup(_temporaryDirectory);
            if (CompressionWorkspaceRegistration.HasRecoveryDependents(_directory))
            {
                _preserve = true;
                _registration.Preserve();
                _warn($"来源恢复记录仍依赖冻结副本，暂存目录保留待恢复：{_directory}");
                return;
            }
            if (_preserve) { _registration.Preserve(); return; }
            Cleanup(_directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _registration.Preserve();
            _warn($"无法核实来源恢复依赖，已保留工作区：{_directory}。{ex.Message}");
        }
        finally { _registration.Dispose(); }
    }

    private void Cleanup(string directory)
    {
        try { CompressionSourceSnapshot.DeleteTree(directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _warn($"清理归档任务私有目录失败，保留目录供排查：{directory}。{ex.Message}");
        }
    }
}
