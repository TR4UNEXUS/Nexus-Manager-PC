using Nexus.IO;
using System.IO.MemoryMappedFiles;

namespace Nexus.Pc;

// An optional temporary cache of older span pages. A random lookup can
// binary-search fixed-width entries directly, without reading and decoding
// the 256 variable-length entries used in the published Switch index.
internal sealed unsafe class GameIndexLookupPages : IDisposable
{
    const int Rows = 256, PageBytes = Rows * 8, PagesPerSegment = 4096;
    const int SegmentBytes = PageBytes * PagesPerSegment;
    const uint EndMask = (1u << 27) - 1;
    struct Entry { public uint EndFlags, Argument; }

    sealed class Segment : IDisposable
    {
        FileStream? file;
        MemoryMappedFile? mapping;
        MemoryMappedViewAccessor? view;
        public byte* Pointer;
        public readonly int[] Tags = new int[PagesPerSegment];
        public readonly long[] SourceBases = new long[PagesPerSegment];
        public readonly uint[] TreeBases = new uint[PagesPerSegment];

        public Segment(string folder)
        {
            try
            {
                string path = Path.Combine(folder, "nexus-index-cache-" + Guid.NewGuid().ToString("N") + ".tmp");
                file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1,
                    FileOptions.DeleteOnClose | FileOptions.RandomAccess);
                file.SetLength(SegmentBytes);
                mapping = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.ReadWrite,
                    HandleInheritability.None, leaveOpen: true);
                view = mapping.CreateViewAccessor(0, SegmentBytes, MemoryMappedFileAccess.ReadWrite);
                byte* address = null;
                view.SafeMemoryMappedViewHandle.AcquirePointer(ref address);
                Pointer = address + view.PointerOffset;
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            if (Pointer != null)
            {
                view!.SafeMemoryMappedViewHandle.ReleasePointer();
                Pointer = null;
            }
            view?.Dispose();
            mapping?.Dispose();
            file?.Dispose();
        }
    }

    readonly Segment?[] segments;
    readonly string folder;
    readonly int slots;
    bool stopped;

    public static GameIndexLookupPages Create(int retainedPages)
    {
        string folder = Path.GetTempPath();
        int count = 0;
        if (Environment.Is64BitProcess && retainedPages >= 8192)
        {
            try
            {
                long free = VolumeSpace.ForPath(folder).AvailableFreeSpace;
                count = (int)(Math.Min(2L << 30, free / 16) / SegmentBytes);
            }
            catch (Exception e) when (CanDisable(e)) { }
        }
        return new(folder, count);
    }

    internal GameIndexLookupPages(string folder, int segmentCount)
    {
        this.folder = folder;
        segments = new Segment?[segmentCount];
        slots = checked(segmentCount * PagesPerSegment);
    }

    static bool CanDisable(Exception e) =>
        e is IOException or UnauthorizedAccessException or OutOfMemoryException or PlatformNotSupportedException;

    public void Store(int ordinal, ReadOnlySpan<SolidOrigin> runs)
    {
        if (stopped || slots == 0 || runs.Length != Rows) return;
        long start = runs[0].Start;
        if (runs[^1].End - start > EndMask) return;
        int slot = ordinal % slots, segmentIndex = slot / PagesPerSegment, cell = slot % PagesPerSegment;
        Segment? segment = segments[segmentIndex];
        if (segment == null)
        {
            try { segment = segments[segmentIndex] = new Segment(folder); }
            catch (Exception e) when (CanDisable(e)) { Dispose(); return; }
        }
        if (segment.Tags[cell] == ordinal + 1) return;
        // Mark the slot invalid until every extent can be represented. Very
        // wide deltas continue through the existing lossless history reader.
        segment.Tags[cell] = 0;
        var entries = (Entry*)(segment.Pointer + cell * PageBytes);
        long sourceBase = -1, treeBase = -1;
        for (int i = 0; i < Rows; i++)
        {
            var run = runs[i];
            if (run.Depth > 7) return;
            uint argument;
            if (run.Kind < 2)
            {
                if (sourceBase < 0) sourceBase = run.Origin;
                long delta = run.Origin - sourceBase;
                if (delta < int.MinValue || delta > int.MaxValue) return;
                argument = (uint)delta;
            }
            else if (run.Kind == 2)
            {
                if (treeBase < 0) treeBase = run.Huff;
                long delta = run.Huff - treeBase;
                if (run.Origin > 0x1ffff || delta < -16384 || delta > 16383) return;
                argument = ((uint)delta << 17) | (uint)run.Origin;
            }
            else
            {
                long distance = run.Start - run.Origin;
                if (distance < 1 || distance > uint.MaxValue) return;
                argument = (uint)distance;
            }
            entries[i] = new Entry {
                EndFlags = (uint)(run.End - start) | (run.Kind << 27) | ((uint)run.Depth << 29),
                Argument = argument
            };
        }
        segment.SourceBases[cell] = sourceBase;
        segment.TreeBases[cell] = (uint)treeBase;
        segment.Tags[cell] = ordinal + 1;
    }

    public bool Find(int ordinal, long pageStart, long position, int knownIndex, out int index, out SolidOrigin result)
    {
        index = 0;
        result = default;
        if (stopped || slots == 0) return false;
        int slot = ordinal % slots, cell = slot % PagesPerSegment;
        var segment = segments[slot / PagesPerSegment];
        if (segment == null || segment.Tags[cell] != ordinal + 1) return false;
        var entries = (Entry*)(segment.Pointer + cell * PageBytes);
        if (knownIndex < 0)
        {
            long relative = position - pageStart;
            if (relative < 0 || relative > EndMask) return false;
            int low = 0, high = Rows;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if ((entries[mid].EndFlags & EndMask) <= (uint)relative) low = mid + 1;
                else high = mid;
            }
            index = low;
        }
        else index = knownIndex;
        if ((uint)index >= Rows) return false;
        var entry = entries[index];
        long start = pageStart + (index == 0 ? 0 : entries[index - 1].EndFlags & EndMask);
        uint kind = (entry.EndFlags >> 27) & 3, tree = 0;
        long origin;
        if (kind < 2) origin = segment.SourceBases[cell] + (int)entry.Argument;
        else if (kind == 2)
        {
            tree = (uint)((long)segment.TreeBases[cell] + ((int)entry.Argument >> 17));
            origin = entry.Argument & 0x1ffff;
        }
        else origin = start - entry.Argument;
        result = new(start, pageStart + (entry.EndFlags & EndMask), origin, kind, tree, (int)(entry.EndFlags >> 29));
        return true;
    }

    public void Dispose()
    {
        if (stopped) return;
        stopped = true;
        foreach (var segment in segments) segment?.Dispose();
    }
}
