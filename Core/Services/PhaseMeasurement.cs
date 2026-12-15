using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace BatchCompress.Avalonia.Core.Services;

// 只采集当前进程在阶段起止时的值。并发任务共享进程，不能把差值相加或当作单项峰值。
internal sealed class PhaseMeasurement(string phase, string item, Action<string> log) : IDisposable
{
    private readonly Sample _start = Sample.Read();
    private readonly long _started = Stopwatch.GetTimestamp();

    public void Dispose()
    {
        var elapsed = Stopwatch.GetElapsedTime(_started);
        var end = Sample.Read();
        var cpuTicks = end.CpuTicks - _start.CpuTicks;
        var cpuMs = cpuTicks is >= 0 ? Milliseconds(TimeSpan.FromTicks(cpuTicks.Value)) : "na";
        log($"PHASE name={phase} elapsed_ms={Milliseconds(elapsed)} scope=current_process sample=boundaries " +
            $"handles_start={Number(_start.Handles)} handles_end={Number(end.Handles)} " +
            $"working_set_bytes_start={Number(_start.WorkingSet)} working_set_bytes_end={Number(end.WorkingSet)} " +
            $"cpu_delta_ms={cpuMs} item={item}");
    }

    private static string Milliseconds(TimeSpan time) => time.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture);
    private static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "na";

    private readonly record struct Sample(long? Handles, long? WorkingSet, long? CpuTicks)
    {
        internal static Sample Read() => new(TryRead(CountHandles), TryRead(() => Environment.WorkingSet),
            TryRead(() => Environment.CpuUsage.TotalTime.Ticks));

        // 一个指标不可用时只将该字段标为 na，句柄额度耗尽时也要保留阶段耗时。
        private static long? TryRead(Func<long> read)
        {
            try { var value = read(); return value >= 0 ? value : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                InvalidOperationException or NotSupportedException or EntryPointNotFoundException or DllNotFoundException)
            { return null; }
        }

        private static long CountHandles()
        {
            // Windows 伪句柄 -1 指向自身，避免为一次采样枚举系统中的所有进程。
            if (OperatingSystem.IsWindows()) return GetProcessHandleCount(-1, out var count) ? count : -1L;
            using var process = Process.GetCurrentProcess();
            return process.HandleCount;
        }

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessHandleCount(nint process, out uint count);
    }
}
