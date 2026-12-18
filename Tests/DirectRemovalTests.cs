using System.Buffers.Binary;
using System.Text;
using Nexus.Pc;
using LibHac.Common.Keys;

static class DirectRemovalTests
{
    static void Check(bool ok,string error){if(!ok)throw new Exception(error);}
    static void Reject(Action a){
        try{a();}catch(Exception e)when(e is IOException or InvalidDataException or OperationCanceledException){Console.WriteLine("Expected refusal: "+e.Message);return;}
        throw new Exception("Expected safe refusal");
    }
    public static void Run(string root,KeySet keys,string input,Package pkg,Package other)
    {
        var game=pkg.Games.Single();
        var dir=Directory.CreateDirectory(Path.Combine(root,"direct-delete")).FullName;
        var games=Directory.CreateDirectory(Path.Combine(dir,"Games","ARMS")).FullName;
        string local=Path.Combine(games,"base.nsp"),note=Path.Combine(games,"user notes.txt");
        File.Copy(input,local);File.WriteAllText(note,"preserve");
        var meta=pkg.Files.Single(f=>f.IsMeta);
        // Only change a byte of a synthetic NCA signature. Its internal CNMT
        // and filesystem hashes stay intact but the file ID no longer matches.
        void Flip(string path,long pos){
            using var f=File.Open(path,FileMode.Open,FileAccess.ReadWrite);
            f.Position=pos;int n=f.ReadByte();f.Position=pos;f.WriteByte((byte)(n^1));
        }
        Flip(local,meta.Part.Offset);
        var paths=new List<string>();
        foreach(var part in pkg.Files){
            var path=Path.Combine(dir,Installer.RelativeContentPath(part.Id));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] bytes=new byte[512];
            "NXPKREF1"u8.CopyTo(bytes);bytes[8]=1;
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16),new FileInfo(local).Length);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(24),part.Part.Offset);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(32),part.Part.Size);
            Convert.FromHexString(part.Id).CopyTo(bytes,40);
            Encoding.UTF8.GetBytes("/Games/ARMS/base.nsp").CopyTo(bytes,56);
            File.WriteAllBytes(path,bytes);paths.Add(path);
        }
        Family Read(string volume){
            var now=Library.Scan(volume,keys,default);
            var writer=new GameFolderWriter(volume,p=>GameFolderMetadata.Read(p,keys,default),default);
            now.IncludeGameFolders(writer.ReadLibrary());
            return now.Games.Single(g=>g.Id==game.Id && g.DirectFolder!=null);
        }
        var chosen=Read(dir);
        var inv=Library.Scan(dir,keys,default);
        inv.IncludeGameFolders([chosen]);
        Check(inv.Games.Count==1 && inv.DeletionWarning==null,"Duplicate or blocked linked package");
        Check(Library.CreateImports(dir,[chosen],keys,default,()=>{}).Ready==1,"pending request");
        var pending=Path.Combine(dir,"nexus","pc-import","v1","direct-play",$"{chosen.Id:X16}.link");
        Check(File.Exists(pending),"request was not created");
        var extra=Path.Combine(games,"other.nsp");
        File.Copy(input,extra);
        Reject(()=>Library.Delete(dir,keys,chosen,default,()=>{}));File.Delete(extra);
        Check(paths.All(File.Exists) && File.Exists(pending),"stale selection changed drive");
        bool failed=false;
        Reject(()=>Library.Delete(dir,keys,chosen,default,()=>{
            if(!File.Exists(local)){failed=true;throw new IOException("disconnect");}
        }));
        Check(failed && Library.NeedsRecovery(dir),"interrupted transaction");
        Library.RecoverInterrupted(dir,()=>{});
        Check(paths.All(File.Exists) && File.Exists(local) && File.Exists(pending) && !Library.NeedsRecovery(dir),"failed rollback");
        var result=Library.Delete(dir,keys,chosen,default,()=>{});
        Check(result.Receipt.Length==32 && !paths.Any(File.Exists) && !File.Exists(local) &&
            !File.Exists(pending) && File.ReadAllText(note)=="preserve","direct deletion did not complete safely");
        var sync=Path.Combine(dir,"nexus","pc-import","v1","removals",result.Receipt);
        Check(File.Exists(sync+".del") && File.Exists(sync+".rights"),"missing removal receipt");
        if(Environment.GetEnvironmentVariable("NEXUS_TEST_DIRECT_RECEIPT") is {Length:>0} save){
            File.Copy(sync+".del",save+".del",true);
            File.Copy(sync+".rights",save+".rights",true);
        }
        File.Copy(input,local);
        var unlinked=Library.Delete(dir,keys,Read(dir),default,()=>{});
        Check(!File.Exists(local)&&unlinked.Receipt==""&&File.Exists(note),"folder-only removal");
        // An intact inner manifest with a changed outer ID may protect other
        // files, but must never authorise deletion of the altered physical game.
        var physical=Directory.CreateDirectory(Path.Combine(root,"protect-only")).FullName;
        Installer.Write(physical,[pkg,other],new Watch(),default);
        var before=Library.Scan(physical,keys,default);
        Family first=before.Games.Single(g=>g.Id==game.Id);
        Family second=before.Games.Single(g=>g.Id!=game.Id);
        var changed=Path.Combine(physical,Installer.RelativeContentPath(meta.Id));
        Flip(changed,0);
        Reject(()=>Library.Delete(physical,keys,first,default,()=>{}));
        var kept=Library.Delete(physical,keys,second,default,()=>{});
        Check(kept.Shared>0 && File.Exists(changed) &&
            pkg.Files.All(c=>File.Exists(Path.Combine(physical,Installer.RelativeContentPath(c.Id)))),"shared data lost");
        Console.WriteLine("Direct Play deletion, matching request, recovery, changed selection, unrelated metadata and shared content passed.");
    }
}
