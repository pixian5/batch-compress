using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BatchCompress.Avalonia.Core.Services.Pipeline;
using BatchCompress.Avalonia.Localization;

namespace BatchCompress.Avalonia.Core.Services;

public sealed record RecoveryRecord(string Reference, string Output, string Workspace, string Kind,
    bool Active, bool Valid, string Detail)
{
    public string Fingerprint { get; init; } = "";
    public bool CanRestore => Valid && !Active && Kind != "unregistered";
    public string State => Active ? LocalizationService.Instance.Strings.RecoveryActive :
        !Valid ? LocalizationService.Instance.Strings.RecoveryInvalid : LocalizationService.Instance.Strings.RecoveryPending;
    public string Summary => $"{State} | {Output}\n{Workspace}\n{Detail}";
}

public enum RecoveryOutcome { Completed, Partial, Blocked }
public sealed record RecoveryResult(RecoveryOutcome Outcome, IReadOnlyList<string> Messages);

// GPT-6：扫描使用正式解析器；恢复在任务锁内核对完整记录指纹，拒绝选择后变化。
public sealed class RecoveryManagementService
{
    public Task<IReadOnlyList<RecoveryRecord>> ScanAsync(string outputDirectory, CancellationToken token = default) =>
        Task.Run<IReadOnlyList<RecoveryRecord>>(() => Scan(outputDirectory, token), token);

    private static IReadOnlyList<RecoveryRecord> Scan(string outputDirectory, CancellationToken token)
    {
        var records = new List<RecoveryRecord>();
        var root = Path.GetFullPath(outputDirectory);
        foreach (var (registry, kind) in new[] { (CompressionWorkspaceRegistration.Registry, "workspace"),
                     (ExtractionRecoveryJournal.DefaultRegistryDirectory(), "extraction") })
            if (Directory.Exists(registry))
                foreach (var path in Directory.EnumerateFiles(registry, "*.json"))
                {
                    token.ThrowIfCancellationRequested();
                    records.Add(Inspect(path, kind, token));
                }
        if (Directory.Exists(root))
        {
            foreach (var path in Directory.EnumerateFiles(root, "*" + CompressionOutputTransaction.JournalSuffix))
            {
                token.ThrowIfCancellationRequested();
                records.Add(Inspect(path, "compression", token));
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

    private static RecoveryRecord Inspect(string reference, string kind, CancellationToken token)
    {
        var output = ""; var workspace = "";
        var active = kind == "extraction" ? ExtractionRecoveryJournal.IsCommitActive() : Active(reference + ".lock");
        try
        {
            var detail = reference;
            if (kind == "compression")
            {
                output = reference[..^CompressionOutputTransaction.JournalSuffix.Length];
                workspace = Path.GetDirectoryName(output)!;
                detail = CompressionOutputTransaction.Inspect(reference);
            }
            else if (kind == "workspace")
            {
                var item = CompressionWorkspaceRegistration.ReadValid(reference);
                output = item.Output; workspace = item.Workspace;
            }
            else
            {
                var item = ExtractionRecoveryJournal.ReadPending(reference);
                output = item.Output; workspace = item.Workspace;
            }
            return new(reference, output, workspace, kind, active, true, detail)
            { Fingerprint = Fingerprint(reference, kind, workspace, token) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { return new(reference, output, workspace, kind, active, false, ex.Message); }
    }

    private static string Fingerprint(string reference, string kind, string workspace, CancellationToken token)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var paths = kind == "extraction" ? new[] { reference, reference + ".scope",
            Path.Combine(workspace, "recovery.jsonl"), Path.Combine(workspace, "committed") } : [reference];
        var buffer = new byte[81920];
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            digest.AppendData(Encoding.UTF8.GetBytes(path));
            if (!File.Exists(path)) { digest.AppendData([0]); continue; }
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("恢复记录不能是链接：" + path);
            digest.AppendData([1]);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            int count;
            while ((count = stream.Read(buffer)) > 0) { token.ThrowIfCancellationRequested(); digest.AppendData(buffer, 0, count); }
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }
    private static bool Active(string leasePath)
    {
        if (!File.Exists(leasePath)) return false;
        try { using var lease = new FileStream(leasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException) { return true; }
    }

    public async Task<RecoveryResult> RestoreAsync(RecoveryRecord selected, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!selected.CanRestore || string.IsNullOrEmpty(selected.Fingerprint)) throw Changed();
        void Validate()
        {
            token.ThrowIfCancellationRequested();
            var live = Inspect(selected.Reference, selected.Kind, token);
            // 此处已经持有锁，Active是自己的租约；完整内容仍须与用户确认时一致。
            if (!live.Valid || live.Output != selected.Output || live.Workspace != selected.Workspace ||
                live.Fingerprint != selected.Fingerprint) throw Changed();
        }
        var initial = Inspect(selected.Reference, selected.Kind, token);
        if (initial.Active) throw Changed();
        Validate();
        var messages = new List<string>();
        if (selected.Kind == "extraction")
        {
            using var transaction = new ExtractionOutputTransaction(selected.Output, messages.Add);
            await transaction.RecoverOnlyAsync(token, selected.Reference, Validate).ConfigureAwait(false);
        }
        else await Task.Run(() =>
        {
            if (selected.Kind == "compression")
            {
                if (!CompressionOutputTransaction.Recover(selected.Reference, new HashSet<string>(), token: token, validateSelection: Validate))
                    throw Changed();
            }
            else CompressionWorkspaceRegistration.Recover(selected.Output, messages.Add, null, token, selected.Reference, Validate);
        }, token).ConfigureAwait(false);
        var remains = File.Exists(selected.Reference);
        var outcome = !remains ? RecoveryOutcome.Completed :
            Fingerprint(selected.Reference, selected.Kind, selected.Workspace, token) != selected.Fingerprint
                ? RecoveryOutcome.Partial : RecoveryOutcome.Blocked;
        messages.Insert(0, outcome == RecoveryOutcome.Completed ? LocalizationService.Instance.Strings.RecoveryCompleted :
            LocalizationService.Instance.Strings.RecoveryBlocked);
        return new(outcome, messages);
    }
    private static IOException Changed() => new(LocalizationService.Instance.Strings.RecoveryChanged);
}
