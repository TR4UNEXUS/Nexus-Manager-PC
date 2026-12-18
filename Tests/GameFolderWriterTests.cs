using System.Text;
using Nexus.Pc;

static class GameFolderWriterTests
{
    sealed class Meter(Action<Activity> read) : IProgress<Activity>
    {
        public void Report(Activity value) => read(value);
    }

    public static void Run(string scratch)
    {
        var inputs = Directory.CreateDirectory(Path.Combine(scratch,"folder-inputs")).FullName;
        var usb = Directory.CreateDirectory(Path.Combine(scratch,"folder-usb")).FullName;
        var titles = new Dictionary<byte,string?> { [1]="Mario Kart 8 Deluxe", [2]="Mario Kart 8 Deluxe",
            [3]="CON", [4]=null, [5]=new string('澄',140) };
        static void Expect(bool condition,string reason) { if (!condition) throw new Exception(reason); }
        GameFolderPackage Read(string path)
        {
            using var file=File.OpenRead(path);
            var id=(byte)file.ReadByte(); var type=file.ReadByte(); var version=file.ReadByte();
            var family=(ulong)id<<16;
            var partId=family+(ulong)type;
            if(id==6 && type==2)partId=family+0x1000+(ulong)(version | (file.ReadByte()<<8));
            var game=new Game(partId,(uint)version,type switch {0=>"Base game",1=>"Update",_=>"DLC"}){FamilyId=family};
            return new(path,family,type==2?null:titles[id],[game]);
        }
        GameFolderPackage Source(string name,byte id,byte type,byte version,int size=32,int variant=0)
        {
            var path=Path.Combine(inputs,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] data=new byte[size];
            data[0]=id;data[1]=type;data[2]=version;data[^1]=(byte)variant;
            File.WriteAllBytes(path,data);
            return Read(path);
        }
        GameFolderCopyResult Add(params GameFolderPackage[] packages)
            => new GameFolderWriter(usb,Read,default).Copy(packages);

        // Non-retail payload bytes are copied verbatim. Receipts describe the
        // actual USB files, including an update added in a later PC session.
        titles[9]="Café Direct";
        var edited=Source("custom base.nsp",9,0,0,variant:93);
        var patched=Source("custom update.nsp",9,1,1,variant:77);
        var copied=Add(edited,patched);
        string memo=Path.Combine(usb,"nexus","pc-import","v1","direct-play","0000000000090000.link");
        var lines=File.ReadAllLines(memo);
        Expect(copied.Copied.Count==2 && lines.Length==6 && lines[0]=="NXDP1" && lines[1]=="0000000000090000" &&
            Guid.TryParseExact(lines[2],"N",out _) && lines[3]=="/Games/Café Direct","Discover the Direct Play family");
        Expect(lines[4]=="32\t/Games/Café Direct/custom base.nsp" && lines[5]=="32\t/Games/Café Direct/custom update.nsp","List final USB paths and sizes");
        string onUsb=Path.Combine(copied.Folders.Single(),"custom base.nsp");
        Expect(File.ReadAllBytes(onUsb).SequenceEqual(File.ReadAllBytes(edited.SourcePath)),"Preserve edited bytes");
        Expect(Add(Read(onUsb)).Reused.Count==1 && File.ReadAllLines(memo)[2]!=lines[2],"Explicit requeue publishes a fresh receipt in place");
        var last=File.ReadAllBytes(memo);
        var conflict=Source("variant/custom base.nsp",9,0,0,variant:22);
        Expect(Add(conflict).Failures.Count==1 && last.SequenceEqual(File.ReadAllBytes(memo)),"Failed copy cannot publish an import");
        titles[10]="Pokémon™ @ Home®";
        var unicodeBase=Source("Café™ @ Home®.nsp",10,0,0);
        var oldUpdate=Source("Pokémon™ @ Update.nsp",10,1,1);
        var addOn=Source("Expansion™ @ Home.nsp",10,2,1);
        var gameFolder=Add(unicodeBase,oldUpdate,addOn).Folders.Single();
        var oldPath=Path.Combine(gameFolder,Path.GetFileName(oldUpdate.SourcePath));
        var freshUpdate=Source("Pokémon™ @ Update 2.nsp",10,1,2);
        var freshCopy=Add(freshUpdate);
        Expect(freshCopy.Failures.Count==0 && freshCopy.OldUpdatesRemoved==1 && !File.Exists(oldPath),"Remove superseded standalone update");
        var special=Path.Combine(usb,"nexus","pc-import","v1","direct-play","00000000000A0000.link");
        var savedTime=File.GetLastWriteTimeUtc(Path.Combine(gameFolder,Path.GetFileName(unicodeBase.SourcePath)));
        // Simulate updating the same drive after that update was already linked on the console.
        File.Copy(oldUpdate.SourcePath,oldPath);
        var shard=Directory.CreateDirectory(Path.Combine(usb,"registered","00000000")).FullName;
        byte[] descriptor=new byte[512];"NXPKREF1"u8.CopyTo(descriptor);
        Encoding.UTF8.GetBytes("/Games/Pokémon™ @ Home®/Pokémon™ @ Update.nsp").CopyTo(descriptor,56);
        File.WriteAllBytes(Path.Combine(shard,new string('a',32)+".nca"),descriptor);
        var kept=Add(freshUpdate);
        Expect(kept.Failures.Count==0 && kept.CleanupNotes.Count==1 && File.Exists(oldPath),"Keep an active console link");
        var writer=new GameFolderWriter(usb,Read,default);
        var listed=writer.ReadLibrary().Single(g=>g.Id==(10ul<<16));
        File.Delete(special);writer.ImportExisting(listed);
        var request=File.ReadAllText(special,new UTF8Encoding(false,true));
        Expect(request.Contains("/Games/Pokémon™ @ Home®/Café™ @ Home®.nsp") && request.Contains("Expansion™ @ Home.nsp") &&
            request.Contains("Pokémon™ @ Update 2.nsp") && !request.Contains("Pokémon™ @ Update.nsp"),"Recreate a Unicode import for the current base, DLC and newest update");
        Expect(savedTime==File.GetLastWriteTimeUtc(Path.Combine(gameFolder,Path.GetFileName(unicodeBase.SourcePath))),"Manual import does not rewrite games");
        var game=Source("renamed.nsz",1,0,0);
        var update=Source("update.xcz",1,1,1);
        var dlc=Source("DLC [titleid].nsp",1,2,3);
        var first=Add(dlc,game,update);
        var folder=first.Folders.Single();
        Expect(Path.GetFileName(folder)=="Mario Kart 8 Deluxe" && first.Copied.Count==3,"Group base, update and DLC");
        Expect(File.ReadAllBytes(Path.Combine(folder,"renamed.nsz")).SequenceEqual(File.ReadAllBytes(game.SourcePath)),"Keep compressed bytes");
        Expect(Add(game).Reused.Count==1,"Repeat skip");
        Expect(Add(Read(Path.Combine(folder,"update.xcz"))).Reused.Count==1,"Already in place on USB");

        string renamed=Path.Combine(Path.GetDirectoryName(folder)!,"My kart games");
        Directory.Move(folder,renamed);
        Directory.CreateDirectory(Path.Combine(renamed,"DLC"));
        File.Move(Path.Combine(renamed,"DLC [titleid].nsp"),Path.Combine(renamed,"DLC","bonus.nsp"));
        var repeat=Add(dlc);
        Expect(repeat.Reused.Count==1 && repeat.Folders.Single()==renamed,"Reuse a renamed nested original");
        var newUpdate=Source("new/update.xcz",1,1,2);
        Expect(Add(newUpdate).Copied.Count==1 && Directory.GetFiles(renamed,"*.xcz").Length==2,"Different update version reusing filename");
        var different=Source("other/update.xcz",1,1,1,variant:8);
        var sameName=Add(different,Source("auxiliary.xci",3,0,0));
        Expect(sameName.Failures.Count==1 && sameName.Copied.Count==1,"Conflict only fails one item");
        Expect(Path.GetFileName(sameName.Folders.Single())=="_CON","Exclude reserved Windows device names");
        Expect(File.ReadAllBytes(Path.Combine(renamed,"update.xcz"))[2]==1,"Never replace existing package");

        Directory.Move(renamed,folder);
        var other=Add(Source("other.nsp",2,0,0));
        Expect(other.Folders.Single()!=folder && Path.GetFileName(other.Folders.Single()).Contains("0000000000020000"),"No mixing of namesakes");
        var fallback=Add(Source("Unnamed Game [id] [DLC].nsp",4,2,5));
        Expect(Path.GetFileName(fallback.Folders.Single())=="Unnamed Game","Fallback folder title");
        var unicode=Add(Source(new string('あ',63)+".xci",5,0,0));
        Expect(unicode.Copied.Count==1 && Encoding.UTF8.GetByteCount("/"+Path.GetRelativePath(usb,Directory.GetFiles(unicode.Folders.Single()).Single()).Replace('\\','/'))<=255,"UTF-8 Switch path cap");

        using var cancel=new CancellationTokenSource();
        var large=Source("late.nsz",1,1,5,2*1024*1024);
        var meter=new Meter(a=>{if(a.Stage.StartsWith("Copying"))cancel.Cancel();});
        var partial=new GameFolderCopyResult();
        try { new GameFolderWriter(usb,Read,cancel.Token).Copy([game,large],meter,partial); throw new Exception("Failed to cancel"); }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested) { }
        string stage=Path.Combine(usb,"nexus","pc-import","v1","game-folders","transfer.partial");
        Expect(partial.Reused.Count==1 && !File.Exists(Path.Combine(folder,"late.nsz")) && !File.Exists(stage),"Cancel preserves earlier results and cleans temp");
        File.WriteAllBytes(stage,[1,2,3]);
        Expect(Add(large).Copied.Count==1,"Retry failed copy");

        var full=Directory.CreateDirectory(Path.Combine(usb,"Games","Capacity")).FullName;
        titles[6]="Capacity";
        void Part(int i)
        {
            File.WriteAllBytes(Path.Combine(full,i+".nsp"),[6,(byte)Math.Min(i,2),(byte)i,(byte)(i>>8)]);
        }
        for(int i=0;i<266;i++)Part(i);
        var reused=Add(Read(Path.Combine(full,"0.nsp")));
        string import=Path.Combine(usb,"nexus","pc-import","v1","direct-play","0000000000060000.link");
        Expect(reused.Reused.Count==1 && File.ReadAllLines(import).Length==270,"Base, update and 264 DLC in one request.");
        for(int i=266;i<GameFolderWriter.MaxPackages;i++)Part(i);
        string fullOriginal=Path.Combine(full,"0.nsz");
        File.Copy(Path.Combine(full,"0.nsp"),fullOriginal);
        var atLimit=Add(Read(fullOriginal));
        Expect(atLimit.Reused.Count==1 && atLimit.Folders.Single()==full,"Count each original and its converted NSP as one Switch link.");
        var receipt=File.ReadAllLines(import);
        Expect(receipt.Length==1028 && receipt.Skip(4).Distinct().Count()==1024,"All 1,024 playable files are in the request.");
        var exceeds=Add(Source("extra-capacity.nsp",6,2,0,variant:1));
        Expect(exceeds.Copied.Count==0 && exceeds.Failures.Count==1 && receipt.SequenceEqual(File.ReadAllLines(import)),
            "Reject a 1,025th distinct output without replacing the good request.");
        Console.WriteLine("Game folder grouping, original bytes, names, existing libraries, collisions, cancellation and retry passed.");
    }

    public static void RunPrepared(string scratch,string fixture,LibHac.Common.Keys.KeySet keys)
    {
        string solid=Path.Combine(scratch,"solid.nsz");
        if (!File.Exists(solid)) return;
        var usb=Directory.CreateDirectory(Path.Combine(scratch,"prepared-folder-usb")).FullName;
        var original=Directory.CreateDirectory(Path.Combine(usb,"Games","Original manually named game")).FullName;
        var inside=Path.Combine(original,"My game base.nsz");
        File.Copy(solid,inside);
        var before=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(inside));
        GameFolderPackage Read(string path)=>GameFolderMetadata.Read(path,keys,default);
        var manager=new GameFolderWriter(usb,Read,default,prepare:(p,s,t)=>GameFolderPreparation.Open(p,s,keys,t));
        var result=manager.Copy([Read(solid)]);
        if (result.Failures.Count!=0) throw new Exception(string.Join("; ",result.Failures.Select(f=>f.Reason)));
        var ready=result.Folders.Single();
        string prepared=Path.ChangeExtension(inside,".nsp");
        if (ready!=original || result.Copied.Count!=1 || !File.Exists(prepared) || Directory.GetFiles(ready).Length!=2 ||
            !before.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(inside))))
            throw new Exception("Convert beside the actual USB original, including its renamed stem, even if the selected source is outside USB.");
        if (!Read(prepared).Games.SequenceEqual(Read(inside).Games)) throw new Exception("Prepared folder has the wrong game metadata");
        var reused=manager.Copy([Read(inside)]);
        if (reused.Reused.Count!=1 || reused.Folders.Single()!=ready) throw new Exception("Failed to reuse verified in-place preparation.");
        var extras=Path.Combine(Path.GetDirectoryName(fixture)!,"extras.nsp");
        if (File.Exists(extras))
        {
            var older=Directory.CreateDirectory(Path.Combine(usb,"Games","Old [PC Ready]")).FullName;
            File.Copy(extras,Path.Combine(older,"Extras.nsp"));
            var nested=Directory.CreateDirectory(Path.Combine(ready,"Updates")).FullName;
            var update=Path.Combine(nested,"My update.nsz");
            File.Copy(extras,update);
            var updated=manager.Copy([Read(update)]);
            if (updated.Copied.Count!=1 || updated.Folders.Single()!=ready || !File.Exists(Path.ChangeExtension(update,".nsp")))
                throw new Exception("Put a converted update alongside its nested USB original in the same folder as the base.");
            var again=manager.Copy([Read(update)]);
            if (again.Reused.Count!=1 || again.Folders.Single()!=ready)
                throw new Exception("Repeated update queue must reuse the matching sibling in the base folder.");
        }
        Console.WriteLine("Verified in-place conversion, original preservation, renamed/nested siblings, repeats and adding updates to the base game's folder.");
        RunIndexed(scratch,keys);
    }

    static void RunIndexed(string scratch,LibHac.Common.Keys.KeySet keys)
    {
        var usb=Directory.CreateDirectory(Path.Combine(scratch,"indexed-folder-usb")).FullName;
        var source=Path.Combine(scratch,"solid.nsz");
        GameFolderPackage Read(string path)=>GameFolderMetadata.Read(path,keys,default);
        GameFolderWriter Writer(CancellationToken cancel,Action? check=null) => new(usb,Read,cancel,check,
            index:(path,input,ct,progress)=>GameFolderIndexFiles.Stage(usb,path,input,keys,ct,progress,check));
        static void Require(bool condition,string reason)
        {
            if (!condition) throw new Exception(reason);
        }
        static void Success(GameFolderCopyResult result)
        {
            Require(result.Failures.Count==0,string.Join("; ",result.Failures.Select(f=>f.Reason)));
        }
        var result=Writer(default).Copy([Read(source)]);
        Success(result);
        var dest=Directory.GetFiles(result.Folders.Single()).Single();
        var indexes=Directory.GetFiles(usb,"*.nxi",SearchOption.AllDirectories);
        Require(result.Copied.Count==1 && result.IndexesBuilt==1 && indexes.Length==1,"New solid copied with sidecar");
        Require(Path.GetExtension(dest)==".nsz" && File.ReadAllBytes(dest).SequenceEqual(File.ReadAllBytes(source)),"Original NSZ bytes preserved");
        var again=Writer(default).Copy([Read(dest)]);
        Success(again);
        Require(again.Reused.Count==1 && again.IndexesBuilt==0 && again.IndexesReused==1,"Existing package and index reused");
        File.Delete(indexes.Single());
        long lastIndexProgress=0;
        var recovered=Writer(default).Copy([Read(dest)],new Meter(a=>{
            if(a.Stage.StartsWith("Indexing")) lastIndexProgress=a.Done;
        }));
        Success(recovered);
        Require(recovered.Reused.Count==1 && recovered.IndexesBuilt==1,"Repair missing index for an in-place package");
        Require(lastIndexProgress==new FileInfo(dest).Length,"In-place index reaches 100% without reserving time for a copy");
        var stamp=File.GetLastWriteTimeUtc(dest);
        File.Delete(indexes.Single());
        var fromOutside=Writer(default).Copy([Read(source)]);
        Success(fromOutside);
        Require(fromOutside.IndexesBuilt==1 && fromOutside.Reused.Count==1 && File.GetLastWriteTimeUtc(dest)==stamp,"Missing index rebuilt for identical external source without replacing USB package");
        var badSource=Path.Combine(scratch,"solid-sample.xcz");
        using var cancelled=new CancellationTokenSource();
        var meter=new Meter(a=>{if(a.Stage.StartsWith("Indexing")) cancelled.Cancel();});
        try { Writer(cancelled.Token).Copy([Read(badSource)],meter); throw new Exception("Indexing was not cancelled."); }
        catch(OperationCanceledException) when(cancelled.IsCancellationRequested) { }
        Require(!Directory.GetFiles(usb,"*.xcz",SearchOption.AllDirectories).Any() &&
                Directory.GetFiles(usb,"*.nxi",SearchOption.AllDirectories).Length==1,"Cancellation preserves published files");
        bool interrupted=false;
        void BeforePackagePublish()
        {
            if (interrupted || !File.Exists(Path.Combine(usb,"nexus/pc-import/v1/game-folders/transfer.partial")) ||
                Directory.GetFiles(usb,"*.nxi",SearchOption.AllDirectories).Length!=2) return;
            interrupted=true;
            throw new IOException("Simulated failure before the original package is published.");
        }
        var rollback=Writer(default,BeforePackagePublish).Copy([Read(badSource)]);
        Require(interrupted && rollback.Failures.Count==1 && !Directory.GetFiles(usb,"*.xcz",SearchOption.AllDirectories).Any() &&
                Directory.GetFiles(usb,"*.nxi",SearchOption.AllDirectories).Length==1 &&
                !Directory.GetFiles(usb,"*.partial",SearchOption.AllDirectories).Any(),"Failure before final package rename rolls back only this attempt's index and temporary files");
        var xcz=Writer(default).Copy([Read(badSource)]);
        Success(xcz);
        Require(xcz.Copied.Count==1 && xcz.IndexesBuilt==1,"Secure partition XCZ written unchanged and indexed after retry");
        Console.WriteLine("Verified original NSZ/XCZ indexing, existing package reuse, missing-index repair and cancellation.");
    }
}
