using System.Buffers.Binary;
using Nexus.Pc;
using ZstdSharp;

internal static class NczLayoutTests
{
    const int Prefix=0x4000;
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}

    static byte[] RawFrame(byte[] body,byte window)
    {
        using var s=new MemoryStream();
        using var w=new BinaryWriter(s);
        w.Write(0xFD2FB528u);w.Write((byte)0);w.Write(window);
        int block=(body.Length<<3)|1;
        w.Write((byte)block);w.Write((byte)(block>>8));w.Write((byte)(block>>16));
        w.Write(body);
        return s.ToArray();
    }

    static byte[] Member(int bodyLength,int sections,bool emptyLast,byte[] encoded)
    {
        using var s=new MemoryStream();
        using var w=new BinaryWriter(s);
        w.Write(new byte[Prefix]);w.Write("NCZSECTN"u8);w.Write((long)sections);
        int filled=emptyLast?sections-1:sections;
        for(int i=0;i<sections;i++){
            long start=Prefix+(long)bodyLength*i/filled;
            long next=i==filled?start:Prefix+(long)bodyLength*(i+1)/filled;
            w.Write(start);w.Write(next-start);w.Write(1L);w.Write(new byte[40]);
        }
        w.Write(encoded);
        return s.ToArray();
    }

    static byte[] Index(int power,int bodyLength,params byte[][] blocks)
    {
        using var s=new MemoryStream();using var w=new BinaryWriter(s);
        w.Write("NCZBLOCK"u8);w.Write(new byte[]{2,1,0,checked((byte)power)});
        w.Write(blocks.Length);w.Write((long)bodyLength);
        foreach(var b in blocks)w.Write(b.Length);
        foreach(var b in blocks)w.Write(b);
        return s.ToArray();
    }

    static void Verify(byte[] storage,byte[] body,bool prepare)
    {
        using var input=new MemoryStream(storage,false);
        using var output=new MemoryStream();
        var part=new Part("fixture.ncz",0,Prefix+body.Length,storage.Length);
        Check(Ncz.RequiresPreparation(input,part)==prepare,"NCZ classifier diverged from the Switch reader limits.");
        Ncz.Decode(input,part,(b,n)=>output.Write(b,0,n),default);
        Check(output.Length==Prefix+body.Length && output.GetBuffer().AsSpan(Prefix,body.Length).SequenceEqual(body),
            "Reconstructed NCZ body does not match input.");
        if(prepare) {
            byte[] plain=output.ToArray(),digest=System.Security.Cryptography.SHA256.HashData(plain);
            using var index=new MemoryStream();
            SolidGameIndex.Build(input,part,Convert.ToHexString(digest[..16]),digest,index,default);
            SolidGameIndexTests.VerifyIndex(storage,index.ToArray(),plain);
        }
    }

    static void Reject(byte[] storage,int expected)
    {
        using var input=new MemoryStream(storage,false);
        try{Ncz.Decode(input,new("broken.ncz",0,Prefix+expected,storage.Length),(_,_)=>{},default);}
        catch(Exception ex) when(ex is InvalidDataException or EndOfStreamException or ZstdException){return;}
        throw new Exception("Invalid NCZ accepted.");
    }

    public static void Run()
    {
        var body=Enumerable.Range(0,2048).Select(i=>(byte)i).ToArray();
        var frame=RawFrame(body,0x88); // A Zstandard frame declaring a 128 MiB history window.
        Verify(Member(body.Length,402,true,frame),body,true);
        Verify(Member(body.Length,1500,true,frame),body,true);
        Reject(Member(body.Length,402,true,RawFrame(body,0x90)),body.Length); // 256 MiB
        Reject(Member(body.Length,1,false,frame[..^1]),body.Length);
        Reject(Member(body.Length,1,false,[..frame,0xff]),body.Length);
        Verify(Member(body.Length,1,false,[..RawFrame(body[..1024],0),..RawFrame(body[1024..],0)]),body,true);
        var midEmpty=Member(body.Length,4,false,frame);
        BinaryPrimitives.WriteInt64LittleEndian(midEmpty.AsSpan(Prefix+16+8),0);
        Reject(midEmpty,body.Length);
        var lastGap=Member(body.Length,4,true,frame);
        BinaryPrimitives.WriteInt64LittleEndian(lastGap.AsSpan(Prefix+16+3*64),Prefix+body.Length-1);
        Reject(lastGap,body.Length);

        const int blockSize=1<<21;
        var block=Enumerable.Repeat((byte)0x42,blockSize).ToArray();
        byte[] rest=[12,25,23,61,72];byte[] combined=[..block,..rest];
        using var z=new Compressor(1);
        var packed=z.Wrap(block).ToArray();
        Verify(Member(combined.Length,1,false,Index(21,combined.Length,packed,rest)),combined,true);
        Verify(Member(body.Length,65,false,Index(15,body.Length,body)),body,true);
        Verify(Member(body.Length,64,false,Index(15,body.Length,body)),body,false);
        var reserved=Index(15,body.Length,body);reserved[10]=1;
        Reject(Member(body.Length,1,false,reserved),body.Length);
        var half=z.Wrap(block.AsSpan(0,block.Length/2)).ToArray();
        Reject(Member(block.Length,1,false,Index(21,block.Length,[..half,..half])),block.Length);
        Console.WriteLine("NCZ layout, 128 MiB windows, 402-section updates, trailing empty sections, indexed frames and truncation checks passed.");
    }
}
