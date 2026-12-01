using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Nexus.Pc;

// A trimmed Direct Play cartridge image containing the secure game partition.
internal static class DirectPlayXci
{
    const int Sector = 0x200, RootOffset = 0xf000;
    internal static int Padding(long size) => (int)((Sector - size % Sector) % Sector);

    static byte[] Directory(IReadOnlyList<(string Name,long Size,byte[] FirstBlock)> entries)
    {
        var names=entries.Select(e=>Encoding.UTF8.GetBytes(e.Name)).ToArray();
        int raw=checked(16+64*entries.Count+names.Sum(n=>n.Length+1));
        var table=new byte[raw+Padding(raw)];
        using var writer=new BinaryWriter(new MemoryStream(table));
        writer.Write("HFS0"u8);writer.Write(entries.Count);writer.Write(table.Length-16-64*entries.Count);writer.Write(0);
        int nameAt=0;
        long offset=0;
        for(int i=0;i<entries.Count;i++){
            var e=entries[i];
            writer.Write(offset);writer.Write(e.Size);writer.Write(nameAt);writer.Write(e.FirstBlock.Length);
            writer.Write(0L);writer.Write(SHA256.HashData(e.FirstBlock));
            offset=checked(offset+e.Size+Padding(e.Size));nameAt+=names[i].Length+1;
        }
        foreach(var n in names){writer.Write(n);writer.Write((byte)0);}
        return table;
    }

    internal static byte[] Header(Stream source,IReadOnlyList<(string Name,Part Data)> members)
    {
        var entries=new List<(string,long,byte[])>();
        long payload=0;
        foreach(var (name,part) in members){
            source.Position=part.Offset;
            var first=new byte[(int)Math.Min(Sector,part.Size)];
            source.ReadExactly(first); // NCZ stores the original NCA header verbatim.
            entries.Add((name,part.Size,first));
            payload=checked(payload+part.Size+Padding(part.Size));
        }
        var secure=Directory(entries);
        var root=Directory([("secure",secure.Length+payload,secure[..Sector])]);
        var prefix=new byte[RootOffset+root.Length+secure.Length];
        // Keep available gamecard header fields, including images with a prepended key area.
        foreach(var start in new[]{0,0x1000}){
            if(source.Length<start+Sector)continue;
            source.Position=start;
            source.ReadExactly(prefix.AsSpan(0,Sector));
            if(prefix.AsSpan(0x100,4).SequenceEqual("HEAD"u8))break;
            prefix.AsSpan(0,Sector).Clear();
        }
        "HEAD"u8.CopyTo(prefix.AsSpan(0x100));
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(0x104),(uint)((RootOffset+root.Length)/Sector));
        BinaryPrimitives.WriteUInt64LittleEndian(prefix.AsSpan(0x118),(ulong)((prefix.Length+payload)/Sector-1));
        BinaryPrimitives.WriteInt64LittleEndian(prefix.AsSpan(0x130),RootOffset);
        BinaryPrimitives.WriteInt64LittleEndian(prefix.AsSpan(0x138),root.Length);
        SHA256.HashData(root).CopyTo(prefix,0x140);
        root.CopyTo(prefix,RootOffset);secure.CopyTo(prefix,RootOffset+root.Length);
        return prefix;
    }
}
