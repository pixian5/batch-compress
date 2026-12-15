using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Localization;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：完整数据只对可验证原生能力开放，不把不支持的格式静默降级。
internal static class FullDataPolicy
{
    internal static void Validate(BatchCompress.Avalonia.Core.Models.BatchOperationOptions options, bool compression = true)
    {
        Validate(new ArchiveOptions { PreserveFullData = options.PreserveFullData,
            ArchiveFormat = BatchCompress.Avalonia.Core.Models.ArchiveFormatCatalog.Normalize(options.Extension),
            ExistingFileMode = options.ExistingFileMode, VolumeSize = compression ? options.VolumeSize : null,
            Password = options.UseRandomPassword || !string.IsNullOrEmpty(options.CustomPassword) ? "unsupported" : null,
            AdditionalInputs = compression && options.AddEnclosures ? options.EnclosureDirectories : null });
    }
    internal static void Validate(ArchiveOptions options)
    {
        if (!options.PreserveFullData) return;
        var expected = OperatingSystem.IsWindows() ? "wim" : OperatingSystem.IsLinux() ? "tar" : "";
        if (options.ArchiveFormat != expected || expected == "" ||
            !string.IsNullOrWhiteSpace(options.VolumeSize) || options.AdditionalInputs is { Length: > 0 } ||
            options.ExistingFileMode == ExistingFileMode.Update)
            throw new NotSupportedException(LocalizationService.Instance.Strings.FullDataLimit);
        if (!string.IsNullOrEmpty(options.Password))
            throw new NotSupportedException(LocalizationService.Instance.Strings.FullDataLimit);
    }
    internal static IArchiveEngine Engine(IArchiveEngine engine, ArchiveOptions options)
    {
        Validate(options);
        return options.PreserveFullData && OperatingSystem.IsLinux() ? new PosixTarArchiveEngine() : engine;
    }
    internal static string Fingerprint(string path) => OperatingSystem.IsWindows()
        ? WindowsFullMetadata.SecurityFingerprint(path) : OperatingSystem.IsLinux()
            ? LinuxFullMetadata.Read(path).Fingerprint() : throw new PlatformNotSupportedException();
    internal static void EnsureNewTargets(string staging, string output)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(staging))
        {
            var target = Path.Combine(output, Path.GetFileName(entry));
            try { File.GetAttributes(target); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            throw new IOException(LocalizationService.Instance.Strings.FullDataNewTargets);
        }
    }
}

internal sealed class PosixTarArchiveEngine : IArchiveEngine
{
    public bool IsAvailable() => OperatingSystem.IsLinux() && File.Exists("/usr/bin/tar");
    public async Task<ArchiveResult> CompressAsync(string input, string output, ArchiveOptions options, CancellationToken token = default)
    {
        var args = new[] { "--format=pax", "--acls", "--xattrs", "--xattrs-include=*", "--numeric-owner",
            "-cpf", output, "-C", Path.GetDirectoryName(input)!, "--", Path.GetFileName(input) };
        return await Run(args, options, token).ConfigureAwait(false);
    }
    public async Task<ArchiveResult> ExtractAsync(string input, string output, ArchiveOptions options, CancellationToken token = default)
    {
        var metadata = new List<PaxTarMemberValidator.MetadataHeader>();
        await PaxTarMemberValidator.ValidateAsync(input, output, token, metadata).ConfigureAwait(false);
        // GNU tar 同时保存专用访问 ACL 和同名二进制属性。提取时仅由 --acls 应用一次，
        // 防止先写二进制 ACL 导致只读文件无法再写属性。仍逐字节复核归档中的原始 ACL。
        var result = await Run(["--acls", "--xattrs", "--xattrs-include=*", "--xattrs-exclude=system.posix_acl_access",
            "--numeric-owner", "--same-owner", "-xpf", input, "-C", output], options, token).ConfigureAwait(false);
        if (result.Success)
            await PaxTarMemberValidator.VerifyMetadataAsync(input, metadata, options.OutputLineHandler, token).ConfigureAwait(false);
        return result;
    }
    internal static async Task ValidateMembersAsync(string input, string output, CancellationToken token)
    {
        await PaxTarMemberValidator.ValidateAsync(input, output, token).ConfigureAwait(false);
    }
    private static async Task<ArchiveResult> Run(string[] args, ArchiveOptions options, CancellationToken token)
    {
        var result = await new ArchiveProcessRunner("/usr/bin/tar", "GNU tar").RunAsync(args, token, options.OutputLineHandler).ConfigureAwait(false);
        return new() { Success = result.ExitCode == 0, ExitCode = result.ExitCode, StandardOutput = result.StandardOutput,
            StandardError = result.StandardError, CommandLine = result.CommandLine,
            ErrorMessage = result.ExitCode == 0 ? null : result.StandardError };
    }
}
