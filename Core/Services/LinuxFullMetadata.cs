using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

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
        // 这里只接收新建的私有副本。只读模式和访问 ACL 都可能撤销写权限，先复制用户属性。
        if (Chown(path, User, Group) != 0) throw Error(path, "设置所有者");
        foreach (var pair in Attributes.OrderBy(pair => pair.Key == "system.posix_acl_access"))
            if (Set(path, pair.Key, pair.Value, (nuint)pair.Value.Length, 0) != 0) throw Error(path, "写入属性 " + pair.Key);
        if (Chmod(path, Mode) != 0) throw Error(path, "还原权限");
        if (Read(path).Fingerprint() != Fingerprint()) throw new IOException("Linux完整元数据复制校验失败：" + path);
    }
    internal static int VerifyExtractedAttributes(string path, bool directory, Dictionary<string, byte[]> expected)
    {
        var before = Read(path);
        var missing = expected.Where(pair => directory && pair.Key.StartsWith("user.", StringComparison.Ordinal) &&
            !before.Attributes.ContainsKey(pair.Key)).ToArray();
        if (missing.Length > 0)
        {
            using var staged = new LinuxProtectedFile(path, directory: true, delete: false);
            staged.WithWritableStagedDirectory(path, handle =>
            {
                foreach (var (name, value) in missing)
                {
                    // 仅新增缺少的 user.* 属性。若有其他写入者抢先创建，拒绝覆盖。
                    if (!name.StartsWith("user.", StringComparison.Ordinal) || name.Contains((char)0))
                        throw new IOException("无效的目录用户属性名：" + path);
                    if (SetOnHandle(handle, name, value, (nuint)value.Length, 1) != 0) throw Error(path, "补写目录属性 " + name);
                }
            });
        }
        var actual = missing.Length == 0 ? before : Read(path);
        if (actual.Mode != before.Mode || actual.User != before.User || actual.Group != before.Group ||
            before.Attributes.Concat(expected).Any(pair => !actual.Attributes.TryGetValue(pair.Key, out var value) ||
                !value.AsSpan().SequenceEqual(pair.Value)))
            throw new IOException("成员权限或扩展属性还原校验失败：" + path);
        return missing.Length;
    }

    internal static void SetTestAttribute(string path, string name, byte[] value)
    { if (Set(path, name, value, (nuint)value.Length, 0) != 0) throw Error(path); }
    private static IOException Error(string path, string operation = "读取元数据")
    {
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        return new IOException($"Linux完整元数据操作失败：{operation}，系统错误 {error.NativeErrorCode}，{error.Message}，路径：{path}", error);
    }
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
    [DllImport("libc", EntryPoint = "fsetxattr", SetLastError = true)] private static extern int SetOnHandle(SafeFileHandle fd, string name, byte[] value, nuint length, int flags);
    [DllImport("libc", EntryPoint = "chown", SetLastError = true)] private static extern int Chown(string path, uint user, uint group);
    [DllImport("libc", EntryPoint = "chmod", SetLastError = true)] private static extern int Chmod(string path, uint mode);
}
