// GPT-6, 2026-12-12：跳过整项与只跳过部分环境检查分别计数，避免出现 SKIP 后仍打印 PASS。
internal static partial class Program
{
    private static readonly List<string> SkippedChecks = [];

    private sealed class TestSkippedException(string reason) : Exception(reason);

    private static void SkipCheck(string reason)
    {
        SkippedChecks.Add(reason);
        Console.WriteLine($"SKIP-CHECK {reason}");
    }
}
