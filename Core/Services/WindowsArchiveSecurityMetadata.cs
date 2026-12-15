using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Buffers.Binary;
using System.Security.AccessControl;
using System.Threading;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：7-Zip可能丢弃继承来源标志。扩展WIM给每个成员附加原始权限描述，
// 恢复时先完整校验标记，再删除内部流并应用权限；实际输出仍须通过逐成员证明。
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

    internal static void Write(string source, string target)
    {
        var descriptor = WindowsFullMetadata.ReadSecurity(source);
        var metadata = FileSafetyMetadata.Read(source);
        using var stream = new FileStream(target + StreamName, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(Magic);
        Span<byte> attributes = stackalloc byte[12];
        BinaryPrimitives.WriteInt64LittleEndian(attributes, metadata.LastWriteUtc.Ticks);
        BinaryPrimitives.WriteInt32LittleEndian(attributes[8..], (int)metadata.Attributes);
        stream.Write(attributes);
        stream.Write(descriptor);
    }

    // 只读解析冻结清单时同样验证权限描述，不能在唯一的冻结副本上删除内部流。
    internal static (byte[] Descriptor, FileSafetyMetadata Metadata) Read(string path)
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
        const FileAttributes allowed = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.Directory;
        if ((attributes & ~allowed) != 0 || attributes.HasFlag(FileAttributes.Directory) != Directory.Exists(path))
            throw new IOException("扩展WIM成员属性无效：" + path);
        var descriptor = bytes.AsSpan(Magic.Length + 12).ToArray();
        var parsed = new RawSecurityDescriptor(descriptor, 0);
        if (parsed.Owner is null || parsed.Group is null || parsed.SystemAcl is not null)
            throw new IOException("扩展WIM权限描述不在支持范围：" + path);
        return (descriptor, new(lastWrite, attributes));
    }

    internal static void Restore(string staging, CancellationToken token)
    {
        var entries = new List<(string Path, byte[] Descriptor, FileSafetyMetadata Metadata)>();
        foreach (var path in CompressionSourceSnapshot.Enumerate(staging).Skip(1))
        {
            token.ThrowIfCancellationRequested();
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("扩展WIM不支持链接：" + path);
            // 先读完并检查所有成员，缺失/畸形标记不能被当成普通WIM静默降级。
            var (descriptor, metadata) = Read(path);
            entries.Add((path, descriptor, metadata));
        }
        if (entries.Count == 0) throw new IOException("扩展WIM没有可恢复成员");
        // 先清除内部流与恢复修改时间，再从父到子应用权限，避免提前收紧父目录阻止清理。
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            File.Delete(entry.Path + StreamName);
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
