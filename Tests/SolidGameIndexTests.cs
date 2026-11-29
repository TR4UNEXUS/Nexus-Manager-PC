using System.Buffers.Binary;
using System.Security.Cryptography;
using Nexus.Pc;
using ZstdSharp;

internal static class SolidGameIndexTests
{
    sealed class ShortReader(byte[] file):MemoryStream(file,writable:false)
    {
        public override int Read(Span<byte> dest)=>base.Read(dest[..Math.Min(117,dest.Length)]);
        public override int Read(byte[] b,int at,int count)=>base.Read(b,at,Math.Min(117,count));
    }
    static void Check(bool condition,string text)
    {
        if(!condition)throw new Exception("Solid index: "+text);
    }
    static int I32(byte[] data,int at)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
    static long I64(byte[] data,int at)=>BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(at));
    static byte[] Huff(byte[] ncz,byte[] idx,int at)
    {
        int tree=(int)I64(idx,at),treeSize=I32(idx,at+8),streams=I32(idx,at+12);
        int stream=(int)I64(idx,at+16),packed=I32(idx,at+24),literals=I32(idx,at+28);
        Check(streams is 1 or 4,"stream count");
        int stored=treeSize+packed;
        int bits=streams==1 || Math.Max(literals,stored)<1024?10:Math.Max(literals,stored)<16384?14:18;
        int code=streams==1?0:bits==10?1:bits==14?2:3;
        int literalHeader=bits==10?3:bits==14?4:5;
        ulong fields=2UL|((ulong)(uint)code<<2)|((ulong)(uint)literals<<4)|((ulong)(uint)stored<<(bits+4));
        // Decode this row independently using an ordinary Zstandard decoder and a
        // frame with no matches. The payload copies only the original encoded tree
        // and bits. No Switch reader or indexing code is involved in this oracle.
        using var frame=new MemoryStream();
        using(var writer=new BinaryWriter(frame,System.Text.Encoding.UTF8,true)){
            writer.Write(0xFD2FB528u);writer.Write((byte)0xA0);writer.Write(literals);
            int word=((literalHeader+stored+1)<<3)|5;
            for(int i=0;i<3;i++)writer.Write((byte)(word>>(i*8)));
            for(int i=0;i<literalHeader;i++)writer.Write((byte)(fields>>(i*8)));
            writer.Write(ncz,tree,treeSize);writer.Write(ncz,stream,packed);writer.Write((byte)0);
        }
        using var z=new Decompressor();
        return z.Unwrap(frame.ToArray()).ToArray();
    }
    static byte[] Oracle(byte[] ncz,byte[] index)
    {
        Check(index.AsSpan(0,8).SequenceEqual("NXSLIDX1"u8),"magic");
        Check(SHA256.HashData(index.AsSpan(160)).AsSpan().SequenceEqual(index.AsSpan(128,32)),"table hash");
        Check(SHA256.HashData(ncz).AsSpan().SequenceEqual(index.AsSpan(96,32)),"source hash");
        int spans=(int)I64(index,32),huffs=(int)I64(index,40);
        Check(I32(index,8)==2,"paged revision");
        int pages=(spans+255)/256,trees=index.Length-32*huffs;
        byte[][] decoded=new byte[huffs][];
        for(int i=0;i<huffs;i++)decoded[i]=Huff(ncz,index,trees+32*i);
        byte[] plain=new byte[I64(index,24)];
        ncz.AsSpan(0,0x4000).CopyTo(plain);
        int pos=0x4000;
        static long Signed(ulong n)=>(long)(n>>1)^-(long)(n&1);
        for(int page=0;page<pages;page++){
            int at=160+16*page, cursor=(int)I64(index,at+8);
            int limit=page+1==pages?trees:(int)I64(index,at+24);
            Check(cursor>=160+16*pages && limit-cursor<=7680,"page size");
            ulong Read() {
                ulong n=0;
                for(int shift=0; shift<64; shift+=7) {
                    Check(cursor<limit,"page truncated");
                    byte val=index[cursor++];
                    n|=(ulong)(val&127)<<shift;
                    if(val<128)return n;
                }
                throw new Exception("Varint overflow");
            }
            long prevSource=0,prevHuff=0;
            for(int row=page*256;row<Math.Min(spans,(page+1)*256);row++){
                ulong tag=Read(),refValue=Read();
                int end=checked(pos+(int)(tag>>2)+1),kind=(int)(tag&3),h=0;
                int origin=kind switch {
                    0 or 1=>checked((int)(prevSource+=Signed(refValue))),
                    2=>checked((int)refValue),
                    _=>checked(pos-(int)refValue-1)
                };
                if(kind==2)h=checked((int)(prevHuff+=Signed(Read())));
                Check(pos<end && end<=plain.Length,"boundaries");
                for(int j=0;pos<end;j++,pos++)
                    plain[pos]=kind switch {0=>ncz[origin+j],1=>ncz[origin],2=>decoded[h][origin+j],3=>plain[origin+j],_=>throw new Exception("Unknown span")};
            }
            Check(cursor==limit && I64(index,at)==pos,"page directory");
        }
        Check(plain.Length==pos,"coverage");
        return plain;
    }
    internal static void Fixture(string nczFile,string restoredFile,string result)
    {
        byte[] ncz=File.ReadAllBytes(nczFile), restored=File.ReadAllBytes(restoredFile);
        byte[] hash=SHA256.HashData(restored);
        using var index=new MemoryStream();
        SolidGameIndex.Build(new MemoryStream(ncz),new("sample.ncz",0,restored.Length,ncz.Length),
            Convert.ToHexString(hash[..16]),hash,index,default);
        File.WriteAllBytes(result,index.ToArray());
        Console.WriteLine($"Indexed {Path.GetFileName(nczFile)}: {I64(index.ToArray(),32)} extents, {I64(index.ToArray(),40)} Huffman rows.");
    }
    internal static void VerifyIndex(byte[] source,byte[] index,byte[] plain)
        =>Check(Oracle(source,index).AsSpan().SequenceEqual(plain),"layout-specific index reconstruction");
    internal static void Run()
    {
        GameIndexHistoryTests.Run();
        byte[] plain=new byte[1200*1024+0x4000];
        var rng=new Random(876);
        rng.NextBytes(plain.AsSpan(0,0x4000));
        // Many treeless/4-stream literals, repeat offsets, sequence table reuse
        // and references across Zstd block boundaries, followed by raw blocks.
        for(int i=0x4000;i<plain.Length;i++)
            plain[i]=(byte)(i>700000 && i%71<62?plain[i-198829]:i>1100000?rng.Next(256):32+rng.Next(46));
        using var compressor=new Compressor(5);
        byte[] frame=compressor.Wrap(plain.AsSpan(0x4000)).ToArray();
        using var packed=new MemoryStream();
        using(var writer=new BinaryWriter(packed,System.Text.Encoding.UTF8,true)){
            writer.Write(plain,0,0x4000);writer.Write("NCZSECTN"u8);writer.Write(1L);
            writer.Write(0x4000L);writer.Write((long)plain.Length-0x4000);writer.Write(1L);writer.Write(new byte[40]);
            writer.Write(frame);
        }
        var hash=SHA256.HashData(plain);
        using var index=new MemoryStream();
        var file=new Part("sample.ncz",0,plain.Length,packed.Length);
        long previous=-1;
        string id=Convert.ToHexString(hash[..16]);
        SolidGameIndex.Build(packed,file,id,hash,index,default,done=>{
            Check(done>=previous && done<=file.Size,"overall progress");
            previous=done;
        });
        Check(previous==file.Size,"finished progress");
        var table=index.ToArray();
        Check(I64(table,40)>1,"multi-block Huffman fixture");
        Check(Oracle(packed.ToArray(),table).AsSpan().SequenceEqual(plain),"all bytes reconstructed");
        Check(table.AsSpan(64,32).SequenceEqual(hash),"logical hash");
        var src=packed.ToArray();
        int offset=117;
        byte[] container=new byte[offset+src.Length+24];
        src.CopyTo(container,offset);
        var embedded=file with {Offset=offset};
        using var shortReads=new ShortReader(container);
        using var second=new MemoryStream();
        SolidGameIndex.Build(shortReads,embedded,id,hash,second,default);
        Check(table.AsSpan().SequenceEqual(second.ToArray()),"short reads and member-relative positions");
        using var cancelled=new CancellationTokenSource();
        try {
            SolidGameIndex.Build(shortReads,embedded,id,hash,second,cancelled.Token,n=>{
                if(n>file.Size*.50)cancelled.Cancel();
            });
            throw new Exception("Solid index ignored mid-trace cancellation.");
        } catch(OperationCanceledException) { Check(second.Length==0,"partial index after cancellation"); }
        foreach(var bad in new[]{embedded with {Offset=long.MaxValue},embedded with {StoredSize=long.MaxValue},
                embedded with {StoredSize=src.Length-8}}) {
            bool failed=false;
            try{SolidGameIndex.Build(shortReads,bad,id,hash,second,default);}
            catch(Exception e) when(e is InvalidDataException or IOException){failed=true;}
            Check(failed,"invalid member bounds accepted");
        }
        bool rejected=false;
        hash[^1]^=1;
        try { SolidGameIndex.Build(packed,file,Convert.ToHexString(hash[..16]),hash,index,default); }
        catch(InvalidDataException){rejected=true;}
        Check(rejected,"incorrect manifest hash accepted");
        Console.WriteLine("Verified compact game indexes, complete byte reconstruction, source hashes, short reads, bounds, cancellation and progress.");
    }
}
