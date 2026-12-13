using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Nexus.Pc;

static class ConnectedLibraryTests
{
    static void CheckLegacyNames(string session, string title)
    {
        string header = $"NXREMOTE1\t{session}\nnotice\t";
        string game = $"\ngame\tgame:2:{title}\tCafé™ ";
        int padding = 1272 - Encoding.UTF8.GetByteCount(header + game);
        byte[] data = [
            .. Encoding.UTF8.GetBytes(header + new string('a', padding) + game), 0x96,
            .. Encoding.UTF8.GetBytes($" 東京 🎮\t2\t4000\r\nticket\tticket:{session}\tIt"), 0x92,
            .. Encoding.UTF8.GetBytes($"s mine\tused\t0\nnotice\tRegistered on HOME: {title} Démo"), 0x99,
            .. "\nport\t-\tBad path\t0\t/switch/bad"u8, 0x96,
            .. ".nro\nport\t-\tApp "u8, 0x96, .. " Test\t0\t/switch/App/Test.nro\nnotice\tNRO removal options: 22\n"u8
        ];
        try {
            new UTF8Encoding(false, true).GetString(data);
            throw new Exception("Expected the original decoder to reject byte 0x96 at offset 1272.");
        } catch (DecoderFallbackException e) when (e.Index == 1272 && e.BytesUnknown is [0x96]) { }
        var library = ConsoleLibrary.Parse(SwitchLibraryText.DecodeFile("library.tsv", data));
        if (library.Rows.Count != 5 || library.Rows[0].Name != "Café™ – 東京 🎮" ||
            library.Rows[1].Name != "It’s mine" || library.Rows[2].Name != "Démo™" ||
            library.Rows[3].CanRequest || library.Rows[4].Name != "App – Test" ||
            library.Rows[4].Key != "nro:1:file" || library.Session != session ||
            library.Rows[0].Key != $"game:2:{title}") throw new Exception("Mixed-encoding library lost names or action identities.");
        foreach (var file in new[] { "icons-0000.tsv", "mods.tsv", "library.tsv" }) {
            byte[] broken = [.. "NXREMOTE1\t"u8, 0x96, .. "\n"u8];
            try { SwitchLibraryText.DecodeFile(file, broken); throw new Exception("Invalid identifier was repaired."); }
            catch (InvalidDataException) { }
        }
        string prefix = $"NXREMOTE1\t{session}\nnotice\tDirect Play source list incomplete for {title}\n";
        byte[] mixedPaths = [
            .. Encoding.UTF8.GetBytes(prefix + $"notice\tDirect Play source {title} /Games/Bad"), 0x96,
            .. Encoding.UTF8.GetBytes($"/base.nsp\nnotice\tDirect Play source {title} /Games/世界/base.xci\n")
        ];
        var paths = ConsoleLibrary.Parse(SwitchLibraryText.DecodeFile("library.tsv", mixedPaths));
        if (paths.Notices.Count != 2 || paths.LinkedFiles[title].Single() != "/Games/世界/base.xci")
            throw new Exception("A missing Direct Play path hid the library or was silently renamed.");
        Console.WriteLine("Recovered byte 96 at offset 1272 and preserved UTF-8, title IDs and removal indices.");
    }

    public static void Run(string root){
        const string session="0123456789abcdef0123456789abcdef",title="0100000000100000";
        CheckLegacyNames(session,title);
        var sample=$"NXREMOTE1\t{session}\ngame\tgame:2:{title}\tCafé™\t2\t4000\nticket\tticket:{session}\tCafé™\tused\t0\nport\t-\tPort\t0\t/switch/PC Ports/Port/a.nro\n";
        var lib=ConsoleLibrary.Parse(sample);
        var current=ConsoleLibrary.Parse(sample+"notice\tWi-Fi installs to SD card and system memory available\n");
        if(!current.WifiStorageDestinations || current.Notices.Count!=0 || lib.WifiStorageDestinations ||
           current.InstallTarget(ConsoleLibrary.SdCard)!=ConsoleLibrary.SdCard ||
           current.InstallTarget(ConsoleLibrary.SystemMemory)!=ConsoleLibrary.SystemMemory ||
           current.InstallTarget(ConsoleLibrary.UsbDrive)!=lib.InstallVolume)throw new Exception("Wrong Wi-Fi install destination.");
        try{lib.InstallTarget(ConsoleLibrary.SystemMemory);throw new Exception("Old console accepted internal storage.");}catch(InvalidOperationException){}
        var shared=ConsoleLibrary.Parse(sample+"notice\tShared USB libraries and game mods available\nnotice\tUSB mod registered "+title+"\nnotice\tDirect Play source "+title+" /Games/Café™/base.xci\n");
        string export=Encoding.UTF8.GetString(SharedUsb.Index(shared));
        if(!shared.SharedUsbAvailable||!shared.RegisteredMods.Contains(title)||!export.Contains($"G\t{title}\t2\tCafé™\n")||
            !export.Contains($"T\t{session}\n")||!export.Contains($"P\t{title}\t/Games/Café™/base.xci\n")||export.Contains("NXREMOTE1"))
            throw new Exception("Library handoff contents differ.");
        var storageLibrary=ConsoleLibrary.Parse(sample+"notice\tBrowser deletion available\n");
        if(!storageLibrary.BrowserDeletion || lib.BrowserDeletion || storageLibrary.Notices.Count!=0)throw new Exception("Browser deletion capability.");
        var sorting=new ConsoleLibrary("",[
            new("game","a","alpha","USB","a",50),new("game","b","Bravo","SD","b",200),
            new("game","c","alpha","SD","a",20),new("registeredGame","","Delta","HOME","d"),
            new("game","e","Zulu","Internal","e",70),new("ticket","","AAA","used","t")],[]);
        string Keys(int location,int sort)=>string.Join(',',sorting.InstalledGames(location,sort).Select(x=>x.Detail+x.Location));
        if(Keys(0,0)!="aSD,aUSB,bSD,dHOME,eInternal"||Keys(0,1)!="bSD,eInternal,aUSB,aSD,dHOME"||
           Keys(0,2)!="aSD,aUSB,eInternal,bSD,dHOME"||Keys(0,3)!="aSD,bSD,aUSB,eInternal,dHOME"||
           Keys(1,0)!="aSD,bSD"||Keys(2,0)!="aUSB"||Keys(3,0)!="eInternal"||Keys(4,0)!="dHOME")
            throw new Exception("Installed game sorting, mixed storage or unknown sizes.");
        string modRoot=Path.Combine(root,"mods","atmosphere","contents");
        string assets=Directory.CreateDirectory(Path.Combine(modRoot,title,"romfs","a")).FullName;
        File.WriteAllBytes(Path.Combine(assets,"test.bin"),[1,2,3]);
        Directory.CreateDirectory(Path.Combine(modRoot,"0100000000000001","romfs"));
        File.WriteAllText(Path.Combine(assets,".DS_Store"),"Desktop metadata");
        var mod=SharedUsb.ReadMods(Path.Combine(root,"mods"),default).Single();
        if(mod.TitleId!=title||mod.Files.Single().Relative!="romfs/a/test.bin"||
           SharedUsb.ReadMods(Path.Combine(modRoot,title),default).Single().Bundle!=mod.Bundle)throw new Exception("Invalid mod folder selection.");
        File.WriteAllBytes(Path.Combine(assets,"test.bin"),[3,2,1]);
        if(SharedUsb.ReadMods(modRoot,default).Single().Bundle==mod.Bundle)throw new Exception("Changed mod reused old upload folder.");
        // Dropping a single file must never upload its siblings. Overlapping drops only send it once.
        string selected=Path.Combine(assets,"test.bin"), other=Path.Combine(assets,"other.bin");
        File.WriteAllBytes(other,[4,5]);
        var leafDrop=SharedUsb.DroppedMods([selected,selected],default).Single();
        if(leafDrop.Files.Single().Relative!="romfs/a/test.bin")throw new Exception("Dropped mod file scope.");
        var both=SharedUsb.DroppedMods([modRoot,other],default).Single();
        if(both.Files.Count!=2)throw new Exception("Overlapping mod folder selection.");
        for(int i=0;i<1600;i++)File.WriteAllBytes(Path.Combine(assets,$"texture-{i}.bin"),[]);
        var large=SharedUsb.DroppedMods([modRoot,other],default).Single();
        if(large.Files.Count!=1602)throw new Exception("Large Mods tab selection lost files.");
        var currentMods=ConsoleLibrary.Parse(sample+"notice\tLarge USB mod indexes available\n");
        SharedUsb.CheckModIndex(large,currentMods.LargeUsbMods);
        SharedUsb.CheckModIndex(both,lib.LargeUsbMods);
        try{SharedUsb.CheckModIndex(large,lib.LargeUsbMods);throw new Exception("Old firmware accepted a large mod.");}catch(InvalidDataException){}
        var huge=new SharedUsb.Mod(title,"",Enumerable.Range(0,30000).Select(i=>new SharedUsb.ModFile("",$"romfs/x{i}",0,"")).ToList());
        try{SharedUsb.CheckModIndex(huge,true);throw new Exception("Oversized path index accepted.");}catch(InvalidDataException){}
        string review=new('a',64), path=ModFolders.Root+title+"/romfs";
        var listing=ModFolders.Parse($"NXMOD1\nS\tSD\tok\nS\tUSB\tok\nE\tSD\tRomFS\t5\t{title}\t{review}\t{path}\nE\tUSB\tFolder\t12\t\t-\t{ModFolders.Root}Other\n");
        if(listing.Entries.Count!=2||!listing.Entries[0].CanRemove||listing.Entries[0].Size!=5||listing.Entries[1].CanRemove)throw new Exception("Mod folder storage, size or permissions.");
        var installRoot=Directory.CreateDirectory(Path.Combine(root,"mixed-uploads")).FullName;
        var nested=Directory.CreateDirectory(Path.Combine(installRoot,"updates")).FullName;
        foreach(var name in new[]{"1.nsp","2.NSZ","3.xci","4.XCZ","notes.txt"})
            File.WriteAllText(Path.Combine(nested,name),"data");
        var queue=PackageDiscovery.Scan([installRoot,Path.Combine(nested,"4.XCZ")],[]);
        if(queue.Files.Count!=4||queue.AlreadyQueued!=1||queue.Files.Any(f=>f.Size!=4))throw new Exception("Recursive Switch install queue.");
        File.WriteAllText(Path.Combine(nested,"install-only.nsx"),"data");
        var direct=PackageDiscovery.Scan([installRoot,Path.Combine(nested,"2.NSZ"),nested,Path.Combine(nested,"missing")],[],directPlay:true);
        if(!direct.Files.Select(f=>Path.GetFileName(f.Path)).SequenceEqual(["1.nsp","2.NSZ","3.xci","4.XCZ"])
           || direct.AlreadyQueued!=1 || direct.Unreadable!=1)throw new Exception("Direct Play folder and file drop.");
        if(PackageDiscovery.Scan([Path.Combine(nested,"install-only.nsx")],[]).Files.Count!=1)throw new Exception("Regular install lost NSX support.");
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
        void Slot(char slot,ulong serial,string name,bool tear, bool legacy=false){
            var data=Encoding.UTF8.GetBytes($"NXUSB1\ntitle\t{title}\t{title}\t128\t0\t4000\t{name}\n");
            if(legacy)data[^2]=0x96;
            var header=new byte[56];"NXMAP001"u8.CopyTo(header);BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8),serial);BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16),(ulong)data.Length);SHA256.HashData(data).CopyTo(header,24);
            if(tear)data[^1]^=1;
            File.WriteAllBytes(Path.Combine(drive,"nexus",$"library-{slot}.map"),[..header,..data]);
        }
        Slot('a',8,"Old",false);Slot('b',9,"New",true);
        if(ConsoleLibrary.MountedMap(drive).Single().Name!="Old")throw new Exception("Torn map displaced a good copy.");
        Slot('b',9,"New",false);if(ConsoleLibrary.MountedMap(drive).Single().Name!="New")throw new Exception("New map ignored.");
        Slot('a',10,"Café -",false,true);if(ConsoleLibrary.MountedMap(drive).Single().Name!="Café –")throw new Exception("Legacy USB title damaged.");
        Console.WriteLine("Connected library, read-only tickets, request identity, UTF-8 and interrupted USB map updates passed.");
    }
}
