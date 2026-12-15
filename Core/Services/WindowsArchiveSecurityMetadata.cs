using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Buffers.Binary;
using System.Security.AccessControl;
using System.Threading;

namespace BatchCompress.Avalonia.Core.Services;

// 扩展 WIM 独立保存权限清单，原文件和用户备用流始终只读。旧包仍能从成员流恢复权限。
internal static class WindowsArchiveSecurityMetadata
{
    internal const string StreamName = ":BatchCompress.Security.v1:$DATA";
    private const int MaximumDescriptorSize = 1024 * 1024;
    private static ReadOnlySpan<byte> Magic => "BCS1"u8;

    internal static void EnsureNoReservedStream(string path)
    {
        if (FileSafetyMetadata.AlternateStreams(path).Contains(StreamName, StringComparer.OrdinalIgnoreCase))
            throw new IOException("来源使用了扩展WIM内部权限流名称，已保留来源：" + path);
    }

    private const string ManifestName = ".batchcompress-security-v2";
    private const int ManifestMagic = 0x32534342;

    // 只保存成员名、时间、属性及安全描述。数据文件直接交给压缩引擎。
    internal static void WriteManifest(string source, string destination, CancellationToken token)
    {
        using var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(stream);
        writer.Write(ManifestMagic);
        var parent = Path.GetDirectoryName(source)!;
        foreach (var path in FileTree.Enumerate(source))
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(parent, path);
            if (relative.Equals(ManifestName, StringComparison.OrdinalIgnoreCase))
                throw new IOException("扩展映像的顶层名称与权限清单冲突：" + path);
            EnsureNoReservedStream(path);
            var metadata = FileSafetyMetadata.Read(path);
            var descriptor = WindowsFullMetadata.ReadSecurity(path);
            writer.Write(relative.Length);
            writer.Write(System.Text.Encoding.Unicode.GetBytes(relative));
            writer.Write(metadata.LastWriteUtc.Ticks);
            writer.Write((int)metadata.Attributes);
            writer.Write(descriptor.Length);
            writer.Write(descriptor);
        }
    }

    internal static string ManifestPath(string directory) => Path.Combine(directory, ManifestName);

    private static (byte[] Descriptor, FileSafetyMetadata Metadata) Validate(
        string path, DateTime lastWrite, FileAttributes attributes, byte[] descriptor)
    {
        const FileAttributes allowed = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.Directory;
        if ((attributes & ~allowed) != 0 || attributes.HasFlag(FileAttributes.Directory) != Directory.Exists(path))
            throw new IOException("扩展映像成员属性无效：" + path);
        var parsed = new RawSecurityDescriptor(descriptor, 0);
        if (parsed.Owner is null || parsed.Group is null || parsed.SystemAcl is not null)
            throw new IOException("扩展映像权限描述不在支持范围：" + path);
        return (descriptor, new(lastWrite, attributes));
    }

    private static Dictionary<string, (byte[] Descriptor, FileSafetyMetadata Metadata)> ReadManifest(
        string manifest, string staging, string[] members, CancellationToken token)
    {
        // 只匹配实际提取的成员。清单字段不参与路径拼接或任意文件访问。
        var remaining = members.ToDictionary(path => Path.GetRelativePath(staging, path), StringComparer.Ordinal);
        var records = new Dictionary<string, (byte[], FileSafetyMetadata)>(StringComparer.Ordinal);
        using var stream = File.OpenRead(manifest);
        using var reader = new BinaryReader(stream);
        if (reader.ReadInt32() != ManifestMagic) throw new IOException("权限清单标识无效。");
        while (stream.Position < stream.Length)
        {
            token.ThrowIfCancellationRequested();
            var length = reader.ReadInt32();
            if (length is < 1 or > 32767) throw new IOException("权限清单成员名长度无效。");
            var name = System.Text.Encoding.Unicode.GetString(reader.ReadBytes(length * 2));
            if (!remaining.Remove(name, out var path)) throw new IOException("权限清单成员重复或无对应文件：" + name);
            var lastWrite = new DateTime(reader.ReadInt64(), DateTimeKind.Utc);
            var attributes = (FileAttributes)reader.ReadInt32();
            var size = reader.ReadInt32();
            if (size is < 20 or > MaximumDescriptorSize || size > stream.Length - stream.Position)
                throw new IOException("权限清单描述长度无效：" + name);
            records.Add(path, Validate(path, lastWrite, attributes, reader.ReadBytes(size)));
        }
        if (remaining.Count != 0) throw new IOException("权限清单缺少成员。");
        return records;
    }

    private static (byte[] Descriptor, FileSafetyMetadata Metadata) Read(string path)
    {
        using var stream = new FileStream(path + StreamName, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < Magic.Length + 12 + 20 || stream.Length > MaximumDescriptorSize + Magic.Length + 12)
            throw new IOException("扩展WIM权限描述长度无效：" + path);
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (!bytes.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new IOException("扩展WIM权限标记无效：" + path);
        var lastWrite = new DateTime(BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(Magic.Length)), DateTimeKind.Utc);
        var attributes = (FileAttributes)BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(Magic.Length + 8));
        return Validate(path, lastWrite, attributes, bytes.AsSpan(Magic.Length + 12).ToArray());
    }

    internal static void Restore(string staging, CancellationToken token)
    {
        var entries = new List<(string Path, byte[] Descriptor, FileSafetyMetadata Metadata)>();
        var manifest = ManifestPath(staging);
        var all = FileTree.Enumerate(staging).Skip(1).ToArray();
        foreach (var path in all)
        {
            token.ThrowIfCancellationRequested();
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("扩展映像不支持链接：" + path);
        }
        var hasManifest = File.Exists(manifest);
        var members = hasManifest ? all.Where(p => !VolumeAwarePathComparer.Instance.Equals(p, manifest)).ToArray() : all;
        var records = hasManifest ? ReadManifest(manifest, staging, members, token) : null;
        foreach (var path in members)
        {
            token.ThrowIfCancellationRequested();
            var (descriptor, metadata) = records is null ? Read(path) : records[path];
            entries.Add((path, descriptor, metadata));
        }
        if (hasManifest) File.Delete(manifest);
        if (entries.Count == 0) throw new IOException("扩展WIM没有可恢复成员");
        // 先清除内部流与恢复修改时间，再从父到子应用权限，避免提前收紧父目录阻止清理。
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!hasManifest) File.Delete(entry.Path + StreamName);
            if (entry.Metadata.Attributes.HasFlag(FileAttributes.Directory))
                Directory.SetLastWriteTimeUtc(entry.Path, entry.Metadata.LastWriteUtc);
            else File.SetLastWriteTimeUtc(entry.Path, entry.Metadata.LastWriteUtc);
            File.SetAttributes(entry.Path, entry.Metadata.Attributes);
        }
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            WindowsFullMetadata.ApplySecurity(entry.Path, entry.Descriptor);
        }
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (WindowsFullMetadata.SecurityFingerprint(entry.Path) != WindowsFullMetadata.SecurityFingerprint(entry.Descriptor))
                throw new IOException("扩展WIM权限保真证明失败：" + entry.Path);
        }
    }
}
