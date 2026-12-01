using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Nexus.Pc;

static class ConnectedLibraryTests
{
    public static void Run(string root){
        const string session="0123456789abcdef0123456789abcdef",title="0100000000100000";
        var sample=$"NXREMOTE1\t{session}\ngame\tgame:2:{title}\tCafé™\t2\t4000\nticket\tticket:{session}\tCafé™\tused\t0\nport\t-\tPort\t0\t/switch/PC Ports/Port/a.nro\n";
        var lib=ConsoleLibrary.Parse(sample);
        if(lib.Rows.Count!=3||lib.Rows[0].Name!="Café™"||!lib.Rows[0].CanRequest||lib.Rows[1].CanRequest||lib.Rows[2].CanRequest)throw new Exception("Unsafe remote classification.");
        if(lib.Rows[2].Kind!="nro")throw new Exception("Legacy NRO listed as a port.");
        var homebrew=ConsoleLibrary.Parse(sample+"port\t-\tUppercase\t2\t/switch/homebrew.NRO\nport\t-\tFolder-based port\t0\t\n");
        if(homebrew.Rows[3].Kind!="nro"||homebrew.Rows[4].Kind!="port"||homebrew.Rows.Skip(2).Any(r=>r.CanRequest))throw new Exception("Incorrect homebrew file type or delete action.");
        var removal=ConsoleLibrary.Parse(sample+"port\t-\tRoot app\t2\t/switch/app.nro\nnotice\tNRO removal options: 22\nnotice\tDirect Play uploads available\n");
        if(!removal.DirectUploads||!removal.Rows[2].NroFolder||removal.Rows[3].NroFolder||
            Encoding.ASCII.GetString(removal.Request(removal.Rows[2],true))!=session+"\tnro:0:folder\n"||
            Encoding.ASCII.GetString(removal.Request(removal.Rows[3]))!=session+"\tnro:1:file\n")throw new Exception("Wrong removal scope.");
        try{removal.Request(removal.Rows[3],true);throw new Exception("Switch folder removal accepted.");}catch(InvalidOperationException){}
        if(Encoding.ASCII.GetString(lib.Request(lib.Rows[0]))!=$"{session}\tgame:2:{title}\n")throw new Exception("Invalid request.");
        try{lib.Request(lib.Rows[1]);throw new Exception("Used ticket could be requested.");}catch(InvalidOperationException){}
        try{ConsoleLibrary.Parse(sample+$"game\tgame:2:{title}\tAlias\t2\t1\n");throw new Exception("Duplicate accepted.");}catch(InvalidDataException){}
        var partial=ConsoleLibrary.Parse($"NXREMOTE1\t{session}\nnotice\tRegistered on HOME: {title} Café™\nticket\tticket:{session}\tCafé™ (DLC)\tuncertain\tregistered\nnotice\tUSB disconnected\n");
        if(partial.Rows.Count!=2 || partial.Rows[0].Kind!="registeredGame" || partial.Rows[0].Name!="Café™" ||
           partial.Rows[1].Location!="registered" || partial.Rows[1].Name!="Café™ (DLC)" ||
           partial.Rows.Any(r=>r.CanRequest) || partial.Notices.Single()!="USB disconnected")
            throw new Exception("Named tickets and partially checked games must remain visible and protected.");
        var art=ConsoleLibrary.Parse(sample+$"port\t{title}\tGame port\t2\t/switch/Pórt/a.NRO\nnotice\tGame and NRO artwork pages: 1\n");
        var keys=art.Rows.Select(r=>r.ArtworkKey).Where(k=>k!="").ToHashSet();
        if(!art.IsNroShortcut(art.Rows[0])||art.IsNroShortcut(art.Rows[1])||art.ArtworkPages!=1)throw new Exception("Shortcut classification failed.");
        art.ReadArtworkPage($"NXICONS1\t{session}\ng:{title}\tFFD8FFD9\nn:2:/switch/Pórt/a.NRO\tFFD8FFD9\nn:0:/unlisted.nro\tFFD8FFD9\n",keys);
        if(art.Artwork.Count!=2||!art.Artwork.ContainsKey(art.Rows[3].ArtworkKey)||art.Notices.Count!=0)throw new Exception("Artwork identity mismatch.");
        try{art.ReadArtworkPage("NXICONS1\told\n",keys);throw new Exception("Stale artwork accepted.");}catch(InvalidDataException){}
        var drive=Path.Combine(root,"snapshots");Directory.CreateDirectory(Path.Combine(drive,"nexus"));
        void Slot(char slot,ulong serial,string name,bool tear){
            var data=Encoding.UTF8.GetBytes($"NXUSB1\ntitle\t{title}\t{title}\t128\t0\t4000\t{name}\n");
            var header=new byte[56];"NXMAP001"u8.CopyTo(header);BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8),serial);BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16),(ulong)data.Length);SHA256.HashData(data).CopyTo(header,24);
            if(tear)data[^1]^=1;
            File.WriteAllBytes(Path.Combine(drive,"nexus",$"library-{slot}.map"),[..header,..data]);
        }
        Slot('a',8,"Old",false);Slot('b',9,"New",true);
        if(ConsoleLibrary.MountedMap(drive).Single().Name!="Old")throw new Exception("Torn map displaced a good copy.");
        Slot('b',9,"New",false);if(ConsoleLibrary.MountedMap(drive).Single().Name!="New")throw new Exception("New map ignored.");
        Console.WriteLine("Connected library, read-only tickets, request identity, UTF-8 and interrupted USB map updates passed.");
    }
}
