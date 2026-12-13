using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;

internal static partial class Program
{
    private static Task TestPreflightIndexPreservesCollisionRules()
    {
        var root = CreateBoundaryRoot();
        try
        {
            // GPT-6：索引只筛候选，原规则最终判定，确保优化没有漏掉卷族、别名和前缀冲突。
            var names = new[] { "pack", "pack.part1", "pack.part0002", "pack.7z.001", "pack.zip.001", "pack.r00",
                "pack.z01", "pack.other.tmp", "packa", "packet", "Mixed", "mixed", "a", "a.7z.tmp", "a.7z.batchcompress-transaction.json" };
            var sources = names.Select((name, index) =>
            {
                var directory = Path.Combine(root, "source-" + index);
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, name);
                File.WriteAllText(path, name);
                return path;
            }).ToArray();
            foreach (var format in new[] { "rar", "7z", "zip", "tar.gz" })
            foreach (var split in new[] { false, true })
            {
                var options = new BatchOperationOptions { OutputPath = Path.Combine(root, "out"), Extension = format,
                    VolumeSize = split ? "1" : null, VolumeSizeUnit = "k" };
                var targets = sources.Select(source => Path.Combine(options.OutputPath, Path.GetFileName(source) + "." + format)).ToArray();
                var expected = new HashSet<string>(StringComparer.Ordinal);
                for (var first = 0; first < sources.Length; first++)
                for (var second = first + 1; second < sources.Length; second++)
                {
                    var collision = ArchiveVolumeResolver.IsOutputMember(targets[first], targets[second]) ||
                        ArchiveVolumeResolver.IsOutputMember(targets[second], targets[first]);
                    if (split) collision |= FileSystemPathIdentity.GetComparer(options.OutputPath).Equals(
                        ArchiveVolumeResolver.GetLogicalArchiveName(targets[first]), ArchiveVolumeResolver.GetLogicalArchiveName(targets[second]));
                    if (collision) { expected.Add(sources[first]); expected.Add(sources[second]); }
                }
                var plan = BatchPreflightService.InspectCompression(sources, options);
                var actual = plan.Issues.Where(issue => issue.Kind == BatchPreflightIssueKind.OutputCollision)
                    .SelectMany(issue => issue.SourcePaths).ToHashSet(StringComparer.Ordinal);
                Assert(expected.SetEquals(actual), $"{format}分卷={split}的新索引必须保留原两两冲突规则");
            }
            return Task.CompletedTask;
        }
        finally { Directory.Delete(root, true); }
    }
}
