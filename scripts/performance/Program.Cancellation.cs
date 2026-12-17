using System.Diagnostics;

internal static partial class Program
{
    // 在独立线程池任务内开始操作及计时，取消回调记录实际收到取消请求的时点。
    private static Task<ManifestCancellationMeasurement> MeasureManifestCancellationAsync(
        Func<CancellationToken, Task> operation) => Task.Run(async () =>
    {
        const int delayMilliseconds = 20;
        using var cancellation = new CancellationTokenSource();
        var requested = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellation.Token.Register(() =>
            requested.TrySetResult(Stopwatch.GetTimestamp()));
        var started = Stopwatch.GetTimestamp();
        cancellation.CancelAfter(delayMilliseconds);
        try
        {
            await operation(cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 等待时间戳回调发布完成，再记录结束，避免取消状态先于回调可见时产生负数。
            var requestedAt = await requested.Task.ConfigureAwait(false);
            var completedAt = Stopwatch.GetTimestamp();
            return new ManifestCancellationMeasurement(
                delayMilliseconds, Stopwatch.GetElapsedTime(started, requestedAt).TotalMilliseconds,
                Stopwatch.GetElapsedTime(requestedAt, completedAt).TotalMilliseconds,
                Stopwatch.GetElapsedTime(started, completedAt).TotalMilliseconds, true);
        }
        throw new IOException("来源清单取消探针未抛出 OperationCanceledException，不能确认取消响应");
    });

    private sealed record ManifestCancellationMeasurement(int CancelAfterMilliseconds,
        double CancelRequestedAfterMilliseconds, double CancelToCompletionMilliseconds,
        double TotalMilliseconds, bool OperationCanceledExceptionObserved);
}
