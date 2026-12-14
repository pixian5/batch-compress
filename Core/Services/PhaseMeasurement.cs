using System;
using System.Diagnostics;
using System.Globalization;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：日志记录阶段、耗时和条目，性能分析不依赖界面进度或人为等待。
internal sealed class PhaseMeasurement(string phase, string item, Action<string> log) : IDisposable
{
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    public void Dispose() => log($"PHASE name={phase} elapsed_ms={_watch.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture)} item={item}");
}
