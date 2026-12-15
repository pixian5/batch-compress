using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BatchCompress.Avalonia.Core.Services;

// 只在移动或补写只读暂存目录的短暂操作中持有句柄，确保权限恢复到同一目录。
internal sealed class LinuxStagedDirectory : IDisposable
{
    private readonly SafeFileHandle _handle;
    private readonly Identity _identity;
    internal sealed record DirectoryIdentity(uint Major, uint Minor, ulong Inode, ushort Mode, long Modified, uint Nanoseconds);
    internal DirectoryIdentity StagedIdentity => new(_identity.Major, _identity.Minor, _identity.Inode,
        _identity.Mode, _identity.Modified, _identity.Nanoseconds);

    internal LinuxStagedDirectory(string path)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var fd = Open(path, 0x80000 | 0x20000 | 0x10000); // 只读目录、禁止跟随链接、关闭时不继承。
        if (fd < 0) throw Error(path);
        _handle = new SafeFileHandle((IntPtr)fd, true);
        try
        {
            if (Statx(fd, "", 0x1000, 0x7ff, out _identity) != 0) throw Error(path);
        }
        catch { _handle.Dispose(); throw; }
    }

    private void ValidatePath(string path)
    {
        if (Statx(-100, path, 0x100, 0x7ff, out var current) != 0 ||
            current.Inode != _identity.Inode || current.Major != _identity.Major || current.Minor != _identity.Minor ||
            current.Mode != _identity.Mode) throw new IOException($"已验证文件路径身份变化：{path}");
    }
    // Linux 跨父目录移动时需要更新目录的 .. 项。只操作本任务的暂存目录，
    // 通过同一打开句柄归还权限，移动成功或异常时都不按旧路径重新查找目录。
    internal void WithWritableStagedDirectory(string path, Action<SafeFileHandle> action)
    {
        if (_handle.IsClosed) throw new InvalidOperationException("暂存目录句柄无效");
        ValidatePath(path);
        var mode = (uint)(_identity.Mode & 0xfff);
        const uint write = (uint)UnixFileMode.UserWrite;
        if ((mode & write) != 0)
        {
            action(_handle);
            return;
        }
        if (Fchmod(_handle, mode | write) != 0) throw Error("暂存目录无法临时写入：" + path);
        try { action(_handle); }
        finally
        {
            if (Fchmod(_handle, mode) != 0) throw Error("暂存目录还原权限失败：" + path);
        }
    }
    public void Dispose() => _handle.Dispose();
    private static IOException Error(string path)
    {
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        return new IOException($"Linux暂存目录操作失败：系统错误 {error.NativeErrorCode}，{error.Message}，{path}", error);
    }
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Identity
    {
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(112)] public long Modified;
        [FieldOffset(120)] public uint Nanoseconds;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
    }
    [DllImport("libc", EntryPoint = "open", SetLastError = true)] private static extern int Open(string path, int flags);
    [DllImport("libc", EntryPoint = "fchmod", SetLastError = true)] private static extern int Fchmod(SafeFileHandle fd, uint mode);
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)] private static extern int Statx(int fd, string path, int flags, uint mask, out Identity identity);
}
