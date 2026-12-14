using System.Security.AccessControl;
using System.Security.Principal;
using System.Formats.Tar;
using BatchCompress.Avalonia;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;

internal static partial class Program
{
    // GPT-6：完整数据模式必须用真实格式往返，并同时核对内容、流和原生权限。
    private static async Task TestFullDataRoundTrip()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) throw new TestSkippedException("需Windows或授权Linux");
        var root = CreateBoundaryRoot();
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // 输出父目录只授予当前用户“修改”，复现实际项目盘与临时目录权限不同。
                var rootDirectory = new DirectoryInfo(root);
                var rootSecurity = new DirectorySecurity();
                rootSecurity.SetAccessRuleProtection(true, false);
                rootSecurity.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,
                    FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
                rootDirectory.SetAccessControl(rootSecurity);
            }
            var source = Path.Combine(root, "tree"); Directory.CreateDirectory(Path.Combine(source, "empty"));
            var file = Path.Combine(source, "payload.txt"); File.WriteAllText(file, "full-data-payload");
            File.SetLastWriteTimeUtc(file, new DateTime(2026, 1, 2, 3, 4, 0, DateTimeKind.Utc));
            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(file + ":user-stream", "alternate stream");
                File.WriteAllText(Path.Combine(source, "empty") + ":directory-stream", "directory alternate stream");
                var security = new RawSecurityDescriptor(WindowsFullMetadata.ReadSecurity(file), 0);
                security.SetFlags(security.ControlFlags | ControlFlags.DiscretionaryAclProtected);
                var descriptor = new byte[security.BinaryLength]; security.GetBinaryForm(descriptor, 0);
                WindowsFullMetadata.ApplySecurity(file, descriptor);
                // 显式拒绝条目及受保护目录一同往返，不能只验证主数据和默认继承ACL。
                var sourceDirectory = new DirectoryInfo(source);
                var directorySecurity = sourceDirectory.GetAccessControl();
                directorySecurity.SetAccessRuleProtection(true, true);
                directorySecurity.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null), FileSystemRights.WriteData, AccessControlType.Deny));
                sourceDirectory.SetAccessControl(directorySecurity);
            }
            else
            {
                File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead);
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
                LinuxFullMetadata.SetTestAttribute(file, "user.batchcompress", [0, 1, 2, 255]);
                LinuxFullMetadata.SetTestAttribute(Path.Combine(source, "empty"), "user.empty", [7, 8, 9]);
                // POSIX访问ACL含命名用户和mask，目录另存默认ACL，避免只测普通user扩展属性。
                using var aclBytes = new MemoryStream();
                using (var writer = new BinaryWriter(aclBytes, System.Text.Encoding.UTF8, true))
                {
                    writer.Write(2u);
                    foreach (var (tag, permission, id) in new (ushort, ushort, uint)[]
                    { (1, 6, uint.MaxValue), (2, 4, 65534), (4, 4, uint.MaxValue), (16, 4, uint.MaxValue), (32, 0, uint.MaxValue) })
                    { writer.Write(tag); writer.Write(permission); writer.Write(id); }
                }
                LinuxFullMetadata.SetTestAttribute(file, "system.posix_acl_access", aclBytes.ToArray());
                LinuxFullMetadata.SetTestAttribute(Path.Combine(source, "empty"), "system.posix_acl_default", aclBytes.ToArray());
            }
            var expected = await FullDataFingerprint.ReadAsync(file, CancellationToken.None);
            var expectedDirectory = await FullDataFingerprint.ReadAsync(Path.Combine(source, "empty"), CancellationToken.None);
            var expectedRoot = await FullDataFingerprint.ReadAsync(source, CancellationToken.None);
            var format = OperatingSystem.IsWindows() ? "wim" : "tar";
            var engine = new SevenZipArchiveEngine();
            var diagnostic = new List<string>();
            var snapshots = new List<OperationProgressInfo>();
            await new BatchOperationService(engine, new TestSystemIntegration(), new ActionLogger(message => diagnostic.Add(message))).BatchCompressAsync([source],
                new() { OutputPath = Path.Combine(root, "archives"), Extension = format, PreserveFullData = true,
                    TestArchive = true, ExistingFileMode = ExistingFileMode.Overwrite, DeleteSourceAfter = true },
                new SnapshotProgress(snapshots), CancellationToken.None);
            Assert(snapshots.Last().SuccessCount == 1 && snapshots.Last().PostProcessFailCount == 0,
                "完整数据压缩失败：" + snapshots.Last().Message + Environment.NewLine + string.Join(Environment.NewLine, diagnostic));
            Assert(!Directory.Exists(source), "完整收入后应允许移除来源");
            var archive = Path.Combine(root, "archives", "tree." + format);
            var output = Path.Combine(root, "restored"); snapshots.Clear();
            await new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync([new() { FilePath = archive }],
                new() { OutputPath = output, Extension = format, PreserveFullData = true,
                    ExistingFileMode = ExistingFileMode.Overwrite, DeleteSourceAfter = true },
                new SnapshotProgress(snapshots), CancellationToken.None);
            Assert(snapshots.Last().SuccessCount == 1 && snapshots.Last().PostProcessFailCount == 0,
                "完整数据解压失败：" + snapshots.Last().Message);
            Assert(!File.Exists(archive), "完整提取后允许移除归档");
            var restored = Path.Combine(output, "tree", "payload.txt");
            AssertEqual("full-data-payload", File.ReadAllText(restored));
            AssertEqual(expected, await FullDataFingerprint.ReadAsync(restored, CancellationToken.None));
            AssertEqual(expectedDirectory, await FullDataFingerprint.ReadAsync(Path.Combine(output, "tree", "empty"), CancellationToken.None));
            AssertEqual(expectedRoot, await FullDataFingerprint.ReadAsync(Path.Combine(output, "tree"), CancellationToken.None));
            if (OperatingSystem.IsWindows())
            {
                AssertEqual("alternate stream", File.ReadAllText(restored + ":user-stream"));
                AssertEqual("directory alternate stream", File.ReadAllText(Path.Combine(output, "tree", "empty") + ":directory-stream"));
                Assert(CompressionSourceSnapshot.Enumerate(Path.Combine(output, "tree")).All(path =>
                    !FileSafetyMetadata.AlternateStreams(path).Contains(WindowsArchiveSecurityMetadata.StreamName)),
                    "恢复输出不得残留内部权限流");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestFullDataFormatAndCopyDigest()
    {
        var format = OperatingSystem.IsWindows() ? "wim" : "tar";
        var parsed = CommandLineHandler.ParseArguments(["compress", "--input", "example", "--output", "out",
            "--format", format, "--preserve-full-data", "--no-add-enclosures", "--no-random-password"]);
        Assert(parsed.Success && parsed.Options.PreserveFullData, "完整模式CLI解析应成功");
        var invalid = CommandLineHandler.ParseArguments(["compress", "--input", "example", "--output", "out",
            "--format", "zip", "--preserve-full-data", "--no-random-password"]);
        Assert(!invalid.Success, "未支持格式不得静默降级");
        var args = CliCommandBuilder.BuildArguments(new() { SourceMode = 1, SaveFilePath = "example",
            OutputPath = "out", Extension = format, PreserveFullData = true, AddEnclosures = false, UseRandomPassword = false });
        Assert(args.Contains("--preserve-full-data"), "复制命令不能遗漏完整模式");
        var root = CreateBoundaryRoot();
        try
        {
            var file = Path.Combine(root, "source.bin");
            var bytes = Enumerable.Range(0, 100000).Select(index => (byte)(index * 73)).ToArray();
            File.WriteAllBytes(file, bytes);
            var snapshot = await CompressionSourceSnapshot.CopyAsync(file, Path.Combine(root, "copy"), CancellationToken.None);
            AssertEqual(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), snapshot.Entries.Single().Hash);
            Assert(File.ReadAllBytes(snapshot.Path).SequenceEqual(bytes), "单次读取复制和摘要均应正确");
            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(file + WindowsArchiveSecurityMetadata.StreamName, "user data");
                await AssertThrowsAsync<IOException>(CompressionSourceSnapshot.CopyAsync(file, Path.Combine(root, "reserved"), CancellationToken.None, true));
                AssertEqual("user data", File.ReadAllText(file + WindowsArchiveSecurityMetadata.StreamName));
                var staging = Path.Combine(root, "marker-staging"); Directory.CreateDirectory(staging);
                var staged = Path.Combine(staging, "item.txt"); File.WriteAllText(staged, "kept");
                AssertThrows<IOException>(() => WindowsArchiveSecurityMetadata.Restore(staging, CancellationToken.None));
                File.WriteAllBytes(staged + WindowsArchiveSecurityMetadata.StreamName, [0, 1, 2, 3]);
                AssertThrows<IOException>(() => WindowsArchiveSecurityMetadata.Restore(staging, CancellationToken.None));
                AssertEqual("kept", File.ReadAllText(staged));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestFullDataConflictAndChangedMetadata()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) throw new TestSkippedException("需Windows或授权Linux");
        var root = CreateBoundaryRoot();
        try
        {
            var format = OperatingSystem.IsWindows() ? "wim" : "tar";
            var engine = new SevenZipArchiveEngine();
            var source = Path.Combine(root, "item.txt"); File.WriteAllText(source, "payload");
            if (OperatingSystem.IsWindows()) File.WriteAllText(source + ":saved", "stream");
            else LinuxFullMetadata.SetTestAttribute(source, "user.saved", [1, 2, 3]);
            var progress = new List<OperationProgressInfo>();
            var output = Path.Combine(root, "archives");
            await new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync([source],
                new() { OutputPath = output, Extension = format, PreserveFullData = true,
                    ExistingFileMode = ExistingFileMode.Overwrite }, new SnapshotProgress(progress), CancellationToken.None);
            Assert(progress.Last().SuccessCount == 1, "单文件完整模式压缩失败：" + progress.Last().Message);
            var archive = Path.Combine(output, "item.txt." + format);
            var target = Path.Combine(root, "restored"); Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "item.txt"), "occupied");
            progress.Clear();
            await new BatchOperationService(engine, new TestSystemIntegration()).BatchDecompressAsync([new() { FilePath = archive }],
                new() { OutputPath = target, Extension = format, PreserveFullData = true, DeleteSourceAfter = true,
                    ExistingFileMode = ExistingFileMode.Overwrite }, new SnapshotProgress(progress), CancellationToken.None);
            Assert(progress.Last().FailCount == 1 && File.Exists(archive), "完整模式不得合并覆盖已有成员");
            AssertEqual("occupied", File.ReadAllText(Path.Combine(target, "item.txt")));

            var changed = false; progress.Clear();
            await new BatchOperationService(engine, new TestSystemIntegration()).BatchCompressAsync([source],
                new() { OutputPath = output, Extension = format, PreserveFullData = true,
                    ExistingFileMode = ExistingFileMode.Overwrite, DeleteSourceAfter = true },
                new TransactionProgress(info =>
                {
                    if (info.IsCommandOutput && !changed)
                    {
                        changed = true;
                        if (OperatingSystem.IsWindows()) File.WriteAllText(source + ":saved", "changed stream");
                        else LinuxFullMetadata.SetTestAttribute(source, "user.saved", [4, 5, 6]);
                    }
                    progress.Add(info);
                }), CancellationToken.None);
            Assert(File.Exists(source) && progress.Last().PostProcessFailCount == 1, "完整元数据变化后必须保留来源");
            foreach (var invalid in new[]
            {
                new ArchiveOptions { PreserveFullData = true, ArchiveFormat = format, VolumeSize = "1k" },
                new ArchiveOptions { PreserveFullData = true, ArchiveFormat = format, ExistingFileMode = ExistingFileMode.Update },
                new ArchiveOptions { PreserveFullData = true, ArchiveFormat = format, AdditionalInputs = ["attachment"] }
            }) AssertThrows<NotSupportedException>(() => FullDataPolicy.Validate(invalid));
            var preview = GuiPreflightService.InspectCompression([source],
                new() { OutputPath = output, Extension = "zip", PreserveFullData = true }, 1, false);
            Assert(!preview.CanExecute, "GUI预检应拒绝未支持完整模式");
            var passwordPreview = GuiPreflightService.InspectCompression([source],
                new() { OutputPath = output, Extension = format, PreserveFullData = true, UseRandomPassword = true }, 1, false);
            Assert(!passwordPreview.CanExecute, "密码不支持应在预检阶段阻止");
            var extractPreview = GuiPreflightService.InspectDecompression([new() { FilePath = archive }],
                new() { OutputPath = Path.Combine(root, "new-output"), Extension = format, PreserveFullData = true,
                    AddEnclosures = true, EnclosureDirectories = ["unused"], VolumeSize = "unused" }, 1);
            Assert(extractPreview.CanExecute, "解压预检不得误用压缩侧附件/分卷设置");
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestFullDataCommitAndTarBoundaries()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var output = Path.Combine(root, "output");
            using var first = new BatchCompress.Avalonia.Core.Services.Pipeline.ExtractionOutputTransaction(output, _ => { }, preserveFullData: true);
            using var second = new BatchCompress.Avalonia.Core.Services.Pipeline.ExtractionOutputTransaction(output, _ => { }, preserveFullData: true);
            File.WriteAllText(Path.Combine(first.StagingDirectory, "same.txt"), "first");
            File.WriteAllText(Path.Combine(second.StagingDirectory, "same.txt"), "second");
            await first.CommitAsync(ExistingFileMode.Overwrite, false, CancellationToken.None);
            var rejected = false;
            try { await second.CommitAsync(ExistingFileMode.Overwrite, false, CancellationToken.None); }
            catch (IOException) { rejected = true; }
            Assert(rejected, "提交锁内必须复查全新目标，不能让后提交任务覆盖");
            AssertEqual("first", File.ReadAllText(Path.Combine(output, "same.txt")));

            foreach (var kind in new[] { "link", "escape", "duplicate", "fifo" })
            {
                var archive = Path.Combine(root, kind + ".tar");
                using (var stream = File.Create(archive))
                using (var writer = new TarWriter(stream))
                {
                    var type = kind == "link" ? TarEntryType.SymbolicLink : kind == "fifo" ? TarEntryType.Fifo : TarEntryType.RegularFile;
                    var entry = new PaxTarEntry(type, kind == "escape" ? "../escape" : "item");
                    if (kind == "link") entry.LinkName = "../elsewhere";
                    writer.WriteEntry(entry);
                    if (kind == "duplicate") writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "item"));
                }
                rejected = false;
                try { await PosixTarArchiveEngine.ValidateMembersAsync(archive, output, CancellationToken.None); }
                catch (IOException) { rejected = true; }
                Assert(rejected, "提取前须拒绝危险TAR成员：" + kind);
            }
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            try { await CompressionSourceSnapshot.CopyAsync(output, Path.Combine(root, "cancelled"), cancelled.Token, true); throw new Exception("取消冻结应中止"); }
            catch (OperationCanceledException) { }
            Assert(File.Exists(Path.Combine(output, "same.txt")), "取消后保留来源");
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TestPaxMetadataAndMalformedHeaders()
    {
        var root = CreateBoundaryRoot();
        try
        {
            var output = Path.Combine(root, "output");
            byte[] Record(string key, byte[] value)
            {
                var suffix = System.Text.Encoding.UTF8.GetBytes(" " + key + "=").Concat(value).Append((byte)'\n').ToArray();
                var length = suffix.Length + 1;
                while (true)
                {
                    var next = suffix.Length + length.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
                    if (next == length) break;
                    length = next;
                }
                return System.Text.Encoding.UTF8.GetBytes(length.ToString(System.Globalization.CultureInfo.InvariantCulture)).Concat(suffix).ToArray();
            }
            void Header(Stream stream, string name, byte type, long size)
            {
                var header = new byte[512];
                System.Text.Encoding.ASCII.GetBytes(name).CopyTo(header, 0);
                void Octal(int offset, int width, long value)
                {
                    System.Text.Encoding.ASCII.GetBytes(Convert.ToString(value, 8).PadLeft(width - 1, '0')).CopyTo(header, offset);
                    header[offset + width - 1] = 0;
                }
                Octal(100, 8, 0x1a4); Octal(108, 8, 1000); Octal(116, 8, 1000);
                Octal(124, 12, size); Octal(136, 12, 1);
                Array.Fill(header, (byte)' ', 148, 8); header[156] = type;
                System.Text.Encoding.ASCII.GetBytes("ustar").CopyTo(header, 257);
                header[262] = 0; System.Text.Encoding.ASCII.GetBytes("00").CopyTo(header, 263);
                var checksum = header.Sum(value => (int)value);
                System.Text.Encoding.ASCII.GetBytes(Convert.ToString(checksum, 8).PadLeft(6, '0')).CopyTo(header, 148);
                header[154] = 0; header[155] = (byte)' ';
                stream.Write(header);
            }
            string Write(string name, params (string Key, byte[] Value)[] records)
            {
                var path = Path.Combine(root, name + ".tar");
                var body = records.SelectMany(record => Record(record.Key, record.Value)).ToArray();
                using var stream = File.Create(path);
                Header(stream, "PaxHeaders/file", (byte)'x', body.Length);
                stream.Write(body);
                stream.Write(new byte[(512 - body.Length % 512) % 512]);
                Header(stream, "member.txt", (byte)'0', 3);
                stream.Write([1, 2, 3]); stream.Write(new byte[509]); stream.Write(new byte[1024]);
                return path;
            }
            // GNU ACL使用多行值；xattr允许零字节，记录长度必须按原始字节解释。
            var valid = Write("valid",
                ("path", System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("中文", 70)) + ".txt")),
                ("SCHILY.acl.access", System.Text.Encoding.UTF8.GetBytes("user::rw-\nuser:65534:r--\ngroup::r--\nmask::r--\nother::---\n")),
                ("SCHILY.xattr.user.test", [0, 10, 230, 181, 134]));
            await PosixTarArchiveEngine.ValidateMembersAsync(valid, output, CancellationToken.None);
            foreach (var kind in new[] { "checksum", "length", "truncated", "sparse", "pax-escape" })
            {
                var attributes = kind switch
                {
                    "sparse" => new[] { ("GNU.sparse.name", System.Text.Encoding.UTF8.GetBytes("outside")) },
                    "pax-escape" => new[] { ("path", System.Text.Encoding.UTF8.GetBytes("../outside")) },
                    _ => new[] { ("comment", Array.Empty<byte>()) }
                };
                var archive = Write(kind, attributes);
                var data = File.ReadAllBytes(archive);
                if (kind == "checksum") data[0] ^= 1;
                if (kind == "length") data[512] = (byte)'9';
                if (kind == "truncated") Array.Resize(ref data, data.Length - 512);
                File.WriteAllBytes(archive, data);
                var rejected = false;
                try { await PosixTarArchiveEngine.ValidateMembersAsync(archive, output, CancellationToken.None); }
                catch (IOException) { rejected = true; }
                Assert(rejected, "必须拒绝畸形PAX归档：" + kind);
            }
        }
        finally { Directory.Delete(root, true); }
    }
}
