using System.IO.Compression;
using BatchCompress.Avalonia.Core.Services;

internal static partial class Program
{
    private static async Task TestDiagnosticsReadsActiveLog()
    {
        var root = Path.Combine(Path.GetTempPath(), "bc-active-diagnostics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // 写入器保持开启，模拟用户在运行中的主界面点击导出诊断。
            using var logger = new FileLoggerService(Path.Combine(root, "batchcompress_active.log"));
            logger.LogOperation("TEST", "active log fixture");
            var output = Path.Combine(root, "diagnostics.zip");
            var engine = new TestArchiveEngine();
            await new DiagnosticsExportService(root, engine, engine).ExportAsync(output);
            using var archive = ZipFile.OpenRead(output);
            var entry = archive.Entries.Single(item => item.FullName.StartsWith("logs/"));
            using var reader = new StreamReader(entry.Open());
            Assert((await reader.ReadToEndAsync()).Contains("active log fixture"), "活动日志必须能导出");
        }
        finally { Directory.Delete(root, true); }
    }
}
