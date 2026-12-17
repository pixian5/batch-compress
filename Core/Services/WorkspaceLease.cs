using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BatchCompress.Avalonia.Core.Services;

// 每个工作区有独立的随机编号。只在创建、接管、回收租约文件时串行，任务本身仍可并发。
// 输出事务锁会跨任务复用，不属于本类的管理范围。
internal sealed class WorkspaceLease : IDisposable
{
    private const string Prefix = "workspace-";
    private const string Suffix = ".json.lock";
    private static readonly Mutex Gate = new(false, "BatchCompress.WorkspaceLease.v1");
    // 每个登记目录只执行一次后台清理。Lazy 避免 GetOrAdd 值工厂并发执行时重复启动扫描。
    // 测试和便携目录可能使用不同根路径，不能共用一个任务。
    private static readonly ConcurrentDictionary<string, Lazy<Task>> Sweeps = new(StringComparer.Ordinal);
    private readonly string _registration;
    private readonly FileStream _stream;

    internal WorkspaceLease(string registration, bool create, CancellationToken token = default)
    {
        _registration = registration;
        Enter(token);
        try
        {
            if (!create && !File.Exists(registration))
                throw new FileNotFoundException("工作区登记已被回收", registration);
            // 新任务不得复用其他工作区留下的锁。恢复时兼容旧版没有租约的登记。
            _stream = new FileStream(registration + ".lock", create ? FileMode.CreateNew : FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        finally { Gate.ReleaseMutex(); }
    }

    public void Dispose()
    {
        _stream.Dispose();
        // 重新独占打开当前路径，避免删除已由另一进程接管的同名租约。
        TryReclaim(_registration + ".lock", CancellationToken.None);
    }

    internal static Task SweepOnce(string registry, Action<string> log, CancellationToken token)
    {
        // 调用方取消时不启动清理；已启动的扫描独立完成，避免拖住首个批次。
        token.ThrowIfCancellationRequested();
        var key = Path.GetFullPath(registry);
        return RunSweepOnce(key, () => Task.Run(() => SweepSafely(key, log)), token);
    }

    // 将副作用放进 Lazy 的值工厂。ConcurrentDictionary 可能并发构造多个 Lazy，
    // 但调用方只会读取字典最终保留的 Lazy.Value，因此实际扫描只会启动一次。
    internal static Task RunSweepOnce(string key, Func<Task> startSweep, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var normalizedKey = Path.GetFullPath(key);
        var sweep = Sweeps.GetOrAdd(normalizedKey, _ => new Lazy<Task>(startSweep, LazyThreadSafetyMode.ExecutionAndPublication));
        return sweep.Value;
    }

    private static void SweepSafely(string registry, Action<string> log)
    {
        try
        {
            // 清理独立于用户任务继续执行，逐个租约仍经过全局互斥和活动状态复查。
            var count = Sweep(registry, CancellationToken.None);
            if (count > 0) TryLog(log, $"已清理无登记且无活动持有者的空工作区租约：{count} 个。");
        }
        catch (Exception ex)
        {
            TryLog(log, $"空工作区租约扫描未完成，保留未确认文件：{ex.Message}");
        }
    }

    private static void TryLog(Action<string> log, string message)
    {
        try { log(message); }
        catch (Exception) { /* 日志接收方失败不能终止后台清理。 */ }
    }

    internal static int Sweep(string registry, CancellationToken token)
    {
        var count = 0;
        if (File.GetAttributes(registry).HasFlag(FileAttributes.ReparsePoint)) return count;
        foreach (var path in Directory.EnumerateFiles(registry, Prefix + "*" + Suffix))
        {
            token.ThrowIfCancellationRequested();
            if (TryReclaim(path, token)) count++;
        }
        return count;
    }

    private static bool TryReclaim(string path, CancellationToken token)
    {
        var name = Path.GetFileName(path);
        if (name.Length != Prefix.Length + 32 + Suffix.Length ||
            !name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(Suffix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(name.AsSpan(Prefix.Length, 32), "N", out _)) return false;
        Enter(token);
        try
        {
            // 独占打开期间复查登记。无权限或属性不可读均视作无法确认，不能用 File.Exists 猜测。
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
            using var lease = new FileStream(path, FileMode.Open, FileAccess.ReadWrite,
                OperatingSystem.IsWindows() ? FileShare.Delete : FileShare.None);
            if (lease.Length != 0) return false;
            try { File.GetAttributes(path[..^5]); return false; }
            catch (FileNotFoundException) { }
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        finally { Gate.ReleaseMutex(); }
    }

    private static void Enter(CancellationToken token)
    {
        try
        {
            do
            {
                token.ThrowIfCancellationRequested();
            }
            while (!Gate.WaitOne(100));
        }
        catch (AbandonedMutexException) { /* 上个进程退出，当前线程已持有互斥锁。 */ }
    }
}
