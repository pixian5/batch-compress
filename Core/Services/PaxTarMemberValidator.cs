using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：GNU PAX的ACL值包含换行、扩展属性包含二进制；必须按记录字节长度解析，不能按行拆分。
// 本验证器只接受普通文件和目录。记录原始属性所在的扩展头，供提取后复核。
internal static class PaxTarMemberValidator
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private const int BlockSize = 512;
    private const int MaxExtendedHeader = 16 * 1024 * 1024;

    internal readonly record struct MetadataHeader(string Target, bool Directory, long Offset, int Size);
    private const string AttributePrefix = "SCHILY.xattr.";

    internal static async Task ValidateAsync(string archive, string output, CancellationToken token,
        List<MetadataHeader>? metadata = null)
    {
        await using var stream = File.OpenRead(archive);
        var header = new byte[BlockSize];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var root = Path.GetFullPath(output);
        Dictionary<string, byte[]>? pending = null;
        long pendingOffset = 0;
        int pendingSize = 0;
        while (stream.Position < stream.Length)
        {
            token.ThrowIfCancellationRequested();
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            if (header.All(value => value == 0))
            {
                if (pending is not null) throw Invalid("孤立的PAX扩展头");
                if (stream.Length - stream.Position < BlockSize) throw Invalid("缺少第二个TAR结束块");
                // 归档尾部只能为零填充，不能夹带另一个未校验的归档。
                while (stream.Position < stream.Length)
                {
                    var count = await stream.ReadAsync(header, token).ConfigureAwait(false);
                    if (header.AsSpan(0, count).IndexOfAnyExcept((byte)0) >= 0) throw Invalid("尾部含非零数据");
                }
                return;
            }
            VerifyChecksum(header);
            var type = header[156];
            var size = ReadNumber(header.AsSpan(124, 12));
            var magic = ReadText(header.AsSpan(257, 6));
            if (magic is not ("ustar" or "")) throw Invalid("未支持的TAR头类型");

            if (type == (byte)'g') throw Invalid("不支持可能改写成员名称的全局PAX头");
            if (type == (byte)'x')
            {
                if (size > MaxExtendedHeader) throw Invalid("PAX扩展头超过16MiB上限");
                EnsureBody(stream, size);
                pendingOffset = stream.Position;
                pendingSize = (int)size;
                var body = new byte[(int)size];
                await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
                stream.Position += PaddedSize(size) - size;
                var attributes = ParseRecords(body);
                if (pending is not null) throw Invalid("重复的PAX成员扩展头");
                pending = attributes;
                continue;
            }
            if (type is not (0 or (byte)'0' or (byte)'5')) throw Invalid("不支持链接或特殊成员");
            // 长UTF-8路径可能在兼容头中被按字节截断；存在PAX path时只解释完整路径。
            var name = pending is not null && pending.TryGetValue("path", out var fullPath)
                ? StrictUtf8.GetString(fullPath) : ReadText(header.AsSpan(0, 100));
            if ((pending is null || !pending.ContainsKey("path")) && magic == "ustar")
            {
                var prefix = ReadText(header.AsSpan(345, 155));
                if (prefix.Length > 0) name = prefix + "/" + name;
            }
            if (pending is not null)
            {
                if (pending.TryGetValue("size", out var bytes) &&
                    (!long.TryParse(Encoding.ASCII.GetString(bytes), NumberStyles.None, CultureInfo.InvariantCulture, out size) || size < 0))
                    throw Invalid("无效的PAX成员大小");
                if (pending.ContainsKey("linkpath")) throw Invalid("普通成员不能指定链接目标");
            }
            if (name.Length == 0 || name.Contains((char)0) || Path.IsPathRooted(name) || name.Split('/').Contains(".."))
                throw Invalid("成员路径越界：" + name);
            var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, name)));
            if (!FileSystemPathIdentity.IsStrictDescendant(target, root, root) || !seen.Add(target))
                throw Invalid("成员路径越界或重复：" + name);
            if (type == (byte)'5' && size != 0) throw Invalid("目录携带文件内容");
            if (pending is not null && pending.Keys.Any(IsRawAttribute))
                metadata?.Add(new(target, type == (byte)'5', pendingOffset, pendingSize));
            pending = null;
            EnsureBody(stream, size);
            stream.Position += PaddedSize(size);
        }
        throw Invalid("缺少TAR结束块");
    }

    private static bool IsRawAttribute(string key) => key.StartsWith(AttributePrefix, StringComparison.Ordinal);

    // GNU tar 可能在设置只读目录的用户属性失败时仍返回 0。按已验证的偏移逐个读取，
    // 避免积攒所有二进制属性。仅补写私有暂存树缺少的用户属性，不接管系统属性。
    internal static async Task VerifyMetadataAsync(string archive, List<MetadataHeader> metadata,
        Action<string>? log, CancellationToken token)
    {
        if (metadata.Count == 0) return;
        await using var stream = File.OpenRead(archive);
        foreach (var entry in metadata)
        {
            token.ThrowIfCancellationRequested();
            stream.Position = entry.Offset;
            var body = new byte[entry.Size];
            await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
            var expected = ParseRecords(body).Where(pair => IsRawAttribute(pair.Key))
                .ToDictionary(pair => pair.Key[AttributePrefix.Length..], pair => pair.Value, StringComparer.Ordinal);
            var path = entry.Target;
            if (Directory.Exists(path) != entry.Directory || !string.Equals(path, FileSystemPathIdentity.ResolveBestEffort(path), StringComparison.Ordinal))
                throw Invalid("暂存成员身份变化：" + path);
            var restored = LinuxFullMetadata.VerifyExtractedAttributes(path, entry.Directory, expected);
            if (restored > 0) log?.Invoke($"已补写并逐字节核对目录用户属性，数量 {restored}，位置 {path}");
        }
    }

    private static Dictionary<string, byte[]> ParseRecords(byte[] body)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var position = 0;
        while (position < body.Length)
        {
            var space = Array.IndexOf(body, (byte)' ', position);
            if (space < 0 || space - position > 9 ||
                !int.TryParse(Encoding.ASCII.GetString(body, position, space - position), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
                length <= space - position + 3 || length > body.Length - position || body[position + length - 1] != (byte)'\n')
                throw Invalid("PAX记录长度无效");
            var equal = Array.IndexOf(body, (byte)'=', space + 1, position + length - space - 2);
            if (equal <= space + 1) throw Invalid("PAX记录缺少属性名");
            var key = StrictUtf8.GetString(body, space + 1, equal - space - 1);
            if (key.Contains((char)0)) throw Invalid("PAX属性名含空字符");
            // 只接收本模式使用的标准元数据，拒绝会重解释文件类型/稀疏布局的私有扩展。
            if (key is not ("path" or "linkpath" or "size" or "uid" or "gid" or "uname" or "gname" or
                "mtime" or "atime" or "ctime" or "charset" or "hdrcharset" or "comment" or "SCHILY.acl.access" or "SCHILY.acl.default") &&
                !key.StartsWith("SCHILY.xattr.", StringComparison.Ordinal) && !key.StartsWith("LIBARCHIVE.xattr.", StringComparison.Ordinal))
                throw Invalid("未支持的PAX属性：" + key);
            if (!result.TryAdd(key, body.AsSpan(equal + 1, position + length - equal - 2).ToArray()))
                throw Invalid("PAX属性重复：" + key);
            position += length;
        }
        return result;
    }

    private static string ReadText(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        return StrictUtf8.GetString(end < 0 ? bytes : bytes[..end]);
    }
    private static long ReadNumber(ReadOnlySpan<byte> bytes)
    {
        long value = 0;
        if ((bytes[0] & 0x80) != 0)
        {
            if ((bytes[0] & 0x40) != 0) throw Invalid("不支持负数TAR大小");
            value = bytes[0] & 0x3f;
            foreach (var next in bytes[1..]) value = checked(value * 256 + next);
            return value;
        }
        var start = 0;
        var end = bytes.Length;
        while (start < end && bytes[start] is 0 or (byte)' ') start++;
        while (end > start && bytes[end - 1] is 0 or (byte)' ') end--;
        var text = bytes[start..end];
        foreach (var next in text)
        {
            if (next < '0' || next > '7') throw Invalid("TAR数字字段无效");
            value = checked(value * 8 + next - '0');
        }
        return value;
    }
    private static void VerifyChecksum(byte[] header)
    {
        var expected = ReadNumber(header.AsSpan(148, 8));
        var actual = header.Select((value, index) => index is >= 148 and < 156 ? 32 : (int)value).Sum();
        if (expected != actual) throw Invalid("TAR头校验和不符");
    }
    private static long PaddedSize(long size) => checked((size + BlockSize - 1) / BlockSize * BlockSize);
    private static void EnsureBody(FileStream stream, long size)
    {
        if (PaddedSize(size) > stream.Length - stream.Position) throw Invalid("TAR成员内容被截断");
    }
    private static IOException Invalid(string message) => new("扩展数据TAR验证失败：" + message);
}
