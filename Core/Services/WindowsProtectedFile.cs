using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：删除按已验证的打开句柄执行；持有期间不允许另一进程写入、重命名或替换同一文件。
internal sealed class WindowsProtectedFile : ProtectedFile
{
    private readonly SafeFileHandle _handle;
    private readonly FileStream? _stream;
    internal override Stream? Stream => _stream;

    internal WindowsProtectedFile(string path, bool directory, bool allowDelete)
    {
        var access = (directory ? 0u : 0x80000000u) | (allowDelete ? 0x00010000u : 0);
        _handle = CreateFile(path, access, 1, IntPtr.Zero, 3, directory ? 0x02000000u : 0x08000000u, IntPtr.Zero);
        if (_handle.IsInvalid) { var error = Marshal.GetLastWin32Error(); _handle.Dispose(); throw new IOException($"无法保护文件：{path}", new Win32Exception(error)); }
        if (!directory) _stream = new FileStream(_handle, FileAccess.Read);
    }

    internal override void Delete()
    {
        var disposition = new FileDisposition { DeleteFile = true };
        if (!SetFileInformationByHandle(_handle, 4, ref disposition, (uint)Marshal.SizeOf<FileDisposition>()))
            throw new IOException("无法按已验证句柄删除来源。", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    public override void Dispose() { _stream?.Dispose(); _handle.Dispose(); }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDisposition { [MarshalAs(UnmanagedType.Bool)] public bool DeleteFile; }
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref FileDisposition information, uint size);
}
