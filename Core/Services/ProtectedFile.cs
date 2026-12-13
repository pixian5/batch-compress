using System;
using System.IO;

namespace BatchCompress.Avalonia.Core.Services;

internal abstract class ProtectedFile : IDisposable
{
    internal abstract Stream? Stream { get; }
    internal abstract void Delete();
    internal virtual void Validate() { }
    public abstract void Dispose();
    internal static ProtectedFile Open(string path, bool directory, bool delete) => OperatingSystem.IsWindows()
        ? new WindowsProtectedFile(path, directory, delete) : new LinuxProtectedFile(path, directory, delete);
}
