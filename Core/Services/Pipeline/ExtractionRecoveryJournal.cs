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
        var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(data)) throw new IOException("找不到本机应用数据目录，无法登记解压恢复记录。");
        return Path.Combine(data, "BatchCompress", "ExtractionRecovery");
    }

    // 恢复只信任应用登记过的事务，不能把归档解压出的普通文件当作事务记录。
    internal static string Register(string registry, string workspace, string output)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(registry);
        else Directory.CreateDirectory(registry, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var registration = Path.Combine(registry, Path.GetFileName(workspace) + ".json");
        var temporary = registration + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new Registration(workspace, output));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, registration);
            return registration;
        }
        finally { File.Delete(temporary); }
    }

    internal static IEnumerable<Pending> Find(string registry, string output)
    {
        if (!Directory.Exists(registry)) yield break;
        foreach (var reference in Directory.GetFiles(registry, WorkspacePrefix + "*.json"))
        {
            var item = JsonSerializer.Deserialize<Registration>(File.ReadAllText(reference))
                ?? throw new IOException($"解压恢复登记无效：{reference}");
            if (!FileSystemPathIdentity.IsSameOrDescendant(output, item.Output, item.Output) &&
                !FileSystemPathIdentity.IsSameOrDescendant(item.Output, output, output))
                continue;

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
                yield return new Pending(workspace, item.Output, reference, [], true);
                continue;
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
            yield return new Pending(workspace, item.Output, reference, entries, committed);
        }
    }

    private sealed record Registration(string Workspace, string Output);
    internal sealed record Entry(string Kind, string? Target = null, string? Source = null, string? Backup = null);
    internal sealed record Pending(string Workspace, string Output, string Reference, IReadOnlyList<Entry> Entries, bool Committed);
}
