using System;
using System.IO;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6, 2026-12-13：新服务器账号没有预建桌面目录也必须能安全登记恢复记录。
internal static class ApplicationDataDirectory
{
    internal static string ResolveLocalDataRoot()
    {
        if (OperatingSystem.IsLinux())
        {
            var configured = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            // XDG 规定相对路径无效；忽略它并回到用户主目录，不写入工作目录。
            if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured))
                return Path.GetFullPath(configured);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(home) || !Path.IsPathFullyQualified(home))
                throw new IOException("找不到绝对用户主目录，无法定位应用数据目录。");
            return Path.Combine(home, ".local", "share");
        }
        var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(data) || !Path.IsPathFullyQualified(data))
            throw new IOException("找不到本机应用数据目录，无法登记解压恢复记录。");
        return Path.GetFullPath(data);
    }

    internal static void CreatePrivate(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
