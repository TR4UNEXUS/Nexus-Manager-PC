using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LibHac.Common.Keys;
using LibHac.Tools.FsSystem.NcaUtils;

namespace Nexus.Pc;

public static partial class Library
{
    // Direct Play has two kinds of files. The small references are registered
    // by Switch Manager and the original packages live under Games. Never use
    // an ID alone as permission to remove either one.
    sealed record DirectItem(string Path,long Length,long Stamp,string? Digest);
    sealed record DirectPlan(ulong Title,List<DirectItem> Items);

    static string PendingLink(ulong title)=>$"nexus/pc-import/v1/direct-play/{title:X16}.link";
    static string Original(string root,ulong title,DirectItem item)
    {
        var path=item.Path;
        var parts=path.Split('/');
        Need(parts.All(p=>p.Length>0 && p is not "." and not ".." && !p.EndsWith(' ') && !p.EndsWith('.') &&
            !p.Any(c=>char.IsControl(c)||"\\:*\"<>?|".Contains(c))),"Invalid path in Direct Play recovery.");
        bool game=parts.Length is >=3 and <=9 && parts[0]=="Games" && GameFolderWriter.Supported(path);
        string id=Path.GetFileNameWithoutExtension(parts[^1]);
        bool link=Hex(id,32) && path==Installer.RelativeContentPath(id).Replace('\\','/') && item.Length==512;
        Need(game || link || path==PendingLink(title),"Unknown Direct Play recovery item.");
        return Installer.LocalPath(root,path);
    }

    static void CheckItem(string path,DirectItem item)
    {
        var info=new FileInfo(path);
        Need(info.Length==item.Length && info.LastWriteTimeUtc.Ticks==item.Stamp,
            "A Direct Play file changed. Refresh the library before deleting.");
        if(item.Digest!=null){
            using var f=File.OpenRead(path);
            Need(Convert.ToHexString(SHA256.HashData(f))==item.Digest,"A game link changed during deletion.");
        }
    }

    static void RecoverDirect(string root,string tx,Action check)
    {
        string At(string name)=>SyncPath(root,tx+"/"+name);
        check();
        var journal=At("direct.json");
        Need(new FileInfo(journal).Length<=32*1024*1024,"Oversized Direct Play recovery plan.");
        var plan=JsonSerializer.Deserialize<DirectPlan>(File.ReadAllBytes(journal));
        if(plan?.Items==null || plan.Items.Count is <1 or >65536)throw new InvalidDataException("Invalid Direct Play recovery plan.");
        bool committed=File.Exists(SyncPath(root,tx+".del")) || File.Exists(At("done"));
        for(int i=plan.Items.Count-1;i>=0;--i){
            var held=At(i+".part");
            if(!File.Exists(held))continue;
            check();
            // Recovery may only discard files staged inside this transaction.
            // Never remove or overwrite a file at a path found in a journal.
            if(committed){File.Delete(held);continue;}
            var item=plan.Items[i];
            var path=Original(root,plan.Title,item);
            CheckItem(held,item);
            File.Move(held,path,false);
        }
        check();
        if(!committed)File.Delete(SyncPath(root,tx+".rights"));
        File.Delete(At("rights.tmp"));File.Delete(At("plan.tmp"));
        File.Delete(At("done"));File.Delete(journal);
        Directory.Delete(SyncPath(root,tx),false);
    }

    static DeleteResult DeleteDirect(string root,KeySet keys,Family selected,Inventory now,CancellationToken token,Action check)
    {
        var writer=new GameFolderWriter(root,p=>GameFolderMetadata.Read(p,keys,token),token,check);
        var fresh=writer.ReadLibrary(selected.DirectFolder).SingleOrDefault();
        if(fresh?.Id!=selected.Id || (selected.Id>>56)!=1 || fresh.DirectPackages is not {Count:>0} packages ||
           fresh.DirectSnapshot==null || selected.DirectSnapshot==null || selected.DirectPackages==null ||
           !packages.SetEquals(selected.DirectPackages) || !fresh.DirectSnapshot.OrderBy(p=>p.Key,StringComparer.Ordinal)
                .SequenceEqual(selected.DirectSnapshot.OrderBy(p=>p.Key,StringComparer.Ordinal)) ||
           !fresh.Members.Select(m=>m.Metadata.Game).OrderBy(g=>g.Id).ThenBy(g=>g.Version)
              .SequenceEqual(selected.Members.Select(m=>m.Metadata.Game).OrderBy(g=>g.Id).ThenBy(g=>g.Version)))
            throw new IOException("The game folder changed. Refresh the USB library before deleting.");
        var registered=now.Games.SingleOrDefault(g=>g.Id==fresh.Id);
        var members=registered?.Members.Where(m=>now.LinkedPackages.TryGetValue(m.MetaId,out var src) &&
                packages.Contains(src)).ToList() ?? [];
        var owned=members.SelectMany(m=>m.Metadata.InstalledContent.Select(r=>r.Id).Prepend(m.MetaId)).ToHashSet();
        var protectedIds=now.Games.SelectMany(g=>g.Members).Except(members).SelectMany(AllIds).ToHashSet();
        protectedIds.UnionWith(now.ReservedContent);
        var keep=new HashSet<string>(packages.Comparer);
        var links=new HashSet<string>();
        foreach(var (id,path) in now.LinkedPackages){
            if(!packages.Contains(path))continue;
            Need(owned.Contains(id),"A different registration uses this package. It was kept.");
            if(protectedIds.Contains(id)){keep.Add(path);continue;}
            links.Add(id);
        }
        Need(members.All(m=>links.Contains(m.MetaId) && fresh.Members.Any(x=>x.Metadata.Game.Id==m.Metadata.Game.Id &&
            x.Metadata.Type==m.Metadata.Type && x.Metadata.Game.Version==m.Metadata.Game.Version)),
            "This game has shared or changed registration data. It was kept.");
        var items=new List<DirectItem>();
        void Stage(string path,bool small){
            var rel=Path.GetRelativePath(root,path).Replace('\\','/');
            var f=new FileInfo(path);
            var item=new DirectItem(rel,f.Length,f.LastWriteTimeUtc.Ticks,null);
            Need(Original(root,fresh.Id,item)==path,"The Direct Play path changed.");
            if(small){
                Need(f.Length<=4*1024*1024,"Unexpected game link size.");
                using var stream=File.OpenRead(path);
                item=item with {Digest=Convert.ToHexString(SHA256.HashData(stream))};
            }else Need(fresh.DirectSnapshot[path]==(f.Length,f.LastWriteTimeUtc.Ticks),"A package changed.");
            items.Add(item);
        }
        var rights=new SortedSet<string>(StringComparer.Ordinal);
        foreach(var id in links){
            token.ThrowIfCancellationRequested();check();
            var path=ContentPath(root,id);
            using var input=File.OpenRead(path);
            using var storage=OpenArchive(root,input,id,out _,out var source);
            using var backing=source;
            Need(source!=null && source.Name==now.LinkedPackages[id],"A Direct Play link changed.");
            var header=new Nca(keys,storage).Header;
            if(header.HasRightsId)rights.Add(Packages.Hex(header.RightsId));
            Stage(path,true);
        }
        var pending=Installer.LocalPath(root,PendingLink(fresh.Id));
        if(File.Exists(pending)){
            Need(new FileInfo(pending).Length<=4*1024*1024,"Unexpected Direct Play request size.");
            using var file=File.OpenRead(pending);
            using var text=new StreamReader(file,new UTF8Encoding(false,true));
            Need(text.ReadLine()=="NXDP1" && text.ReadLine()==fresh.Id.ToString("X16") &&
                Guid.TryParseExact(text.ReadLine(),"N",out _),"Unreadable pending Direct Play request.");
            var folder=text.ReadLine();
            if(folder=="/"+Path.GetRelativePath(root,fresh.DirectFolder!).Replace('\\','/')){
                while(text.ReadLine() is {} line){
                    var parts=line.Split('\t');
                    Need(parts.Length==2 && parts[1].StartsWith('/') &&
                        packages.Contains(Installer.LocalPath(root,parts[1][1..])),
                        "The pending request also contains other packages. Refresh the library.");
                }
                Stage(pending,true);
            }
        }
        foreach(var path in packages)if(!keep.Contains(path))Stage(path,false);
        Need(items.Count is >0 and <=65536 && rights.Count<=4096,"No removable packages or too many links.");
        byte[]? receipt=members.Count>0 ? Receipt(registered! with {Members=members}) : null;
        var tx=Guid.NewGuid().ToString("N");
        string At(string name)=>SyncPath(root,tx+"/"+name);
        check();Directory.CreateDirectory(SyncPath(root,tx));
        try{
            using(var f=new FileStream(At("direct.tmp"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(f,new DirectPlan(fresh.Id,items));f.Flush(true);
            }
            File.Move(At("direct.tmp"),At("direct.json"),false);
            if(receipt!=null){
                using(var f=new FileStream(At("plan.tmp"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    f.Write(receipt);f.Flush(true);
                }
                WriteRights(At("rights.tmp"),receipt,rights);
            }
            for(int i=0;i<items.Count;++i){
                token.ThrowIfCancellationRequested();check();
                var item=items[i];var source=Original(root,fresh.Id,item);
                CheckItem(source,item);
                File.Move(source,At(i+".part"),false);
            }
            token.ThrowIfCancellationRequested();check();
            if(receipt==null)File.WriteAllBytes(At("done"),[]);
            else{
                File.Move(At("rights.tmp"),SyncPath(root,tx+".rights"),false);
                File.Move(At("plan.tmp"),SyncPath(root,tx+".del"),false);
            }
        }finally{check();Recover(root,check);}
        return new(items.Count,items.Sum(i=>i.Length),keep.Count,receipt==null?"":tx);
    }
}
