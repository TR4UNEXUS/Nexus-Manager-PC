using System.Buffers.Binary;
using static Nexus.Pc.SolidGameIndex;

namespace Nexus.Pc;

internal sealed class SolidGameIndexTrace(Stream input, Part logical, Rows rows, CancellationToken cancel, Action progress) : IDisposable
{
    readonly SolidGameIndexSequences sequences = new();
    readonly byte[] block = new byte[128*1024];
    long treeOffset,frameStart;
    int treeBytes;
    ulong window;
    public void Dispose() => sequences.Dispose();
    static void Valid(bool value) => Require(value,"Invalid or unsupported Zstandard frame while building the game index.");

    public static void Write(Stream input,Part logical,Ncz.Header header,Rows rows,CancellationToken cancel,Action progress)
    {
        using var t = new SolidGameIndexTrace(input,logical,rows,cancel,progress);
        input.Position=header.DataStart;
        long end=logical.Offset+logical.StoredSize;
        if(header.Solid) {
            while(input.Position<end) t.Frame(end);
        } else {
            byte[] table=new byte[checked(4*header.BlockCount)];
            input.ReadExactly(table);
            long blockSize=1L<<header.BlockPower;
            for(int i=0;i<header.BlockCount;i++) {
                cancel.ThrowIfCancellationRequested();
                long stored=BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(i*4));
                long plain=Math.Min(blockSize,logical.Size-rows.Position);
                Valid(stored>0 && stored<=plain && stored<=end-input.Position);
                long target=input.Position+stored;
                long before=rows.Position;
                if(stored==plain) {
                    rows.Add(0,plain,input.Position-logical.Offset);
                    input.Position=target;
                } else {
                    t.Frame(target);
                }
                Valid(input.Position==target && rows.Position-before==plain);
                progress();
            }
        }
        Valid(input.Position==end);
    }
    long Field(int bytes,long limit)
    {
        Valid(bytes>=0 && bytes<=8 && bytes<=limit-input.Position);
        Span<byte> b=stackalloc byte[8];
        b.Clear();
        input.ReadExactly(b[..bytes]);
        return BinaryPrimitives.ReadInt64LittleEndian(b);
    }
    void Frame(long limit)
    {
        cancel.ThrowIfCancellationRequested();
        long magic=Field(4,limit);
        if ((magic & ~15L)==0x184D2A50) {
            long skip=Field(4,limit);
            Valid(skip<=limit-input.Position);
            input.Position+=skip;
            return;
        }
        Valid(magic==0xFD2FB528);
        int flags=(int)Field(1,limit);
        Valid((flags&8)==0);
        bool single=(flags&32)!=0;
        if (!single) {
            int wd=(int)Field(1,limit);
            ulong basis=1UL<<(10+(wd>>3));
            window=basis+(basis>>3)*(uint)(wd&7);
        }
        int dictBytes=(flags&3) switch {0=>0,1=>1,2=>2,_=>4};
        Valid(Field(dictBytes,limit)==0);
        int fcsBytes=(flags>>6) switch {0=>single?1:0,1=>2,2=>4,_=>8};
        long frameSize=Field(fcsBytes,limit)+(fcsBytes==2?256:0);
        Valid(frameSize>=0);
        if (single) window=(ulong)frameSize;
        frameStart=rows.Position;
        sequences.Reset();
        treeBytes=0;
        bool last;
        do {
            cancel.ThrowIfCancellationRequested();
            int word=(int)Field(3,limit),type=(word>>1)&3,len=word>>3;
            last=(word&1)!=0;
            int stored=type==1?1:len;
            Valid(type<3 && len<=block.Length && stored<=limit-input.Position);
            long origin=input.Position-logical.Offset;
            if(type==2) {
                input.ReadExactly(block.AsSpan(0,len));
                Compressed(origin,len);
            } else {
                rows.Add((uint)type,len,origin);
                input.Position+=stored;
            }
            progress();
        } while (!last);
        if ((flags&4)!=0) Field(4,limit);
        Valid(fcsBytes==0 || rows.Position-frameStart==frameSize);
    }
    void Compressed(long origin,int size)
    {
        Valid(size>=2);
        int type=block[0]&3,code=(block[0]>>2)&3,litCount,litSection;
        long literalOrigin;
        uint kind=(uint)type,huff=0;
        if(type<2) {
            int head=code switch {1=>2,3=>3,_=>1};
            Valid(size>=head);
            int field=block[0];
            for(int i=1;i<head;i++) field |= block[i]<<(i*8);
            litCount=field>>(head==1?3:4);
            litSection=head+(type==1?1:litCount);
            literalOrigin=origin+head;
        } else {
            int head=code<=1?3:code+2, bits=code<=1?10:code==2?14:18;
            Valid(size>=head);
            ulong field=0,mask=(1UL<<bits)-1;
            for(int i=0;i<head;i++) field |= (ulong)block[i]<<(8*i);
            litCount=(int)((field>>4)&mask);
            int encoded=(int)((field>>(4+bits))&mask);
            Valid(encoded>0 && encoded<size-head);
            int treeInBlock=0;
            if(type==2) {
                int desc=block[head];
                treeInBlock=desc<128?1+desc:1+(desc-127+1)/2;
                Valid(treeInBlock<encoded);
                treeOffset=origin+head;
                treeBytes=treeInBlock;
            }
            Valid(treeBytes>0);
            int streams=code==0?1:4;
            Valid(streams==1 || encoded-treeInBlock>=10);
            huff=rows.Huff(treeOffset,treeBytes,streams,origin+head+treeInBlock,encoded-treeInBlock,litCount);
            litSection=head+encoded;
            kind=2;
            literalOrigin=0;
        }
        Valid(litSection<size && litCount<=block.Length);
        long before=rows.Position;
        int used=0;
        void Literals(int count)
        {
            Valid(count>=0 && count<=litCount-used);
            rows.Add(kind,count,literalOrigin+(kind==1?0:used),huff);
            used+=count;
        }
        sequences.Trace(block.AsSpan(litSection,size-litSection),(ll,ml,distance) => {
            Literals(ll);
            Valid(distance<=rows.Position-frameStart && distance<=window);
            rows.Add(3,ml,rows.Position-distance);
        });
        Literals(litCount-used);
        Valid(rows.Position-before<=block.Length);
    }
}
