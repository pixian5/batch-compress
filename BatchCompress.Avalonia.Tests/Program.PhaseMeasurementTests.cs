using System.Globalization;
using System.Text.RegularExpressions;
using BatchCompress.Avalonia.Core.Services;

internal static partial class Program
{
    private static Task TestPhaseMeasurementBoundaries()
    {
        // 路径可能含空格或等号，仍应完整保留在行尾；数值使用固定小数点。
        var original = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        var lines = new List<string>();
        try
        {
            CultureInfo.CurrentCulture = culture;
            using var phase = new PhaseMeasurement("compress.engine", "目录 a=1", lines.Add);
        }
        finally { CultureInfo.CurrentCulture = original; }
        var line = lines.Single();
        Assert(Regex.IsMatch(line, @"^PHASE name=compress\.engine elapsed_ms=\d+\.\d{3} scope=current_process sample=boundaries " +
            @"handles_start=(\d+|na) handles_end=(\d+|na) working_set_bytes_start=(\d+|na) working_set_bytes_end=(\d+|na) " +
            @"cpu_delta_ms=(\d+\.\d{3}|na) item=目录 a=1$"), "阶段、采样范围、单位或条目不正确：" + line);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
            Assert(Regex.IsMatch(line, @"handles_end=[1-9]\d* .*working_set_bytes_end=[1-9]\d* cpu_delta_ms=\d+"),
                "常规验收环境应能读取进程资源：" + line);
        return Task.CompletedTask;
    }
}
