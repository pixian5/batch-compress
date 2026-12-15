using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using BatchCompress.Avalonia.Core.Services.Pipeline;

namespace BatchCompress.Avalonia.Core.Services;

// 先登记再创建私有目录。活动任务持有租约，恢复只回收登记且已退出的任务。
internal sealed class CompressionWorkspaceRegistration : IDisposable
{
    private readonly string _path;
    private readonly WorkspaceLease _lease;
    private readonly Registration _record;
    private bool _preserve;
    private bool _disposed;
    internal static string Registry => Path.Combine(ApplicationDataDirectory.ResolveLocalDataRoot(), "BatchCompress", "CompressionWorkspaces");

    internal CompressionWorkspaceRegistration(string output, string workspace, string? temporary = null, string? originalSource = null)
    {
        ApplicationDataDirectory.CreatePrivate(Registry);
        _record = new Registration { Output = Path.GetFullPath(output), Workspace = workspace,
            Temporary = temporary, OriginalSource = originalSource };
        var name = Path.GetFileName(workspace);
        _path = Path.Combine(Registry, "workspace" + name[name.LastIndexOf('-')..] + ".json");
        _lease = new WorkspaceLease(_path, create: true);
        try
        {
            using var file = new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(file, _record);
            file.Flush(true);
        }
        catch
        {
            _lease.Dispose();
            throw;
        }
    }

    internal void Preserve() => _preserve = true;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (!_preserve && !Directory.Exists(_record.Workspace) &&
                (_record.Temporary is null || !Directory.Exists(_record.Temporary))) File.Delete(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 保留登记供下次安全重试。 */ }
        finally { _lease.Dispose(); }
    }

    internal static void Recover(string output, Action<string> warn, ProtectedCompressionSources? protection, CancellationToken token,
        string? selectedReference = null, Action? validateSelection = null)
    {
        if (!Directory.Exists(Registry)) return;
        // 手动恢复只处理用户选中的登记，不顺带修改其他工作区。
        if (selectedReference is null)
        {
            // 空租约只清理锁文件，异步执行不耽误本次工作区恢复和归档任务。
            _ = WorkspaceLease.SweepOnce(Registry, warn, token);
        }
        foreach (var registration in Directory.EnumerateFiles(Registry, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            if (selectedReference is not null && !VolumeAwarePathComparer.Instance.Equals(registration, selectedReference)) continue;
            WorkspaceLease lease;
            try { lease = new WorkspaceLease(registration, create: false, token); }
            catch (IOException) { continue; }
            using (lease)
            {
                validateSelection?.Invoke();
                try
                {
                    if (!File.Exists(registration)) continue;
                    var record = ReadValid(registration);
                    if (!VolumeAwarePathComparer.Instance.Equals(record.Output, Path.GetFullPath(output))) continue;
                    // 归档事务仍需要暂存源判断已发布成员，恢复完成前不能清理它。
                    if (File.Exists(record.Output + CompressionOutputTransaction.JournalSuffix)) continue;
                    protection?.EnsureUnprotected(record.Workspace, includeDescendants: true);
                    if (record.OriginalSource is not null)
                    {
                        var isolated = Path.Combine(record.Workspace, Path.GetFileName(record.OriginalSource));
                        // 仅兼容尚未逐项删除的旧版同卷隔离记录，不覆盖已存在的路径。
                        if (Directory.Exists(isolated)) Directory.Move(isolated, record.OriginalSource);
                        else if (File.Exists(isolated)) File.Move(isolated, record.OriginalSource);
                        if (Directory.Exists(record.Workspace)) Directory.Delete(record.Workspace, false);
                    }
                    else if (Directory.Exists(record.Workspace)) FileTree.DeleteTree(record.Workspace);
                    if (record.Temporary is not null)
                    {
                        protection?.EnsureUnprotected(record.Temporary, includeDescendants: true);
                        if (Directory.Exists(record.Temporary)) FileTree.DeleteTree(record.Temporary);
                    }
                    File.Delete(registration);
                    warn($"已回收无活动租约的压缩工作区：{record.Workspace}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
                { warn($"工作区恢复保留登记等待重试：{registration}；{ex.Message}"); }
            }
        }
    }

    internal static Registration ReadValid(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var data = document.RootElement;
        var record = data.Deserialize<Registration>();
        if (record is null || !Valid(record) || Path.GetFileName(path) !=
            "workspace-" + Path.GetFileName(record.Workspace).Split('-')[^1] + ".json" ||
            record.OriginalSource is not null && !Path.IsPathFullyQualified(record.OriginalSource))
            throw new IOException($"工作区登记无效，保留待检查：{path}");
        // 旧版有未完成的来源恢复时只提示，不能把原件或关联暂存文件当成可清理数据。
        bool HasValue(string key) => data.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null;
        if (HasValue("RecoverySnapshot") || HasValue("RecoveryDigest") || HasValue("VolumeGroup") ||
            data.TryGetProperty("RecoveryPreserveFullData", out var full) && full.ValueKind == JsonValueKind.True ||
            record.OriginalSource is null && Directory.Exists(Path.Combine(record.Workspace, "inputs")) ||
            Directory.Exists(record.Workspace) && Directory.EnumerateFileSystemEntries(record.Workspace, "*.pending").Any())
            throw new IOException($"旧版来源恢复尚未完成，已保留登记和现场，请用原版本处理：{record.Workspace}");
        return record;
    }

    private static bool Valid(Registration record)
    {
        if (!Path.IsPathFullyQualified(record.Output) || !SafeDirectory(record.Workspace,
                record.OriginalSource is null ? ".batchcompress-update-" : ".batchcompress-source-")) return false;
        var expectedParent = Path.GetDirectoryName(record.OriginalSource ?? record.Output);
        if (expectedParent is null || !VolumeAwarePathComparer.Instance.Equals(expectedParent, Path.GetDirectoryName(record.Workspace))) return false;
        return record.Temporary is null || SafeDirectory(record.Temporary, ".batchcompress-temp-");
    }

    private static bool SafeDirectory(string directory, string prefix)
    {
        if (!Path.IsPathFullyQualified(directory)) return false;
        var name = Path.GetFileName(directory);
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..], "N", out _)) return false;
        if (!VolumeAwarePathComparer.Instance.Equals(FileSystemPathIdentity.ResolveBestEffort(directory), directory)) return false;
        return !Directory.Exists(directory) || !File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint);
    }

    internal sealed class Registration
    {
        public string Output { get; set; } = "";
        public string Workspace { get; set; } = "";
        public string? Temporary { get; set; }
        public string? OriginalSource { get; set; }
    }
}
