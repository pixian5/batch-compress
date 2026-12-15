using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace BatchCompress.Avalonia.Core.Services.Pipeline;

// GPT-6, 2026-12-12：操作意图先落盘，进程退出后只读取完整记录。
internal sealed class ExtractionRecoveryJournal : IDisposable
{
    internal const string WorkspacePrefix = ".batchcompress-extract-";
    private const string JournalName = "recovery.jsonl";
    private const string HeaderKind = "extract-v1";
    private const string CommitName = "committed";
    private readonly string _workspace;
    private readonly FileStream _stream;

    public ExtractionRecoveryJournal(string workspace, string output)
    {
        _workspace = workspace;
        _stream = new FileStream(Path.Combine(workspace, JournalName), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        try { Append(new Entry(HeaderKind, output)); }
        catch { _stream.Dispose(); throw; }
    }

    public void Append(Entry entry)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(entry);
        _stream.Write(bytes);
        _stream.WriteByte((byte)'\n');
        _stream.Flush(flushToDisk: true);
    }

    public void Dispose() => _stream.Dispose();

    public void MarkCommitted()
    {
        var pending = Path.Combine(_workspace, "committing");
        using (var marker = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            marker.WriteByte(1);
            marker.Flush(flushToDisk: true);
        }
        // 只认原子重命名后的标记，写标记失败时仍可按未提交恢复。
        File.Move(pending, Path.Combine(_workspace, CommitName));
    }

    // GPT-6, 2026-12-12：提交和恢复共用进程间锁。等待后由同一线程同步持有和释放。
    internal static Mutex Lock(CancellationToken cancellationToken)
    {
        var mutex = new Mutex(false, "BatchCompress.ExtractionCommit.v1");
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (mutex.WaitOne(100)) return mutex;
            }
        }
        catch (AbandonedMutexException)
        {
            return mutex;
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    internal static string DefaultRegistryDirectory()
    {
        var data = ApplicationDataDirectory.ResolveLocalDataRoot();
        return Path.Combine(data, "BatchCompress", "ExtractionRecovery");
    }

    // 恢复只信任应用登记过的事务，不能把归档解压出的普通文件当作事务记录。
    internal static string Register(string registry, string workspace, string output)
    {
        ApplicationDataDirectory.CreatePrivate(registry);
        var registration = Path.Combine(registry, Path.GetFileName(workspace) + ".json");
        var temporary = registration + ".tmp";
        var scope = registration + ".scope";
        try
        {
            using (var stream = new FileStream(scope + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, output);
                stream.Flush(flushToDisk: true);
            }
            File.Move(scope + ".tmp", scope);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new Registration(workspace, output));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, registration);
            return registration;
        }
        finally
        {
            File.Delete(temporary);
            File.Delete(scope + ".tmp");
            if (!File.Exists(registration)) File.Delete(scope);
        }
    }

    internal static IEnumerable<Pending> Find(string registry, string output, Action<string> warn)
    {
        if (!Directory.Exists(registry)) yield break;
        foreach (var scope in Directory.GetFiles(registry, WorkspacePrefix + "*.json.scope"))
        {
            var reference = scope[..^".scope".Length];
            if (!File.Exists(reference))
                HandleInvalidRegistration(reference, output, warn, new IOException("恢复登记缺失，关联范围仍存在"));
        }
        foreach (var reference in Directory.GetFiles(registry, WorkspacePrefix + "*.json"))
        {
            Registration? item;
            try
            {
                item = JsonSerializer.Deserialize<Registration>(File.ReadAllText(reference));
                if (item is null || !Path.IsPathFullyQualified(item.Output) || !Path.IsPathFullyQualified(item.Workspace))
                    throw new JsonException("缺少有效的输出和暂存路径");
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                HandleInvalidRegistration(reference, output, warn, ex);
                continue;
            }
            if (!FileSystemPathIdentity.IsSameOrDescendant(output, item.Output, item.Output) &&
                !FileSystemPathIdentity.IsSameOrDescendant(item.Output, output, output))
                continue;

            yield return ReadPending(reference);
        }
    }

    // GPT-6：列表和执行共用同一只读解析，不能由管理界面另猜字段是否合法。
    internal static Pending ReadPending(string reference)
    {
            var item = JsonSerializer.Deserialize<Registration>(File.ReadAllText(reference));
            if (item is null || !Path.IsPathFullyQualified(item.Output) || !Path.IsPathFullyQualified(item.Workspace))
                throw new IOException($"解压恢复登记无效：{reference}");
            var workspace = item.Workspace;
            var name = Path.GetFileName(workspace);
            var parent = Path.GetDirectoryName(workspace);
            if (name is null || !name.StartsWith(WorkspacePrefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name[WorkspacePrefix.Length..], "N", out _) ||
                Path.GetFileName(reference) != name + ".json" ||
                !Path.IsPathFullyQualified(workspace) || Path.GetFullPath(workspace) != workspace ||
                parent is null || !FileSystemPathIdentity.IsSameOrDescendant(item.Output, parent, parent) ||
                !FileSystemPathIdentity.GetComparer(parent).Equals(FileSystemPathIdentity.ResolveBestEffort(parent), parent))
                throw new IOException($"解压恢复登记路径无效：{reference}");
            if (Directory.Exists(workspace + ".cleanup") && !Directory.Exists(workspace))
            {
                return new Pending(workspace, item.Output, reference, [], true);
            }

            var journal = Path.Combine(workspace, JournalName);
            if (File.GetAttributes(workspace).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(journal).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"解压恢复记录路径已变更：{journal}");
            var content = File.ReadAllText(journal, Encoding.UTF8);
            var newline = content.IndexOf('\n');
            if (newline < 0 || JsonSerializer.Deserialize<Entry>(content.AsSpan(0, newline)) is not { Kind: HeaderKind } first ||
                first.Target != item.Output)
                throw new IOException($"解压恢复记录头部无效：{journal}");

            var entries = new List<Entry>();
            var offset = newline + 1;
            while ((newline = content.IndexOf('\n', offset)) >= 0)
            {
                var entry = JsonSerializer.Deserialize<Entry>(content.AsSpan(offset, newline - offset))
                    ?? throw new IOException($"解压恢复记录无效：{journal}");
                entries.Add(entry);
                offset = newline + 1;
            }

            var marker = Path.Combine(workspace, CommitName);
            var committed = File.Exists(marker) && !File.GetAttributes(marker).HasFlag(FileAttributes.ReparsePoint);
            var pending = new Pending(workspace, item.Output, reference, entries, committed);
            ExtractionOutputTransaction.ValidatePending(pending);
            return pending;
    }

    internal static bool IsCommitActive()
    {
        using var mutex = new Mutex(false, "BatchCompress.ExtractionCommit.v1");
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
            return !acquired;
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }

    private static void HandleInvalidRegistration(string reference, string output, Action<string> warn, Exception error)
    {
        string? scope = null;
        try
        {
            if (File.Exists(reference + ".scope"))
                scope = JsonSerializer.Deserialize<string>(File.ReadAllText(reference + ".scope"));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            warn($"读取恢复登记范围失败：{reference}.scope。{ex.Message}");
        }

        if (!string.IsNullOrWhiteSpace(scope) && Path.IsPathFullyQualified(scope))
        {
            if (FileSystemPathIdentity.IsSameOrDescendant(output, scope, scope) ||
                FileSystemPathIdentity.IsSameOrDescendant(scope, output, output))
                throw new IOException($"当前输出目录的恢复登记损坏，备份已保留，请检查：{reference}", error);
            warn($"其他目录的恢复登记损坏，已保留待检查：{reference}。{error.Message}");
            return;
        }

        // 无法确定关联目录的旧登记独立隔离，保留原文和所有暂存副本供排查。
        var isolated = reference + ".invalid-" + Guid.NewGuid().ToString("N");
        try { File.Move(reference, isolated); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn($"恢复登记损坏且无法隔离，已跳过该条登记：{reference}。{ex.Message}");
            return;
        }
        warn($"恢复登记损坏，已隔离为 {isolated}。暂存备份保留。{error.Message}");
    }

    private sealed record Registration(string Workspace, string Output);
    internal sealed record Entry(string Kind, string? Target = null, string? Source = null, string? Backup = null,
        LinuxStagedDirectory.DirectoryIdentity? ReadOnlyDirectory = null);
    internal sealed record Pending(string Workspace, string Output, string Reference, IReadOnlyList<Entry> Entries, bool Committed);
}
