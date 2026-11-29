using Microsoft.Win32.SafeHandles;

namespace Nexus.Pc;

// Producer-only metadata. Older runs are paged to a temporary file so that
// flattening distant references does not consume an entire Zstd window in RAM.
internal readonly record struct SolidOrigin(long Start,long End,long Origin,uint Huff,uint Flags)
{
    internal SolidOrigin(long start,long end,long origin,uint kind,uint huff,int depth)
        :this(start,end,origin,huff,kind|((uint)depth<<2)){}
    internal uint Kind => Flags&3;
    internal int Depth {get=>(int)(Flags>>2);init=>Flags=(Flags&3)|((uint)value<<2);}
}

internal sealed class SolidGameIndexHistory : IDisposable
{
    const int Block=256, StripeShift=13, MiB=1024*1024;
    readonly Stream depths,pages;
    readonly SafeFileHandle? pagesHandle, depthsHandle;
    readonly List<(long End,long At,int Bytes,int Max)> directory=[];
    SolidOrigin[] current=new SolidOrigin[Block];
    // Swap entire decoded pages into this ring as they are produced. Recent
    // matches are common even in very large single-frame NSZ files. Avoid
    // continually reading and decoding the compact USB-format representation.
    readonly SolidOrigin[][] recent;
    readonly (long Tag,SolidOrigin[] Data)[] cache;
    readonly (long Key,int First,int Last)[] stripes=new (long,int,int)[32768];
    readonly HistoryBytes recentEncoded,recentDepths;
    readonly GameIndexLookupPages lookup;
    readonly byte[] scratch=new byte[Block*30+(Block+1)/2];
    long encodedReadable,depthReadable;
    int used,maximum,lastPage,lastOffset;
    SolidOrigin last;
    static (int Pages,int Encoded,int Depths,int Cold) Budget()
    {
        // A 128 MiB logical Zstd window can contain millions of tiny literal
        // and match spans. Keep enough decoded history on roomy PCs to serve
        // the whole window in memory. Each live decoded page uses 8 KiB.
        var memory=GC.GetGCMemoryInfo();
        long available=memory.TotalAvailableMemoryBytes;
        if(memory.MemoryLoadBytes>0)
            available=Math.Min(available,Math.Max(0,memory.HighMemoryLoadThresholdBytes-memory.MemoryLoadBytes));
        return available switch {
            >=4096L*MiB => (49152,128*MiB,16*MiB,2048),
            >=2048L*MiB => (32768,96*MiB,12*MiB,1024),
            >= 768L*MiB => (16384,48*MiB,6*MiB,512),
            _ => (8192,16*MiB,2*MiB,128)
        };
    }
    public SolidGameIndexHistory(Stream depths,Stream pages):this(depths,pages,Budget()){}
    SolidGameIndexHistory(Stream depths,Stream pages,(int Pages,int Encoded,int Depths,int Cold) budget)
        :this(depths,pages,budget.Pages,budget.Encoded,budget.Depths,budget.Cold){}
    internal SolidGameIndexHistory(Stream depths,Stream pages,int retainedPages,int encodedBytes,int depthBytes,int coldPages=128)
    {
        this.depths=depths;this.pages=pages;
        ArgumentOutOfRangeException.ThrowIfLessThan(retainedPages,1);
        ArgumentOutOfRangeException.ThrowIfLessThan(encodedBytes,scratch.Length);
        ArgumentOutOfRangeException.ThrowIfLessThan(depthBytes,Block/2);
        recent=new SolidOrigin[retainedPages][];cache=new (long,SolidOrigin[])[coldPages];
        recentEncoded=new(encodedBytes);recentDepths=new(depthBytes);
        lookup=GameIndexLookupPages.Create(retainedPages);
        // Older pages are read with positional I/O. The append cursor and its
        // write buffer stay untouched as the compressor follows long matches.
        depthsHandle=(depths as FileStream)?.SafeFileHandle;
        pagesHandle=(pages as FileStream)?.SafeFileHandle;
    }
    // Allocate compact metadata in chunks. A small member only touches its
    // own pages even if the available RAM permits a much longer history.
    sealed class HistoryBytes(int capacity)
    {
        const int Shift=20,Chunk=1<<Shift,Mask=Chunk-1;
        readonly byte[][] chunks=new byte[(capacity+Mask)>>Shift][];
        public void Write(long offset,ReadOnlySpan<byte> bytes)
        {
            int slot=(int)(offset%capacity);
            while(!bytes.IsEmpty){
                int page=slot>>Shift,at=slot&Mask;
                var chunk=chunks[page]??=GC.AllocateUninitializedArray<byte>(Math.Min(Chunk,capacity-page*Chunk));
                int n=Math.Min(bytes.Length,chunk.Length-at);
                bytes[..n].CopyTo(chunk.AsSpan(at));bytes=bytes[n..];
                slot+=n;if(slot==capacity)slot=0;
            }
        }
        public bool Read(long end,long offset,Span<byte> bytes)
        {
            if(end-offset>capacity)return false;
            int slot=(int)(offset%capacity);
            while(!bytes.IsEmpty){
                var chunk=chunks[slot>>Shift];
                int at=slot&Mask,n=Math.Min(bytes.Length,chunk.Length-at);
                chunk.AsSpan(at,n).CopyTo(bytes);bytes=bytes[n..];
                slot+=n;if(slot==capacity)slot=0;
            }
            return true;
        }
    }
    static void Fetch(Stream file,SafeFileHandle? handle,HistoryBytes ring,long end,long at,Span<byte> dest,ref long readable)
    {
        if(ring.Read(end,at,dest))return;
        if(handle!=null){
            // RandomAccess bypasses FileStream buffering. Flush at most once
            // per append window when an older reference first reaches disk.
            if(at+dest.Length>readable){file.Flush();readable=end;}
            while(!dest.IsEmpty){
                int n=RandomAccess.Read(handle,dest,at);
                if(n==0)throw new EndOfStreamException("Truncated temporary game index history.");
                at+=n;dest=dest[n..];
            }
        }else{
            long restore=file.Position;
            try{file.Position=at;file.ReadExactly(dest);}finally{file.Position=restore;}
        }
    }

    public void Append(SolidOrigin r)
    {
        current[used++]=r;
        maximum=Math.Max(maximum,r.Depth);
    }
    public void Commit(ReadOnlySpan<byte> page)
    {
        // Reference the same compact pages that will go in the final index.
        // Only four extra bits of chain-depth history per run go to disk.
        int depthBytes=(used+1)/2;
        scratch.AsSpan(0,depthBytes).Clear();
        for(int i=0;i<used;i++) {
            if(current[i].Depth>15)throw new InvalidDataException("Compressed game index exceeds its depth limit.");
            scratch[i/2]|=(byte)(current[i].Depth<<(4*(i%2)));
        }
        int ordinal=directory.Count;
        long depthAt=(long)ordinal*(Block/2),pageAt=pages.Position-page.Length;
        recentDepths.Write(depthAt,scratch.AsSpan(0,depthBytes));
        recentEncoded.Write(pageAt,page);
        depths.Write(scratch,0,depthBytes);
        long end=current[used-1].End,firstStripe=current[0].Start>>StripeShift,lastStripe=(end-1)>>StripeShift;
        for(long b=Math.Max(firstStripe,lastStripe-stripes.Length+1);b<=lastStripe;b++){
            ref var stripe=ref stripes[(int)(b%stripes.Length)];
            if(stripe.Key!=b+1)stripe=(b+1,ordinal,ordinal);else stripe.Last=ordinal;
        }
        directory.Add((end,pageAt,page.Length,maximum));
        int slot=ordinal%recent.Length;
        var next=recent[slot];recent[slot]=current;current=next??new SolidOrigin[Block];
        used=0;maximum=0;
    }
    int Page(long pos)
    {
        int lo=0,hi=directory.Count;
        if(hi==0||pos>=directory[^1].End)return hi;
        long b=pos>>StripeShift;
        ref var stripe=ref stripes[(int)(b%stripes.Length)];
        if(stripe.Key==b+1){lo=stripe.First;hi=stripe.Last+1;}
        while(lo<hi) {
            int mid=lo+(hi-lo)/2;
            if(directory[mid].End<=pos)lo=mid+1;else hi=mid;
        }
        return lo;
    }
    ReadOnlySpan<SolidOrigin> GetPage(int ordinal)
    {
        if(ordinal==directory.Count)return current.AsSpan(0,used);
        if(directory.Count-ordinal<=recent.Length)return recent[ordinal%recent.Length];
        ref var hit=ref cache[ordinal%cache.Length];
        if(hit.Data==null || hit.Tag!=ordinal) {
            hit.Data??=new SolidOrigin[Block];
            var stored=directory[ordinal];
            int limit=Block/2+stored.Bytes;
            Fetch(depths,depthsHandle,recentDepths,(long)directory.Count*(Block/2),
                (long)ordinal*(Block/2),scratch.AsSpan(0,Block/2),ref depthReadable);
            Fetch(pages,pagesHandle,recentEncoded,pages.Position,stored.At,scratch.AsSpan(Block/2,stored.Bytes),ref encodedReadable);
            long position=ordinal==0?0x4000:directory[ordinal-1].End,previousSource=0,previousHuff=0;
            int cursor=Block/2;
            ulong Var() {
                ulong v=0;
                for(int shift=0;shift<64 && cursor<limit;shift+=7){
                    int x=scratch[cursor++];
                    v|=(ulong)(x&127)<<shift;
                    if(x<128)return v;
                }
                throw new InvalidDataException("Invalid temporary game index page.");
            }
            static long Signed(ulong n)=>(long)(n>>1)^-(long)(n&1);
            for(int i=0;i<Block;i++){
                ulong code=Var(),arg=Var();
                long end=checked(position+(long)(code>>2)+1),origin;
                uint kind=(uint)(code&3),huff=0;
                if(kind<=1)origin=previousSource=checked(previousSource+Signed(arg));
                else if(kind==2) {
                    origin=checked((long)arg);
                    huff=checked((uint)(previousHuff=checked(previousHuff+Signed(Var()))));
                } else origin=checked(position-checked((long)arg)-1);
                int depth=(scratch[i/2]>>(4*(i%2)))&15;
                hit.Data[i]=new(position,end,origin,kind,huff,depth);
                position=end;
            }
            if(cursor!=limit || position!=stored.End)throw new InvalidDataException("Incomplete temporary game index page.");
            hit.Tag=ordinal;
            lookup.Store(ordinal,hit.Data);
        }
        return hit.Data;
    }
    static int Find(ReadOnlySpan<SolidOrigin> rows,long pos)
    {
        int lo=0,hi=rows.Length;
        while(lo<hi) {
            int mid=lo+(hi-lo)/2;
            if(rows[mid].End<=pos)lo=mid+1;else hi=mid;
        }
        return lo;
    }
    public SolidOrigin At(long pos)
    {
        if(last.End!=0){
            if(pos>=last.Start && pos<last.End)return last;
            if(pos==last.End){
                if(++lastOffset==Block){++lastPage;lastOffset=0;}
                if(directory.Count-lastPage>recent.Length &&
                   lookup.Find(lastPage,lastPage==0?0x4000:directory[lastPage-1].End,pos,lastOffset,out _,out var old))return last=old;
                return last=GetPage(lastPage)[lastOffset];
            }
        }
        lastPage=Page(pos);
        if(directory.Count-lastPage>recent.Length &&
           lookup.Find(lastPage,lastPage==0?0x4000:directory[lastPage-1].End,pos,-1,out lastOffset,out var prior))return last=prior;
        var rows=GetPage(lastPage);
        lastOffset=Find(rows,pos);
        return last=rows[lastOffset];
    }
    public int Max(long begin,long end,int earlyStop)
    {
        int high=0;
        for(int page=Page(begin);begin<end;page++) {
            long start=page==0?0x4000:directory[page-1].End;
            if(page<directory.Count && begin==start && directory[page].End<=end) {
                high=Math.Max(high,directory[page].Max);
                begin=directory[page].End;
            } else {
                var runs=GetPage(page);
                for(int i=Find(runs,begin);i<runs.Length && runs[i].Start<end;i++) {
                    high=Math.Max(high,runs[i].Depth);
                    begin=runs[i].End;
                    if(high>=earlyStop)return high;
                }
            }
            if(high>=earlyStop)return high;
        }
        return high;
    }
    public void Dispose()=>lookup.Dispose();
}
