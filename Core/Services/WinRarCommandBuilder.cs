using System;
using System.Collections.Generic;
using System.IO;
using BatchCompress.Avalonia.Core.Interfaces;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-5, 2026-08-05：每个 WinRAR 标记生成一个独立参数。调用方通过 ProcessStartInfo.ArgumentList 传递，
// 确保路径中的空格和特殊字符不会改变命令结构。
public static class WinRarCommandBuilder
{
    public static IReadOnlyList<string> SupportedFormats { get; } = ["rar"];

    public static string NormalizeArchiveFormat(string? archiveFormat)
    {
        return string.Equals(archiveFormat?.Trim(), "rar", StringComparison.OrdinalIgnoreCase)
            ? "rar"
            : throw new NotSupportedException($"WinRAR 仅支持 RAR 格式: {archiveFormat}");
    }

    public static IReadOnlyList<string> BuildCompressionArguments(
        string input,
        string output,
        ArchiveOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(output);
        ArgumentNullException.ThrowIfNull(options);

        // GPT-5, 2026-08-06：WinRAR 后端只处理 RAR，ZIP 已交给官方 7zz。
        var format = NormalizeArchiveFormat(options.ArchiveFormat);
        var arguments = new List<string> { "a", "-ep1", "-IBCK", "-SCf", "-scfr" };

        AddExistingFileMode(arguments, options.ExistingFileMode);
        AddPassword(arguments, options.Password);
        arguments.Add($"-m{(int)options.CompressionLevel}");

        if (options.SolidArchive)
        {
            arguments.Add("-s");
            arguments.Add("-md32");
        }
        if (options.LockArchive)
        {
            arguments.Add("-k");
        }

        if (!string.IsNullOrWhiteSpace(options.VolumeSize))
        {
            arguments.Add($"-v{options.VolumeSize.Trim()}");
        }

        if (options.RecoveryRecordPercent is > 0 and <= 100)
        {
            arguments.Add($"-rr{options.RecoveryRecordPercent}");
        }

        if (options.QuickOpen && format == "rar")
        {
            arguments.Add("-qo+");
        }

        if (options.TestArchive)
        {
            arguments.Add("-t");
        }

        if (!string.IsNullOrWhiteSpace(options.CommentFile) && File.Exists(options.CommentFile))
        {
            arguments.Add($"-z{options.CommentFile}");
        }

        if (!string.IsNullOrWhiteSpace(options.TempDirectory))
        {
            Directory.CreateDirectory(options.TempDirectory);
            arguments.Add($"-w{options.TempDirectory}");
        }

        if (options.RarStoreOnlyExtensions is { Length: > 0 })
        {
            arguments.Add($"-ms{string.Join(";", options.RarStoreOnlyExtensions)}");
        }

        arguments.Add("-oi:50000000");
        arguments.Add(output);
        arguments.Add(input);
        if (options.AdditionalInputs is { Length: > 0 })
        {
            arguments.AddRange(options.AdditionalInputs);
        }
        return arguments;
    }

    public static IReadOnlyList<string> BuildExtractionArguments(
        string archivePath,
        string outputDirectory,
        ArchiveOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(options);

        var arguments = new List<string> { "x", "-IBCK", "-scfr" };
        AddExistingFileMode(arguments, options.ExistingFileMode);
        AddPassword(arguments, options.Password);
        arguments.Add(archivePath);
        arguments.Add(outputDirectory);
        return arguments;
    }

    private static void AddExistingFileMode(List<string> arguments, ExistingFileMode existingFileMode)
    {
        switch (existingFileMode)
        {
            case ExistingFileMode.Skip:
                arguments.Add("-o-");
                break;
            case ExistingFileMode.Update:
                arguments.Add("-u");
                break;
            case ExistingFileMode.Overwrite:
                arguments.Add("-o+");
                break;
        }
    }

    private static void AddPassword(List<string> arguments, string? password)
    {
        if (!string.IsNullOrEmpty(password))
        {
            arguments.Add($"-p{password}");
        }
    }
}

public static class WinRarExitCodes
{
    public static bool IsSuccess(int exitCode) => exitCode is 0 or Warning;

    // 返回码 1：非致命警告（RAR 的 WARNING）。压缩时由 CompressionWarningPolicy 改判失败；解压时拦截后处理。
    public const int Warning = 1;
}
