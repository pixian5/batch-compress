using System;
using System.IO;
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
    internal static string Registry => Path.Combine(ApplicationDataDirectory.ResolveLocalDataRoot(), "BatchCompress", "CompressionWorkspaces");

    internal CompressionWorkspaceRegistration(string output, string workspace, string? temporary = null, string? originalSource = null)
    {
        ApplicationDataDirectory.CreatePrivate(Registry);
        _record = new Registration { Output = Path.GetFullPath(output), Workspace = workspace,
            Temporary = temporary, OriginalSource = originalSource };
        var id = Path.GetFileName(workspace)[Path.GetFileName(workspace).LastIndexOf('-')..];
        _path = Path.Combine(Registry, "workspace" + id + ".json");
        _lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try { Save(); }
        catch { _lease.Dispose(); throw; }
    }

    internal void Preserve() => _preserve = true;

    private void Save()
    {
        using var file = new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        JsonSerializer.Serialize(file, _record);
        file.Flush(true);
    }

    public void Dispose()
    {
        try
        {
            if (!_preserve && !Directory.Exists(_record.Workspace) &&
                (_record.Temporary is null || !Directory.Exists(_record.Temporary))) File.Delete(_path);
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
        string? selectedReference = null, Action? validateSelection = null)
    {
        if (!Directory.Exists(Registry)) return;
        foreach (var registration in Directory.EnumerateFiles(Registry, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            if (selectedReference is not null && !VolumeAwarePathComparer.Instance.Equals(registration, selectedReference)) continue;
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
                    // 归档事务仍需要暂存源判断已发布成员，恢复完成前不能清理它。
                    if (File.Exists(record.Output + CompressionOutputTransaction.JournalSuffix)) continue;
                    protection?.EnsureUnprotected(record.Workspace, includeDescendants: true);
                    if (record.OriginalSource is not null)
                    {
                        var frozen = Path.Combine(record.Workspace, Path.GetFileName(record.OriginalSource));
                        if (File.Exists(frozen) || Directory.Exists(frozen))
                        {
                            if (File.Exists(record.OriginalSource) || Directory.Exists(record.OriginalSource))
                            { warn($"原来源路径已占用，保留冻结来源及登记：{frozen}"); continue; }
                            if (Directory.Exists(frozen)) Directory.Move(frozen, record.OriginalSource);
                            else File.Move(frozen, record.OriginalSource);
                            warn($"已恢复中断后处理的来源：{record.OriginalSource}");
                        }
                        if (Directory.Exists(record.Workspace)) Directory.Delete(record.Workspace, false);
                    }
                    else if (Directory.Exists(record.Workspace)) Directory.Delete(record.Workspace, true);
                    if (record.Temporary is not null)
                    {
                        protection?.EnsureUnprotected(record.Temporary, includeDescendants: true);
                        if (Directory.Exists(record.Temporary)) Directory.Delete(record.Temporary, true);
                    }
                    File.Delete(registration);
                    warn($"已回收无活动租约的压缩工作区：{record.Workspace}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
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
