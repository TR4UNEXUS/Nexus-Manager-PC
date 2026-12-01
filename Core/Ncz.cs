using System.Buffers.Binary;
using System.Buffers;
using System.Numerics;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace Nexus.Pc;

// A package member or one compressed block. A truncated member cannot consume
// the first bytes of the next archive entry as if they belonged to this one.
internal sealed class BoundedReader(Stream input,long length,bool singleFrame=false):Stream
{
    readonly long totalLength=length;
    long remaining=length;
    readonly FrameBoundary? frame=singleFrame?new():null;
    public long Remaining=>remaining;
    public override int Read(Span<byte> buffer){
        int read=input.Read(buffer[..(int)Math.Min(buffer.Length,remaining)]);
        remaining-=read;
        if(frame!=null) {
            frame.Observe(buffer[..read]);
            if(remaining==0 && !frame.Complete)throw new InvalidDataException("Truncated indexed Zstandard frame.");
        }
        return read;
    }
    public override int Read(byte[] b,int off,int count)=>Read(b.AsSpan(off,count));
    public override bool CanRead=>true;public override bool CanWrite=>false;public override bool CanSeek=>false;
    public override long Position{get=>totalLength-remaining;set=>throw new NotSupportedException();}
    public override long Length=>totalLength;
    public override long Seek(long pos,SeekOrigin where)=>throw new NotSupportedException();
    public override void SetLength(long size)=>throw new NotSupportedException();
    public override void Write(byte[] b,int o,int n)=>throw new NotSupportedException();
    public override void Flush(){}

    // Indexed NCZ permits exactly one Zstandard frame in each compressed block.
    // ZstdSharp transparently joins consecutive frames, so track the block
    // boundaries as bytes pass through. Payload bytes are never buffered here.
    sealed class FrameBoundary
    {
        readonly byte[] header=new byte[5];
        int collected,skip;
        bool first=true,last,checksum;
        public bool Complete=>last && skip==0;

        public void Observe(ReadOnlySpan<byte> bytes)
        {
            while(!bytes.IsEmpty){
                if(skip>0){
                    int n=Math.Min(skip,bytes.Length);
                    bytes=bytes[n..];skip-=n;
                    continue;
                }
                if(last)throw new InvalidDataException("An indexed NCZ block contains data after its frame.");
                int need=first?5:3;
                int take=Math.Min(need-collected,bytes.Length);
                bytes[..take].CopyTo(header.AsSpan(collected));
                collected+=take;bytes=bytes[take..];
                if(collected!=need)continue;
                collected=0;
                if(first){
                    if(BinaryPrimitives.ReadUInt32LittleEndian(header)!=0xFD2FB528)
                        throw new InvalidDataException("Invalid indexed Zstandard frame header.");
                    byte flags=header[4];
                    bool single=(flags&0x20)!=0;
                    int dictionary=(flags&3) switch {0=>0,1=>1,2=>2,_=>4};
                    int content=(flags>>6) switch {0=>single?1:0,1=>2,2=>4,_=>8};
                    skip=(single?0:1)+dictionary+content;
                    checksum=(flags&4)!=0;
                    first=false;
                }else{
                    int block=header[0]|header[1]<<8|header[2]<<16;
                    int type=(block>>1)&3;
                    if(type==3)throw new InvalidDataException("Invalid Zstandard block type.");
                    skip=type==1?1:block>>3;
                    last=(block&1)!=0;
                    if(last && checksum)skip+=4;
                }
            }
        }
    }
}

internal static class Ncz
{
    const int Prefix=0x4000;
    internal readonly record struct Header(int Sections,long DataStart,int BlockPower,int BlockCount)
    {
        public bool Solid=>BlockCount==0;
    }
    static void Need(bool ok,string message){if(!ok)throw new InvalidDataException(message);}

    internal static Header ReadHeader(Stream input,Part file)
    {
        Need(file.Offset>=0 && file.Size>Prefix && file.StoredSize>=Prefix+16+64+8 &&
            file.StoredSize<=input.Length-file.Offset,"Truncated compressed game file.");
        long end=file.Offset+file.StoredSize;
        input.Position=file.Offset+Prefix;
        Span<byte> header=stackalloc byte[24];
        input.ReadExactly(header[..16]);
        Need(header[..8].SequenceEqual("NCZSECTN"u8),"Invalid NCZ section header.");
        long sections=BinaryPrimitives.ReadInt64LittleEndian(header[8..]);
        Need(sections is >0 and <=262144 && sections<=(end-input.Position-8)/64,"Invalid NCZ section count.");
        input.Position+=sections*64;
        long start=input.Position;
        input.ReadExactly(header[..8]);
        if(!header[..8].SequenceEqual("NCZBLOCK"u8)){
            Need(BinaryPrimitives.ReadUInt32LittleEndian(header)==0xFD2FB528,"Missing solid Zstandard stream.");
            return new((int)sections,start,0,0);
        }
        Need(end-input.Position>=16,"Truncated NCZ block header.");
        input.ReadExactly(header[8..]);
        byte power=header[11];
        uint blocks=BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        long body=file.Size-Prefix;
        Need(header[8]==2 && header[9]==1 && header[10]==0 && power is >=14 and <=32 &&
            BinaryPrimitives.ReadInt64LittleEndian(header[16..])==body &&
            blocks is >0 and <=4194304 && blocks==(body-1)/(1L<<power)+1 &&
            blocks<=(end-input.Position)/4,"Invalid NCZ block table.");
        return new((int)sections,input.Position,power,(int)blocks);
    }

    internal static int BlockDecodeWorkers(int processors, long usableBytes, long blockSize)
    {
        // Reserve most of the available memory for the OS, output buffers and other apps.
        // A decoder may allocate a 128 MiB Zstandard window plus its working buffers.
        long perWorker = (144L << 20) + 2 * blockSize;
        return (int)Math.Clamp(Math.Max(0, usableBytes) / 4 / perWorker, 1L, Math.Max(1, processors));
    }

    internal static bool RequiresPreparation(Stream input,Part logical)
    {
        var header=ReadHeader(input,logical);
        return header.Solid || header.BlockPower>20 || header.Sections>64 || header.BlockCount>1048576;
    }

    internal static void Decode(Stream input,Part file,Action<byte[],int> emit,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var header=ReadHeader(input,file);
        var buffer=new byte[256*1024];
        var sections=new byte[64*header.Sections];
        long output=Prefix;int index=0;
        var counters=new byte[buffer.Length+32];var mask=new byte[counters.Length];
        using var aes=Aes.Create();
        var aesKey=new byte[16];
        int keyed=-1;
        long Field(int section,int field)=>BinaryPrimitives.ReadInt64LittleEndian(sections.AsSpan(section*64+field));
        void Pump(Stream from,long bytes){
            while(bytes>0){
                token.ThrowIfCancellationRequested();
                while(index<header.Sections && output>=Field(index,0)+Field(index,8))index++;
                long start=index<header.Sections?Field(index,0):file.Size;
                bool inside=output>=start && index<header.Sections;
                long boundary=inside?start+Field(index,8):start;
                int n=(int)Math.Min(bytes,Math.Min(buffer.Length,boundary-output));
                Need(n>0,"NCZ output exceeds the declared content size.");
                from.ReadExactly(buffer.AsSpan(0,n));
                if(inside && Field(index,16) is 3 or 4){
                    if(keyed!=index){sections.AsSpan(index*64+32,16).CopyTo(aesKey);aes.Key=aesKey;keyed=index;}
                    int skip=(int)(output%16),blocks=(skip+n+15)/16;
                    for(int i=0;i<blocks;i++){
                        sections.AsSpan(index*64+48,8).CopyTo(counters.AsSpan(i*16));
                        BinaryPrimitives.WriteUInt64BigEndian(counters.AsSpan(i*16+8),(ulong)(output/16+i));
                    }
                    aes.EncryptEcb(counters.AsSpan(0,blocks*16),mask,PaddingMode.None);
                    int pos=0;
                    if(Vector.IsHardwareAccelerated){
                        for(;pos<=n-Vector<byte>.Count;pos+=Vector<byte>.Count)
                            (new Vector<byte>(buffer,pos)^new Vector<byte>(mask,skip+pos)).CopyTo(buffer,pos);
                    }
                    for(;pos<n;pos++)buffer[pos]^=mask[skip+pos];
                }
                emit(buffer,n);output+=n;bytes-=n;
            }
        }
        void Frame(Stream source,long bytes){
            using var z=new DecompressionStream(source,leaveOpen:true);
            z.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax,27);
            Pump(z,bytes);Need(z.ReadByte()==-1,"NCZ frame is larger than its declared output.");
        }
        try{
            input.Position=file.Offset+Prefix+16;
            input.ReadExactly(sections);
            long previous=0;
            for(int i=0;i<header.Sections;i++){
                if((i&4095)==0)token.ThrowIfCancellationRequested();
                long start=Field(i,0),length=Field(i,8);
                bool trailingEmpty=length==0 && i==header.Sections-1 && start==previous;
                Need(start>=previous && start<=file.Size && (length>0 || trailingEmpty) &&
                    length<=file.Size-start && Field(i,16) is 0 or 1 or 3 or 4,"Unsupported or overlapping NCZ section.");
                previous=start+length;
            }
            input.Position=file.Offset;
            input.ReadExactly(buffer.AsSpan(0,Prefix));
            emit(buffer,Prefix);
            input.Position=header.DataStart;
            using var member=new BoundedReader(input,file.Offset+file.StoredSize-header.DataStart);
            if(!header.Solid){
                long blockSize=1L<<header.BlockPower;
                var table=new byte[header.BlockCount*4];
                member.ReadExactly(table);
                // Only NCZBLOCK frames are independent. Decode bounded groups on
                // separate cores, then restore CTR sections and emit in file order.
                var memory = GC.GetGCMemoryInfo();
                long available = memory.TotalAvailableMemoryBytes;
                if (memory.MemoryLoadBytes > 0 && memory.HighMemoryLoadThresholdBytes > 0)
                    available = Math.Min(available, Math.Max(0, memory.HighMemoryLoadThresholdBytes - memory.MemoryLoadBytes));
                int lanes = BlockDecodeWorkers(Environment.ProcessorCount, available, blockSize);
                if(lanes>=2 && blockSize<=8*1024*1024 && header.BlockCount>=2 && file.Size>=4*1024*1024){
                    DecodeBlocks(member,table,blockSize,file.Size-Prefix,lanes,Pump,token);
                }else for(int i=0;i<header.BlockCount;i++){
                    token.ThrowIfCancellationRequested();
                    uint stored=BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(4*i));
                    long size=Math.Min(blockSize,file.Size-output);
                    Need(stored>0 && stored<=size && stored<=member.Remaining,"Invalid NCZ block length.");
                    using var block=new BoundedReader(member,stored,singleFrame:stored!=size);
                    if(stored==size)Pump(block,size);else Frame(block,size);
                    Need(block.Remaining==0,"Unused bytes in NCZ block.");
                }
            }else if(file.Size-Prefix>=8L*1024*1024 && Environment.ProcessorCount>1){
                // A solid stream has one decoder. Keep it reading ahead while the
                // consumer restores CTR sections, hashes the output and writes it.
                DecodeSolid(member,file.Size-Prefix,Pump,token);
            }else Frame(member,file.Size-Prefix);
            Need(output==file.Size && member.Remaining==0,"Incomplete compressed content.");
        }catch(ZstdException e) when(e.Code==ZSTD_ErrorCode.ZSTD_error_frameParameter_windowTooLarge){
            throw new InvalidDataException("This compressed member requires a Zstandard window larger than 128 MiB.",e);
        }finally{
            CryptographicOperations.ZeroMemory(sections);
            CryptographicOperations.ZeroMemory(aesKey);
            CryptographicOperations.ZeroMemory(mask);
        }
    }
    static void DecodeSolid(Stream source,long length,Action<Stream,long> emit,CancellationToken token)
    {
        const int chunk=1024*1024;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        using var pending=new BlockingCollection<(byte[] Bytes,int Count)>(2);
        var pool=ArrayPool<byte>.Shared;
        var producer=Task.Run(()=>{
            try{
                using var decoder=new DecompressionStream(source,leaveOpen:true);
                decoder.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax,27);
                for(long left=length;left>0;){
                    stop.Token.ThrowIfCancellationRequested();
                    int count=(int)Math.Min(chunk,left);
                    byte[] bytes=pool.Rent(chunk);
                    try{
                        decoder.ReadExactly(bytes.AsSpan(0,count));
                        pending.Add((bytes,count),stop.Token);
                    }catch{pool.Return(bytes);throw;}
                    left-=count;
                }
                Need(decoder.ReadByte()==-1,"NCZ frame is larger than its declared output.");
            }finally{pending.CompleteAdding();}
        });
        try{
            foreach(var item in pending.GetConsumingEnumerable(token)){
                try{
                    using var plain=new MemoryStream(item.Bytes,0,item.Count,false);
                    emit(plain,item.Count);
                }finally{pool.Return(item.Bytes);}
            }
            producer.GetAwaiter().GetResult();
        }finally{
            stop.Cancel();
            // Join before reading from the source again or disposing the queue.
            // Preserve the original failure if the consumer or destination stopped.
            try{producer.GetAwaiter().GetResult();}catch when(producer.IsFaulted||producer.IsCanceled){}
            while(pending.TryTake(out var item))pool.Return(item.Bytes);
        }
    }
    static void DecodeBlocks(BoundedReader member,byte[] table,long blockSize,long remaining,int lanes,
        Action<Stream,long> emit,CancellationToken token)
    {
        var pool=ArrayPool<byte>.Shared;
        int blocks=table.Length/4;
        for(int first=0;first<blocks;first+=lanes){
            int count=Math.Min(lanes,blocks-first);
            var batch=new (byte[]? Input,byte[]? Output,int Stored,int Size)[count];
            try{
                for(int j=0;j<count;j++){
                    token.ThrowIfCancellationRequested();
                    int size=(int)Math.Min(blockSize,remaining);
                    uint stored=BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan((first+j)*4));
                    Need(stored>0 && stored<=size && stored<=member.Remaining,"Invalid NCZ block length.");
                    batch[j]=(pool.Rent((int)stored),null,(int)stored,size);
                    member.ReadExactly(batch[j].Input!.AsSpan(0,(int)stored));
                    remaining-=size;
                }
                try{
                    Parallel.For(0,count,new ParallelOptions{MaxDegreeOfParallelism=lanes,CancellationToken=token},j=>{
                        var block=batch[j];
                        if(block.Stored==block.Size)return;
                        byte[] result=pool.Rent(block.Size);batch[j].Output=result;
                        using var source=new MemoryStream(block.Input!,0,block.Stored,false);
                        using var bounded=new BoundedReader(source,block.Stored,singleFrame:true);
                        using var decoder=new DecompressionStream(bounded,leaveOpen:true);
                        decoder.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax,27);
                        decoder.ReadExactly(result.AsSpan(0,block.Size));
                        Need(decoder.ReadByte()==-1 && bounded.Remaining==0,"Invalid NCZ block size or trailing data.");
                    });
                }catch(AggregateException e){ExceptionDispatchInfo.Capture(e.Flatten().InnerExceptions[0]).Throw();throw;}
                foreach(var block in batch){
                    using var plain=new MemoryStream(block.Output??block.Input!,0,block.Size,false);
                    emit(plain,block.Size);
                }
            }finally{
                foreach(var block in batch){
                    if(block.Output!=null)pool.Return(block.Output);
                    if(block.Input!=null)pool.Return(block.Input);
                }
            }
        }
    }

}
