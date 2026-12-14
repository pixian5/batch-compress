using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers.Binary;

namespace BatchCompress.Avalonia.Core.Services;

// GPT-6：完整元数据和各备用流独立形成摘要，主数据相同不能代替完整数据证明。
internal static class FullDataFingerprint
{
    internal static async Task<string> ReadAsync(string path, CancellationToken token)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(digest, Encoding.UTF8.GetBytes(FullDataPolicy.Fingerprint(path)));
        if (OperatingSystem.IsWindows())
            foreach (var name in FileSafetyMetadata.AlternateStreams(path).Order(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                Append(digest, Encoding.UTF8.GetBytes(name));
                // GPT-6：来源保护器可能已持有DELETE访问；读取校验允许该已持有访问，不申请写权限。
                await using var stream = new FileStream(path + name, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                digest.AppendData(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
            }
        return Convert.ToHexString(digest.GetHashAndReset());
    }
    private static void Append(IncrementalHash digest, byte[] bytes)
    {
        Span<byte> length = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(length, bytes.Length);
        digest.AppendData(length); digest.AppendData(bytes);
    }
    internal static void Verify(string path, string expected, CancellationToken token)
    {
        if (ReadAsync(path, token).GetAwaiter().GetResult() != expected)
            throw new IOException("来源或输出完整数据发生变化：" + path);
    }
}
