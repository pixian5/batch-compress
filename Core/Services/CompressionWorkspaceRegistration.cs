using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using BatchCompress.Avalonia.Core.Services.Pipeline;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：先登记再创建私有目录，活动任务持有租约；恢复只回收登记且已退出的任务。
internal sealed class CompressionWorkspaceRegistration : IDisposable
{
    private readonly string _path;
    private readonly FileStream _lease;
    private readonly Registration _record;
    private bool _preserve;
    private bool _disposed;
    internal static string Registry => Path.Combine(ApplicationDataDirectory.ResolveLocalDataRoot(), "BatchCompress", "CompressionWorkspaces");

    internal CompressionWorkspaceRegistration(string output, string workspace, string? temporary = null, string? originalSource = null,
        CompressionSourceSnapshot? recoverySnapshot = null, Guid? volumeGroup = null)
    {
        ApplicationDataDirectory.CreatePrivate(Registry);
        _record = new Registration { Output = Path.GetFullPath(output), Workspace = workspace,
            Temporary = temporary, OriginalSource = originalSource, RecoverySnapshot = recoverySnapshot?.Path, VolumeGroup = volumeGroup,
            RecoveryPreserveFullData = recoverySnapshot?.Entries[0].FullData is not null,
            RecoveryDigest = recoverySnapshot is null ? null : SourceRecovery.Digest(recoverySnapshot.Entries) };
        _path = RegistrationPath(workspace);
        _lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var saved = false;
        try
        {
            Save();
            saved = true;
            // 在隔离来源前持久标记依赖。登记损坏时也不能把唯一可用的冻结副本当成垃圾。
            if (Dependency(_record) is { } marker)
            {
                using var file = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                file.Flush(true);
            }
        }
        catch
        {
            // 不删除创建前就存在的同名记录，也不触碰无法确认归属的依赖标记。
            try { if (saved) File.Delete(_path); }
            finally { _lease.Dispose(); }
            throw;
        }
    }

    internal void Preserve() => _preserve = true;
    internal Registration Record => _record;

    private static string RegistrationPath(string workspace)
    {
        var name = Path.GetFileName(workspace);
        return Path.Combine(Registry, "workspace" + name[name.LastIndexOf('-')..] + ".json");
    }

    private static string[] InterruptedCopyRegistrations(string isolated)
    {
        // 按本条隔离目录的直接子项定位候选登记。多卷恢复不用为每一卷再扫描全部任务。
        var parent = Path.GetDirectoryName(isolated)!;
        const string prefix = ".batchcompress-update-";
        if (!Directory.Exists(parent)) return [];
        return Directory.EnumerateDirectories(parent, prefix + "*")
            .Where(path => !VolumeAwarePathComparer.Instance.Equals(path, isolated) &&
                Guid.TryParseExact(Path.GetFileName(path)[prefix.Length..], "N", out _))
            .Select(RegistrationPath).ToArray();
    }

    private static string SnapshotWorkspace(string snapshot) => Path.GetDirectoryName(Path.GetDirectoryName(snapshot)!)!;

    private static string? Dependency(Registration record) => record.RecoverySnapshot is null ? null :
        Path.Combine(SnapshotWorkspace(record.RecoverySnapshot), Path.GetFileName(record.Workspace) + ".pending");

    private static string CommitPath(string snapshot, Guid group) =>
        Path.Combine(SnapshotWorkspace(snapshot), $".batchcompress-group-{group:N}.committed");

    internal static void CommitVolumeGroup(string snapshot, Guid group)
    {
        // 所有卷都完成后只发布一次组标记。逐条撤销登记时退出也不会只恢复一部分卷。
        var marker = CommitPath(snapshot, group);
        using (var file = new FileStream(marker + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            file.Flush(true);
        File.Move(marker + ".tmp", marker);
    }

    internal static bool HasRecoveryDependents(string workspace) => Directory.Exists(workspace) &&
        Directory.EnumerateFiles(workspace, ".batchcompress-source-*.pending").Any();

    private static void Complete(string registration, Registration record)
    {
        if (Dependency(record) is { } marker && Directory.Exists(Path.GetDirectoryName(marker))) File.Delete(marker);
        File.Delete(registration);
    }

    private void Save()
    {
        using var file = new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        JsonSerializer.Serialize(file, _record);
        file.Flush(true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (!_preserve && !Directory.Exists(_record.Workspace) &&
                (_record.Temporary is null || !Directory.Exists(_record.Temporary))) Complete(_path, _record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 保留登记供下次安全重试。 */ }
        finally
        {
            _lease.Dispose();
            // Windows仍有持有者时删除会失败，不能误删另一任务的租约；Unix保持既有保留规则。
            if (OperatingSystem.IsWindows()) try { File.Delete(_path + ".lock"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void Recover(string output, Action<string> warn, ProtectedCompressionSources? protection, CancellationToken token,
        string? selectedReference = null, Action? validateSelection = null, bool stagingOnly = false)
    {
        if (!Directory.Exists(Registry)) return;
        IEnumerable<string> registrations = stagingOnly ? InterruptedCopyRegistrations(output) : Directory.EnumerateFiles(Registry, "*.json")
            .Where(path => selectedReference is null || VolumeAwarePathComparer.Instance.Equals(path, selectedReference))
            .OrderByDescending(IsSourceRecovery);
        foreach (var registration in registrations)
        {
            token.ThrowIfCancellationRequested();
            // 前一条来源记录可能已回收本次枚举中的复制暂存登记，避免重新创建空租约。
            if (!File.Exists(registration)) continue;
            FileStream lease;
            try { lease = new FileStream(registration + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { continue; }
            using (lease)
            {
                validateSelection?.Invoke();
                try
                {
                    if (!File.Exists(registration)) continue;
                    var record = ReadValid(registration);
                    if (!VolumeAwarePathComparer.Instance.Equals(record.Output, Path.GetFullPath(output))) continue;
                    if (stagingOnly && (record.OriginalSource is not null || record.Temporary is not null ||
                        VolumeAwarePathComparer.Instance.Equals(record.Workspace, output))) continue;
                    // 归档事务仍需要暂存源判断已发布成员，恢复完成前不能清理它。
                    if (File.Exists(record.Output + CompressionOutputTransaction.JournalSuffix)) continue;
                    if (record.OriginalSource is null && HasRecoveryDependents(record.Workspace))
                    { warn($"工作区仍被来源恢复记录引用，暂缓清理：{record.Workspace}"); continue; }
                    protection?.EnsureUnprotected(record.Workspace, includeDescendants: true);
                    if (record.OriginalSource is not null)
                    {
                        var isolated = Path.Combine(record.Workspace, Path.GetFileName(record.OriginalSource));
                        if (record.RecoverySnapshot is not null)
                        {
                            protection?.EnsureUnprotected(record.RecoverySnapshot, includeDescendants: true);
                            if (record.VolumeGroup is { } group && SourceRecovery.Exists(CommitPath(record.RecoverySnapshot, group)))
                                warn($"分卷后处理已整组提交，仅清理空隔离区：{record.Workspace}");
                            else
                            {
                                // 进程可能在写入暂存文件时退出。仅回收以本条隔离路径为目标的已登记私有目录，
                                // 不按名称递归删除隔离区，不触碰活动租约或外部新增内容。
                                Recover(isolated, warn, protection, token, stagingOnly: true);
                                SourceRecovery.Restore(record, warn, token);
                            }
                        }
                        else if (SourceRecovery.Exists(isolated))
                        {
                            // 没有逐项删除的旧记录只尝试同卷归还，不覆盖后来创建的来源。
                            if (Directory.Exists(isolated)) Directory.Move(isolated, record.OriginalSource);
                            else File.Move(isolated, record.OriginalSource);
                            warn($"已恢复中断后处理的来源：{record.OriginalSource}");
                        }
                        if (Directory.Exists(record.Workspace)) Directory.Delete(record.Workspace, false);
                    }
                    else if (Directory.Exists(record.Workspace)) CompressionSourceSnapshot.DeleteTree(record.Workspace);
                    if (record.Temporary is not null)
                    {
                        protection?.EnsureUnprotected(record.Temporary, includeDescendants: true);
                        if (Directory.Exists(record.Temporary)) CompressionSourceSnapshot.DeleteTree(record.Temporary);
                    }
                    Complete(registration, record);
                    warn($"已回收无活动租约的压缩工作区：{record.Workspace}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
                { warn($"工作区恢复保留登记等待重试：{registration}；{ex.Message}"); }
            }
            if (OperatingSystem.IsWindows() && !File.Exists(registration))
                try { File.Delete(registration + ".lock"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static Registration ReadValid(string path)
    {
        var record = JsonSerializer.Deserialize<Registration>(File.ReadAllText(path));
        if (record is null || !Valid(record) || Path.GetFileName(path) !=
            "workspace-" + Path.GetFileName(record.Workspace).Split('-')[^1] + ".json" ||
            record.OriginalSource is not null && !Path.IsPathFullyQualified(record.OriginalSource))
            throw new IOException($"工作区登记无效，保留待检查：{path}");
        return record;
    }

    private static bool Valid(Registration record)
    {
        if (!Path.IsPathFullyQualified(record.Output) || !SafeDirectory(record.Workspace,
                record.OriginalSource is null ? ".batchcompress-update-" : ".batchcompress-source-")) return false;
        var expectedParent = Path.GetDirectoryName(record.OriginalSource ?? record.Output);
        if (expectedParent is null || !VolumeAwarePathComparer.Instance.Equals(expectedParent, Path.GetDirectoryName(record.Workspace))) return false;
        if (record.RecoverySnapshot is not null)
        {
            if (record.OriginalSource is null || record.RecoveryDigest is not { Length: 64 } ||
                !record.RecoveryDigest.All(Uri.IsHexDigit) || !Path.IsPathFullyQualified(record.RecoverySnapshot) ||
                Path.GetFullPath(record.RecoverySnapshot) != record.RecoverySnapshot ||
                !VolumeAwarePathComparer.Instance.Equals(Path.GetFileName(record.RecoverySnapshot), Path.GetFileName(record.OriginalSource)))
                return false;
            var inputs = Path.GetDirectoryName(record.RecoverySnapshot);
            var backupWorkspace = inputs is null ? null : Path.GetDirectoryName(inputs);
            if (inputs is null || backupWorkspace is null || Path.GetFileName(inputs) != "inputs" ||
                !SafeDirectory(backupWorkspace, ".batchcompress-update-") ||
                !VolumeAwarePathComparer.Instance.Equals(Path.GetDirectoryName(backupWorkspace), Path.GetDirectoryName(record.Output)) ||
                !VolumeAwarePathComparer.Instance.Equals(FileSystemPathIdentity.ResolveBestEffort(inputs), inputs) ||
                !FileSystemPathIdentity.IsStrictDescendant(record.RecoverySnapshot, backupWorkspace, backupWorkspace))
                return false;
        }
        else if (record.RecoveryPreserveFullData || record.RecoveryDigest is not null || record.VolumeGroup is not null) return false;
        return record.Temporary is null || SafeDirectory(record.Temporary, ".batchcompress-temp-");
    }

    private static bool IsSourceRecovery(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(nameof(Registration.OriginalSource), out var value) &&
                value.ValueKind == JsonValueKind.String;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return false; }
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
        public string? RecoverySnapshot { get; set; }
        public string? RecoveryDigest { get; set; }
        public Guid? VolumeGroup { get; set; }
        public bool RecoveryPreserveFullData { get; set; }
    }
}
