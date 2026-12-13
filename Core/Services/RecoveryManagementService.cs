using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Core.Services.Pipeline;
using BatchCompress.Avalonia.Localization;

namespace BatchCompress.Avalonia.Core.Services;

public sealed record RecoveryRecord(string Reference, string Output, string Workspace, string Kind,
    bool Active, bool Valid, string Detail)
{
    public bool CanRestore => Valid && !Active && Kind != "unregistered";
    public string State => Active ? LocalizationService.Instance.Strings.RecoveryActive :
        !Valid ? LocalizationService.Instance.Strings.RecoveryInvalid : LocalizationService.Instance.Strings.RecoveryPending;
    public string Summary => $"{State} | {Output}\n{Workspace}\n{Detail}";
}

// GPT-6：管理入口只展示明确范围；无效/无登记内容只读保留，恢复复用正式事务代码。
public sealed class RecoveryManagementService
{
    public Task<IReadOnlyList<RecoveryRecord>> ScanAsync(string outputDirectory, CancellationToken token = default) =>
        Task.Run<IReadOnlyList<RecoveryRecord>>(() => Scan(outputDirectory, token), token);

    private static IReadOnlyList<RecoveryRecord> Scan(string outputDirectory, CancellationToken token)
    {
        var records = new List<RecoveryRecord>();
        var root = Path.GetFullPath(outputDirectory);
        ReadRegistry(CompressionWorkspaceRegistration.Registry, "workspace", records, token);
        ReadRegistry(ExtractionRecoveryJournal.DefaultRegistryDirectory(), "extraction", records, token);
        if (Directory.Exists(root))
        {
            foreach (var path in Directory.EnumerateFiles(root, "*" + CompressionOutputTransaction.JournalSuffix))
            {
                token.ThrowIfCancellationRequested();
                var output = path[..^CompressionOutputTransaction.JournalSuffix.Length];
                var active = Active(path + ".lock");
                try
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(path));
                    var state = json.RootElement.GetProperty("State").GetString() ?? "";
                    var name = json.RootElement.GetProperty("OutputName").GetString();
                    var valid = Path.GetFileName(output) == name;
                    records.Add(new(path, output, root, "compression", active, valid, state));
                }
                catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or KeyNotFoundException)
                { records.Add(new(path, output, root, "compression", active, false, ex.Message)); }
            }
            foreach (var path in Directory.EnumerateDirectories(root, ".batchcompress-*"))
            {
                token.ThrowIfCancellationRequested();
                if (!records.Any(record => VolumeAwarePathComparer.Instance.Equals(record.Workspace, path)))
                    records.Add(new(path, root, path, "unregistered", false, false, LocalizationService.Instance.Strings.RecoveryUnregistered));
            }
        }
        return records.OrderBy(record => record.Output, StringComparer.Ordinal).ToArray();
    }

    private static void ReadRegistry(string registry, string kind, List<RecoveryRecord> records, CancellationToken token)
    {
        if (!Directory.Exists(registry)) return;
        foreach (var path in Directory.EnumerateFiles(registry, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            var active = kind == "workspace" && Active(path + ".lock");
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(path));
                var output = json.RootElement.GetProperty("Output").GetString() ?? "";
                var workspace = json.RootElement.GetProperty("Workspace").GetString() ?? "";
                records.Add(new(path, output, workspace, kind, active,
                    Path.IsPathFullyQualified(output) && Path.IsPathFullyQualified(workspace), path));
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or KeyNotFoundException)
            { records.Add(new(path, "", "", kind, active, false, ex.Message)); }
        }
    }
    private static bool Active(string leasePath)
    {
        if (!File.Exists(leasePath)) return false;
        try { using var lease = new FileStream(leasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException) { return true; }
    }

    public async Task<IReadOnlyList<string>> RestoreAsync(RecoveryRecord selected, CancellationToken token = default)
    {
        var root = selected.Kind == "compression" ? Path.GetDirectoryName(selected.Output)! :
            selected.Kind == "workspace" ? Path.GetDirectoryName(selected.Output)! : selected.Output;
        var live = (await ScanAsync(root, token).ConfigureAwait(false)).SingleOrDefault(record => record.Reference == selected.Reference);
        if (live is null || !live.CanRestore || live.Output != selected.Output || live.Kind != selected.Kind)
            throw new IOException(LocalizationService.Instance.Strings.RecoveryChanged);
        var messages = new List<string>();
        if (live.Kind == "extraction")
        {
            using var transaction = new ExtractionOutputTransaction(live.Output, messages.Add);
            await transaction.RecoverOnlyAsync(token).ConfigureAwait(false);
        }
        else await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(live.Output)!;
            OutputBackupRecovery.RecoverDirectory(directory, outputPath: live.Output, warn: messages.Add);
            CompressionWorkspaceRegistration.Recover(live.Output, messages.Add, null, token);
        }, token).ConfigureAwait(false);
        return messages.Count == 0 ? [LocalizationService.Instance.Strings.RecoveryFinished] : messages;
    }
}
