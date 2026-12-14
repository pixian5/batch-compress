using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：Linux按原字节保存扩展属性（包含POSIX ACL）、权限和数值所有者，无法读取/设置时拒绝声称完整。
internal sealed record LinuxFullMetadata(uint User, uint Group, ushort Mode, IReadOnlyDictionary<string, byte[]> Attributes)
{
    internal static LinuxFullMetadata Read(string path)
    {
        if (Statx(-100, path, 0x100, 0x7ff, out var stat) != 0) throw Error(path);
        // 普通文件及目录之外的成员无法按本模式完整验证，尤其不能阻塞读取FIFO。
        var type = stat.Mode & 0xf000;
        if (type is not (0x8000 or 0x4000) || type == 0x8000 && stat.Links > 1)
            throw new NotSupportedException("扩展数据模式不支持链接或特殊文件：" + path);
        var length = List(path, null, 0);
        if (length < 0) throw Error(path);
        var names = new byte[checked((int)length)];
        if (length > 0 && List(path, names, (nuint)names.Length) != length) throw Error(path);
        var attrs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var name in Encoding.UTF8.GetString(names).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var size = Get(path, name, null, 0);
            if (size < 0) throw Error(path);
            var value = new byte[checked((int)size)];
            if (Get(path, name, value, (nuint)value.Length) != size) throw Error(path);
            attrs.Add(name, value);
        }
        return new(stat.User, stat.Group, (ushort)(stat.Mode & 0xfff), attrs);
    }
    internal string Fingerprint() => $"{User}:{Group}:{Mode}:" + string.Join(";", Attributes.OrderBy(pair => pair.Key, StringComparer.Ordinal)
        .Select(pair => Convert.ToBase64String(Encoding.UTF8.GetBytes(pair.Key)) + "=" + Convert.ToBase64String(pair.Value)));
    internal void Apply(string path)
    {
        if (Chown(path, User, Group) != 0 || Chmod(path, Mode) != 0) throw Error(path);
        foreach (var pair in Attributes)
            if (Set(path, pair.Key, pair.Value, (nuint)pair.Value.Length, 0) != 0) throw Error(path);
        if (Read(path).Fingerprint() != Fingerprint()) throw new IOException("Linux完整元数据复制校验失败：" + path);
    }
    internal static void SetTestAttribute(string path, string name, byte[] value)
    { if (Set(path, name, value, (nuint)value.Length, 0) != 0) throw Error(path); }
    private static IOException Error(string path) => new("Linux完整元数据操作失败：" + path, new Win32Exception(Marshal.GetLastPInvokeError()));
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Identity
    {
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint User;
        [FieldOffset(24)] public uint Group;
        [FieldOffset(28)] public ushort Mode;
    }
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)] private static extern int Statx(int fd, string path, int flags, uint mask, out Identity identity);
    [DllImport("libc", EntryPoint = "listxattr", SetLastError = true)] private static extern nint List(string path, byte[]? names, nuint length);
    [DllImport("libc", EntryPoint = "getxattr", SetLastError = true)] private static extern nint Get(string path, string name, byte[]? value, nuint length);
    [DllImport("libc", EntryPoint = "setxattr", SetLastError = true)] private static extern int Set(string path, string name, byte[] value, nuint length, int flags);
    [DllImport("libc", EntryPoint = "chown", SetLastError = true)] private static extern int Chown(string path, uint user, uint group);
    [DllImport("libc", EntryPoint = "chmod", SetLastError = true)] private static extern int Chmod(string path, uint mode);
}
