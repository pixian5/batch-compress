using BatchCompress.Avalonia.Core.Services;

// GPT-6：性能探针的内存生命周期辅助方法独立成 partial 文件，避免单文件超过工程守护上限。
internal static partial class Program
{
    private static void CollectGarbageForMeasurement()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // 记录 GC 堆快照用于判断清单释放后的常驻对象变化，不替代完整内存分析器。
    private static GcMemorySnapshot ReadGcMemorySnapshot()
    {
        var info = GC.GetGCMemoryInfo();
        return new GcMemorySnapshot(
            GC.GetTotalMemory(forceFullCollection: false),
            info.HeapSizeBytes,
            info.FragmentedBytes,
            info.TotalCommittedBytes,
            info.MemoryLoadBytes,
            info.PinnedObjectsCount,
            info.FinalizationPendingCount);
    }

    private sealed record GcMemorySnapshot(
        long ManagedBytes, long HeapSizeBytes, long FragmentedBytes, long TotalCommittedBytes,
        long MemoryLoadBytes, long PinnedObjects, long FinalizationPending);
}
