using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：WIM完整数据模式复制备用流，并显式保留所有者、组和DACL；失败即保留来源。
internal static class WindowsFullMetadata
{
    internal static void PreparePrivateExtractionDirectory(string path)
    {
        // 仅用于调用方新建的私有暂存目录。7-Zip恢复DACL/所有者要求子目录可写权限，
        // 从用户输出父目录继承的“修改”权限不足，且7-Zip可能不报告恢复权限失败。
        var directory = new DirectoryInfo(path);
        var security = directory.GetAccessControl();
        var user = WindowsIdentity.GetCurrent().User ?? throw new IOException("无法识别当前用户");
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);
    }

    internal static byte[] ReadSecurity(string path)
    {
        // EFS加密、重解析点及离线占位文件不属于可证明的访问权限/数据流范围。
        if ((File.GetAttributes(path) & (FileAttributes.Encrypted | FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
            throw new NotSupportedException("扩展数据模式不支持加密、链接或离线文件：" + path);
        GetFileSecurity(path, 7, null, 0, out var size);
        if (size == 0 || size > 1024 * 1024) throw Error(path);
        var bytes = new byte[size];
        if (!GetFileSecurity(path, 7, bytes, size, out _)) throw Error(path);
        return bytes;
    }

    internal static string SecurityFingerprint(string path) => SecurityFingerprint(ReadSecurity(path));

    internal static string SecurityFingerprint(byte[] descriptor)
    {
        var security = new RawSecurityDescriptor(descriptor, 0);
        // 仅忽略系统维护的自动继承状态；ACE继承来源及传播标志必须逐条保真。
        security.SetFlags(security.ControlFlags & ~(ControlFlags.DiscretionaryAclAutoInherited | ControlFlags.DiscretionaryAclAutoInheritRequired));
        return security.GetSddlForm(AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group);
    }

    internal static void ApplySecurity(string path, byte[] descriptor)
    {
        var desired = new RawSecurityDescriptor(descriptor, 0);
        var current = new RawSecurityDescriptor(ReadSecurity(path), 0);
        // 所有者/组相同时无需WRITE_OWNER权限；普通用户也能在自己拥有的目录保留DACL。
        // 真有所有权差异仍要求系统授权，失败不会降级为丢弃所有权。
        var info = 4u | (desired.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected) ? 0x80000000u : 0x20000000u);
        if (!Equals(desired.Owner, current.Owner)) info |= 1u;
        if (!Equals(desired.Group, current.Group)) info |= 2u;
        if (!SetFileSecurity(path, info, descriptor)) throw Error(path);
    }

    internal static void Copy(string source, string target, CancellationToken token)
    {
        CopyStreams(source, target, token);
        WindowsArchiveSecurityMetadata.Write(source, target);
        File.SetAttributes(target, File.GetAttributes(source));
        ApplySecurity(target, ReadSecurity(source));
    }

    // 恢复已有内部权限流的冻结文件时只复制全部数据流，仍支持大文件复制中途取消。
    internal static void CopyStreams(string source, string target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var cancelled = false;
        Progress callback = (_, _, _, _, _, _, _, _, _) => token.IsCancellationRequested ? 1u : 0u;
        if (!CopyFile(source, target, callback, IntPtr.Zero, ref cancelled, 1))
        {
            token.ThrowIfCancellationRequested();
            throw Error(source);
        }
        token.ThrowIfCancellationRequested();
    }

    private static IOException Error(string path)
    {
        // 原生错误码和系统原因直接写入主消息，命令行及阶段日志也能定位失败。
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        return new IOException($"Windows扩展数据与权限操作失败（错误码{error.NativeErrorCode}：{error.Message}）：{path}", error);
    }
    private delegate uint Progress(long total, long transferred, long streamSize, long streamTransferred,
        uint streamNumber, uint reason, IntPtr source, IntPtr destination, IntPtr data);
    [DllImport("advapi32.dll", EntryPoint = "GetFileSecurityW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileSecurity(string path, uint info, byte[]? descriptor, uint length, out uint needed);
    [DllImport("advapi32.dll", EntryPoint = "SetFileSecurityW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetFileSecurity(string path, uint info, byte[] descriptor);
    [DllImport("kernel32.dll", EntryPoint = "CopyFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CopyFile(string source, string target, Progress callback,
        IntPtr data, [MarshalAs(UnmanagedType.Bool)] ref bool cancel, uint flags);
}
