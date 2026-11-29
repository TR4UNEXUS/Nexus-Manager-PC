using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Nexus.Pc;

public static class SolidGameIndex
{
    internal const int Prefix = 0x4000;
    internal static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidDataException(reason);
    }

    public static void Build(Stream package, Part logical, string contentId, byte[]? expectedFullHash,
        Stream output, CancellationToken cancel, Action<long>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(output);
        if (ReferenceEquals(package,output) || !package.CanSeek || !output.CanWrite || !output.CanSeek)
            throw new ArgumentException("A separate seekable index output is required.");
        Require(contentId.Length == 32 && contentId.All(Uri.IsHexDigit), "Invalid game content ID.");
        byte[] id = Convert.FromHexString(contentId);
        Require(expectedFullHash == null || expectedFullHash.Length == 32, "Invalid expected game content hash.");
        cancel.ThrowIfCancellationRequested();
        using var source = new GameIndexSourceHash(package,logical,cancel);
        var header = Ncz.ReadHeader(source,logical);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long processed = 0;
        long reported = -1;
        void Report(double fraction) {
            if (progress==null) return;
            long value=(long)(Math.Clamp(fraction,0,.999999)*logical.Size);
            if (reported>=0 && value-reported<256*1024) return;
            reported=value;
            progress(value);
        }
        Ncz.Decode(source,logical,(b,n) => {
            hash.AppendData(b,0,n);
            processed += n;
            Report(.40*processed/logical.Size);
        },cancel);
        var logicalHash = hash.GetHashAndReset();
        Require(processed == logical.Size && logicalHash.AsSpan(0,16).SequenceEqual(id) &&
                (expectedFullHash == null || logicalHash.AsSpan().SequenceEqual(expectedFullHash)),
            "The restored game content does not match its identity. Check the original package.");

        var buffer = new byte[256*1024];
        var storedHash = source.FinishHash();
        using var directory = TemporaryMetadata();
        using var pages = TemporaryMetadata();
        using var huffman = TemporaryMetadata();
        using var history = TemporaryMetadata();
        byte[] fileHeader = new byte[160];
        output.Position = 0;
        output.SetLength(0);
        try {
            output.Write(fileHeader);
            using var origins = new SolidGameIndexHistory(history,pages);
            var rows = new Rows(directory,pages,huffman,origins,logical.Size);
            SolidGameIndexTrace.Write(package,logical,header,rows,cancel,
                () => Report(.40+.55*rows.Position/logical.Size));
            rows.Finish();
            long directoryEnd=160+directory.Length;
            long metadataLength=checked(directory.Length+pages.Length+huffman.Length);
            void Append(Stream source,bool absolutePageOffsets=false) {
                source.Position=0;
                int n;
                while ((n=source.ReadAtLeast(buffer,buffer.Length,throwOnEndOfStream:false))>0) {
                    cancel.ThrowIfCancellationRequested();
                    if (absolutePageOffsets) {
                        Require(n%16==0,"Truncated index directory.");
                        for (int at=8;at<n;at+=16) {
                            long relative=BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(at));
                            BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(at),checked(relative+directoryEnd));
                        }
                    }
                    output.Write(buffer,0,n);
                    hash.AppendData(buffer,0,n);
                    Report(.95+.05*(output.Position-160)/metadataLength);
                }
            }
            Append(directory,true); Append(pages); Append(huffman);
            "NXSLIDX1"u8.CopyTo(fileHeader);
            BinaryPrimitives.WriteUInt32LittleEndian(fileHeader.AsSpan(8),2);
            BinaryPrimitives.WriteUInt32LittleEndian(fileHeader.AsSpan(12),160);
            BinaryPrimitives.WriteInt64LittleEndian(fileHeader.AsSpan(16),logical.StoredSize);
            BinaryPrimitives.WriteInt64LittleEndian(fileHeader.AsSpan(24),logical.Size);
            BinaryPrimitives.WriteInt64LittleEndian(fileHeader.AsSpan(32),rows.SpanCount);
            BinaryPrimitives.WriteInt64LittleEndian(fileHeader.AsSpan(40),rows.HuffCount);
            id.CopyTo(fileHeader,48); logicalHash.CopyTo(fileHeader,64); storedHash.CopyTo(fileHeader,96);
            hash.GetHashAndReset().CopyTo(fileHeader,128);
            long end = output.Position;
            output.Position = 0;
            output.Write(fileHeader);
            output.Position = end;
            progress?.Invoke(logical.Size);
        } catch {
            output.SetLength(0);
            throw;
        }
    }

    static FileStream TemporaryMetadata() => new(
        Path.Combine(Path.GetTempPath(),"nexus-index-"+Guid.NewGuid().ToString("N")+".tmp"),
        FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.SequentialScan | FileOptions.DeleteOnClose);

    internal sealed class Rows(Stream directory,Stream pages,Stream trees,SolidGameIndexHistory history,long logicalSize)
    {
        const int MaxDepth=3;
        // A page independently describes at most 256 spans. The largest possible
        // row has three 10-byte ULEB128 fields; source deltas reset at each page.
        readonly byte[] page = new byte[256*30];
        long prevSource,prevHuff;
        int used,pageRows;
        SolidOrigin pending;
        public long Position {get; private set;} = Prefix;
        public long SpanCount {get; private set;}
        public long HuffCount {get; private set;}

        public uint Huff(long treeOffset,int treeBytes,int streams,long streamOffset,int streamBytes,int literalBytes)
        {
            Span<byte> row = stackalloc byte[32];
            BinaryPrimitives.WriteInt64LittleEndian(row,treeOffset);
            BinaryPrimitives.WriteInt32LittleEndian(row[8..],treeBytes);
            BinaryPrimitives.WriteInt32LittleEndian(row[12..],streams);
            BinaryPrimitives.WriteInt64LittleEndian(row[16..],streamOffset);
            BinaryPrimitives.WriteInt32LittleEndian(row[24..],streamBytes);
            BinaryPrimitives.WriteInt32LittleEndian(row[28..],literalBytes);
            trees.Write(row);
            return checked((uint)HuffCount++);
        }
        SolidOrigin Locate(long at)
        {
            if (pending.End > at && pending.Start <= at) return pending;
            return history.At(at);
        }
        int Depth(long from,long length)
        {
            long until=from+length;
            int transient=until>pending.Start?pending.Depth:0;
            return from>=pending.Start?transient:Math.Max(transient,history.Max(from,Math.Min(until,pending.Start),MaxDepth));
        }
        public void Add(uint kind,long size,long origin,uint huff = 0)
        {
            if (size == 0) return;
            Require(size > 0 && size <= logicalSize-Position && origin >= 0,"Index extent exceeds the game file.");
            if(kind!=3) { Emit(kind,size,origin,huff,0); return; }
            long start=Position,period=start-origin;
            Require(period>0 && origin>=Prefix,"Invalid Zstandard match origin.");
            long seed=Math.Min(size,period);
            var source=Locate(origin);
            if(source.End-origin>=size && source.Kind!=3) {
                Emit(source.Kind,size,source.Origin+(source.Kind==1?0:origin-source.Start),source.Huff,0);
                return;
            }
            // A handful of bytes should not require cold directory lookups
            // across several distant Zstd blocks on a USB disk. Larger seeds
            // retain their overlaps so that repetitive files have small indexes.
            bool distant=period>16*1024 && seed<=128;
            if(!distant) {
                int depth=source.End-origin>=seed?source.Depth:Depth(origin,seed);
                if(depth<MaxDepth) { Emit(3,size,origin,0,depth+1); return; }
            }
            Flatten(origin,seed,distant);
            if(size>seed) {
                // The newly emitted seed bounds the chain independently of
                // how many times the original Zstd match repeats it.
                Emit(3,size-seed,start,0,Depth(start,seed)+1);
            }
        }
        void Flatten(long origin,long length,bool terminal)
        {
            while(length>0) {
                var source=Locate(origin);
                long delta=origin-source.Start;
                long n=Math.Min(length,source.End-origin);
                if(source.Kind!=3) {
                    Emit(source.Kind,n,source.Origin+(source.Kind==1?0:delta),source.Huff,0);
                } else if(source.Depth<=1 && !terminal) {
                    Emit(3,n,origin,0,source.Depth+1);
                } else {
                    long distance=source.Start-source.Origin, phase=delta%distance;
                    n=Math.Min(n,distance-phase);
                    Flatten(source.Origin+phase,n,terminal);
                }
                origin+=n;
                length-=n;
            }
        }
        void Emit(uint kind,long size,long origin,uint huff,int depth)
        {
            long end=Position+size;
            if (pending.End!=0 && kind==pending.Kind && huff==pending.Huff &&
                (kind==1?origin==pending.Origin:origin==pending.Origin+(Position-pending.Start))) {
                pending=pending with {End=end,Depth=Math.Max(depth,pending.Depth)};
            } else {
                FlushRun();
                pending=new(Position,end,origin,kind,huff,depth);
            }
            Position=end;
        }
        void Varint(ulong value)
        {
            while(value>=128) {
                page[used++]=(byte)(0x80|(value&127));
                value>>=7;
            }
            page[used++]=(byte)value;
        }
        static ulong Zigzag(long delta)=>(ulong)((delta<<1)^(delta>>63));
        void FlushPage()
        {
            if(pageRows==0)return;
            Span<byte> entry=stackalloc byte[16];
            BinaryPrimitives.WriteInt64LittleEndian(entry,pending.End);
            BinaryPrimitives.WriteInt64LittleEndian(entry[8..],pages.Position);
            directory.Write(entry);
            pages.Write(page,0,used);
            if (pageRows==256) history.Commit(page.AsSpan(0,used));
            prevSource=0;prevHuff=0;used=0;pageRows=0;
        }
        void FlushRun()
        {
            if (pending.End==0) return;
            Varint(checked((ulong)(pending.End-pending.Start-1)*4+pending.Kind));
            if(pending.Kind<=1) {
                Varint(Zigzag(pending.Origin-prevSource));
                prevSource=pending.Origin;
            } else if(pending.Kind==2) {
                Varint((ulong)pending.Origin);
                Varint(Zigzag(pending.Huff-prevHuff));
                prevHuff=pending.Huff;
            } else {
                Varint((ulong)(pending.Start-pending.Origin-1));
            }
            history.Append(pending);
            if(++pageRows==256)FlushPage();
            SpanCount++;
        }
        public void Finish()
        {
            Require(Position==logicalSize,"The Zstandard index did not cover the entire game file.");
            FlushRun();
            FlushPage();
        }
    }
}
