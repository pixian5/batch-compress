using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using BatchCompress.Avalonia.Localization;
using Microsoft.Win32.SafeHandles;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：主数据摘要不包含备用流；未支持的数据先保留来源，不把未复制的数据当成已归档。
internal readonly record struct FileSafetyMetadata(DateTime LastWriteUtc, FileAttributes Attributes)
{
    private const FileAttributes Tracked = FileAttributes.ReadOnly | FileAttributes.Hidden |
        FileAttributes.System | FileAttributes.Archive | FileAttributes.Directory;
    internal static FileSafetyMetadata Read(string path) => new(File.GetLastWriteTimeUtc(path), File.GetAttributes(path) & Tracked);
    internal void Verify(string path)
    {
        if (Read(path) != this) throw new IOException(LocalizationService.Instance.Strings.SafetySourceChanged + " " + path);
        EnsureNoAlternateStreams(path);
    }

    internal static void EnsureNoAlternateStreams(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var find = FindFirstStream(path, 0, out var data, 0);
        if (find.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 38) return; // 没有更多流；其他错误不能推定为普通文件。
            throw new IOException("无法枚举文件数据流：" + path, new Win32Exception(error));
        }
        do
        {
            if (data.Name != "::$DATA")
                throw new IOException(LocalizationService.Instance.Strings.SafetyUnsupportedStream + " " + path);
        } while (FindNextStream(find, out data));
        var lastError = Marshal.GetLastWin32Error();
        if (lastError != 38) throw new IOException("无法完整枚举文件数据流：" + path, new Win32Exception(lastError));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamData
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
    }
    private sealed class FindHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public FindHandle() : base(true) { }
        protected override bool ReleaseHandle() => FindClose(handle);
    }
    [DllImport("kernel32.dll", EntryPoint = "FindFirstStreamW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern FindHandle FindFirstStream(string path, int level, out StreamData data, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "FindNextStreamW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool FindNextStream(FindHandle handle, out StreamData data);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool FindClose(IntPtr handle);
}
