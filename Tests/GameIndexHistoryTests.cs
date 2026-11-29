using Nexus.Pc;

internal static class GameIndexHistoryTests
{
    static FileStream Temp() => new(Path.Combine(Path.GetTempPath(),"index-history-test-"+Guid.NewGuid().ToString("N")),
        FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose);
    internal static void Run()
    {
        using var depths=Temp();using var pages=Temp();
        using var history=new SolidGameIndexHistory(depths,pages,2,8192,128);
        using var directory=new MemoryStream();using var huffman=new MemoryStream();
        const int count=99516;const long prefix=0x4000,large=700L*1024*1024;
        var rows=new SolidGameIndex.Rows(directory,pages,huffman,history,prefix+count+large);
        for(int i=0;i<count;i++)rows.Add(0,1,20000+(i%2)*10000);
        rows.Add(1,large,40000);
        rows.Finish();
        // Old spans have left both small caches. Their metadata is still in
        // FileStream's private buffer until the random-access reader flushes it.
        foreach (int i in new[]{0,1,510,511,512,511,40123,65535,2,count-1,0}) {
            var found=history.At(prefix+i);
            if(found.Start!=prefix+i || found.End!=prefix+i+1 || found.Origin!=20000+(i%2)*10000 || found.Kind!=0 ||
               history.Max(prefix+i,prefix+i+1,3)!=0)throw new Exception("Incorrect distant compression index reference.");
        }
        var last=history.At(prefix+count+large-1);
        if(last.Start!=prefix+count || last.Kind!=1 || last.Origin!=40000)throw new Exception("Large span index lookup failed.");
        TestLookupPages();
        Console.WriteLine("Compression index history passed recent, evicted, boundary-crossing and old buffered-file lookups.");
    }
    static void TestLookupPages()
    {
        var folder = Directory.CreateTempSubdirectory("nexus-lookup-test-");
        try
        {
            using (var pages = new GameIndexLookupPages(folder.FullName, 1))
            {
                var rows = new SolidOrigin[256];
                const long start = 15L << 30;
                for (int i = 0; i < rows.Length; i++)
                {
                    uint kind = (uint)i % 4;
                    long origin = kind switch {0 => start + i, 1 => start - 800 - i, 2 => i * 5, _ => start - i - 1};
                    uint tree = kind == 2 ? uint.MaxValue - (uint)i * 3 : 0;
                    rows[i] = new(start + i * 4, start + i * 4 + 4, origin, kind, tree, i % 4);
                }
                pages.Store(3, rows);
                foreach (int i in Enumerable.Range(0, 256))
                    foreach (int offset in new[] {0, 3})
                        if (!pages.Find(3, start, rows[i].Start + offset, -1, out int index, out var found) ||
                            index != i || found != rows[i] ||
                            !pages.Find(3, start, rows[i].Start + offset, i, out _, out var known) || known != found)
                            throw new Exception("Mapped cold lookup failed to reproduce a stored span.");
                pages.Store(4099, rows);
                if (pages.Find(3, start, start, 0, out _, out _) ||
                    !pages.Find(4099, start, start, -1, out _, out _) ||
                    pages.Find(4099, start, rows[^1].End, -1, out _, out _))
                    throw new Exception("Wrapped lookup page identity was lost.");
                rows[8] = rows[8] with {Origin = start + (1L << 33)};
                pages.Store(8195, rows);
                if (pages.Find(8195, start, start, -1, out _, out _))
                    throw new Exception("Unrepresentable cold page was cached.");
                using var unavailable = new GameIndexLookupPages(Path.Combine(folder.FullName,"missing"),1);
                unavailable.Store(1, rows);
                if (unavailable.Find(1,start,start,0,out _,out _))
                    throw new Exception("Unavailable temporary cache reported data.");
            }
            if (folder.EnumerateFileSystemInfos().Any()) throw new Exception("Temporary lookup file left behind.");
        }
        finally { folder.Delete(true); }
    }
}
