using System;
using System.Threading;

namespace BatchCompress.Avalonia.ViewModels;

/// <summary>
/// 界面列表刷新与目录测算的防抖代次协调器（不依赖 Avalonia）。
/// 每次新请求触发时取消前一轮未完成/延迟中的刷新令牌并递增代次，
/// 防止快速键入路径时并发扫盘及旧结果竞态回写。
/// </summary>
public sealed class RefreshDebounceCoordinator : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _current;
    private long _generation;
    private bool _disposed;

    public long CurrentGeneration
    {
        get
        {
            lock (_gate)
            {
                return _generation;
            }
        }
    }

    public (long Generation, CancellationToken Token) BeginNext()
    {
        CancellationTokenSource? previous;
        CancellationTokenSource? next;
        long generation;

        lock (_gate)
        {
            if (_disposed)
            {
                return (_generation, new CancellationToken(canceled: true));
            }

            previous = _current;
            next = new CancellationTokenSource();
            _current = next;
            _generation++;
            generation = _generation;
        }

        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            finally
            {
                previous.Dispose();
            }
        }

        return (generation, next.Token);
    }

    public bool IsCurrent(long generation)
    {
        lock (_gate)
        {
            return !_disposed && _generation == generation;
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? current;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            current = _current;
            _current = null;
        }

        if (current is not null)
        {
            try
            {
                current.Cancel();
            }
            finally
            {
                current.Dispose();
            }
        }
    }
}
