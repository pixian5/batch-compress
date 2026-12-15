using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：Linux读租约阻止新的写打开；命名空间仍须逐次核对inode，租约被请求打破时拒绝后处理。
internal sealed class LinuxProtectedFile : ProtectedFile
{
    private static readonly Lazy<PosixSignalRegistration> Signal = new(() =>
        PosixSignalRegistration.Create((PosixSignal)29, context => context.Cancel = true));
    private readonly string _path;
    private readonly bool _directory;
    private readonly SafeFileHandle _handle;
    private readonly FileStream? _stream;
    private readonly Identity _identity;
    private bool _disposed;
    internal override Stream? Stream => _stream;
    internal sealed record DirectoryIdentity(uint Major, uint Minor, ulong Inode, ushort Mode, long Modified, uint Nanoseconds);
    internal DirectoryIdentity StagedIdentity => new(_identity.Major, _identity.Minor, _identity.Inode,
        _identity.Mode, _identity.Modified, _identity.Nanoseconds);

    internal LinuxProtectedFile(string path, bool directory, bool delete)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        _ = Signal.Value;
        _path = path; _directory = directory;
        var fd = Open(path, 0x80000 | 0x20000 | (directory ? 0x10000 : 0)); // 只读、禁止跟随链接、关闭时不继承。
        if (fd < 0) throw Error(path);
        _handle = new SafeFileHandle((IntPtr)fd, true);
        try
        {
            if (Statx(fd, "", 0x1000, 0x7ff, out _identity) != 0) throw Error(path);
            if (!directory)
            {
                if (Fcntl(fd, 1024, 0) != 0) throw Error("文件系统不支持读租约或文件已被写打开：" + path);
                _stream = new FileStream(_handle, FileAccess.Read);
            }
        }
        catch { _handle.Dispose(); throw; }
    }

    internal override void Validate()
    {
        if (_disposed) return;
        if (!_directory && Fcntl(_handle.DangerousGetHandle().ToInt32(), 1025, 0) != 0)
            throw new IOException($"文件读租约已被请求解除，保留来源：{_path}");
        ValidatePath(_path);
    }
    private void ValidatePath(string path)
    {
        if (Statx(-100, path, 0x100, 0x7ff, out var current) != 0 ||
            current.Inode != _identity.Inode || current.Major != _identity.Major || current.Minor != _identity.Minor ||
            current.Mode != _identity.Mode) throw new IOException($"已验证文件路径身份变化：{path}");
    }
    internal override void Delete()
    {
        Validate();
        if ((_directory ? Rmdir(_path) : Unlink(_path)) != 0) throw Error(_path);
    }

    // Linux 跨父目录移动时需要更新目录的 .. 项。只操作本任务的暂存目录，
    // 通过同一打开句柄归还权限，移动成功或异常时都不按旧路径重新查找目录。
    internal void WithWritableStagedDirectory(string path, Action<SafeFileHandle> action)
    {
        if (!_directory || _disposed) throw new InvalidOperationException("暂存目录句柄无效");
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
    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_directory) Fcntl(_handle.DangerousGetHandle().ToInt32(), 1024, 2);
        _stream?.Dispose(); _handle.Dispose();
    }
    private static IOException Error(string path)
    {
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        return new IOException($"Linux文件保护失败：系统错误 {error.NativeErrorCode}，{error.Message}，{path}", error);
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
    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)] private static extern int Fcntl(int fd, int command, int value);
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)] private static extern int Statx(int fd, string path, int flags, uint mask, out Identity identity);
    [DllImport("libc", EntryPoint = "unlink", SetLastError = true)] private static extern int Unlink(string path);
    [DllImport("libc", EntryPoint = "rmdir", SetLastError = true)] private static extern int Rmdir(string path);
}
