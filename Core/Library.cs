using System.Security.Cryptography;
using System.Buffers.Binary;
using System.Text;
using LibHac.Common;
using LibHac.Common.Keys;
using LibHac.Fs;
using LibHac.Fs.Fsa;
using Path=System.IO.Path;
using LibHac.Tools.FsSystem;
using LibHac.Tools.FsSystem.NcaUtils;

namespace Nexus.Pc;

public record Member(string MetaId,Manifest Metadata)
{
    public string? DisplayVersion {get;init;}
    public List<string> Issues {get;init;}=[];
    public long Bytes {get;init;}
}
public enum CompressionState { Unknown, NoMarker, CompressedData, Rebuilt, CompressedBase, Compressed, NexusBase, NexusCompressed }
public record Family(ulong Id,string Name,List<Member> Members,long Bytes,bool Complete)
{
    public CompressionState Compression { get; init; }
    public string? DirectFolder { get; init; }
    internal HashSet<string>? DirectPackages { get; init; }
    internal Dictionary<string,(long Length,long Stamp)>? DirectSnapshot {get;init;}
    public byte[]? Icon {get;init;}
}
public record Inventory(List<Family> Games,int Unidentified,Dictionary<string,long> Files)
{
    public string? DeletionBlocker {get;init;}
    public HashSet<string> LinkedIds {get;init;}=[];
    internal Dictionary<string,string> LinkedPackages {get;init;}=[];
    internal HashSet<string> ReservedContent {get;init;}=[];
    internal HashSet<ulong> ReservedFamilies {get;init;}=[];

    // Only coalesce display rows. Keep the ownership scan intact for deletion,
    // recovery and import. A title ID alone cannot distinguish an installed copy.
    public void IncludeGameFolders(List<Family> folders)
    {
        var byId=folders.Where(f=>f.DirectPackages is {Count:>0}).ToLookup(f=>f.Id);
        Games.RemoveAll(game=>game.DirectFolder==null && game.Complete && game.Members.Count>0 &&
            byId[game.Id].Any(folder=>game.Members.All(member=>
                LinkedPackages.TryGetValue(member.MetaId,out var source) &&
                folder.DirectPackages!.Contains(source) &&
                folder.Members.Any(m=>m.Metadata.Game.Id==member.Metadata.Game.Id &&
                    m.Metadata.Game.Version==member.Metadata.Game.Version && m.Metadata.Type==member.Metadata.Type) &&
                member.Metadata.InstalledContent.All(r=>LinkedPackages.TryGetValue(r.Id,out var file) &&
                    folder.DirectPackages.Contains(file)))));
        Games.AddRange(folders);
    }
    public string? DeletionWarning => DeletionBlocker is null ? null :
        "Deletion paused to protect shared files. Manager could not verify the file below. It may belong to a different game. Check it against your original copy, then refresh the USB library.\n\n"+DeletionBlocker;
}
public record DeleteResult(int Files,long Bytes,int Shared,string Receipt);

public static partial class Library
{
    const string Sync="nexus/pc-import/v1/removals";
    static bool Hex(string s,int length)=>s.Length==length&&s.All(Uri.IsHexDigit);
    static string ContentPath(string root,string id)=>Installer.LocalPath(root,Installer.RelativeContentPath(id));
    static IEnumerable<string> AllIds(Member m)=>m.Metadata.References.Select(r=>r.Id).Prepend(m.MetaId);
    static void Need(bool value,string reason){if(!value)throw new InvalidDataException(reason);}

    // The Switch exposes a package member as an NCA. A PC sees the small link
    // on disk and has to resolve the same member before reading its manifest.
    static IStorage OpenArchive(string root,FileStream file,string id,out long size,out FileStream? package)
    {
        size=file.Length;
        package=null;
        if(size!=512){
            if(size<0xc00)throw new InvalidDataException($"The file is {size:N0} bytes. A full NCA header needs 3,072 bytes. Restore this file from your own backup and refresh the library.");
            return new StreamStorage(file,true);
        }
        var record=new byte[512];file.ReadExactly(record);
        Need(record.AsSpan(0,8).SequenceEqual("NXPKREF1"u8),"This file is too short to contain an NCA header.");
        Need(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8))==1 &&
             BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(12))==0,
             "This Direct Play link uses a compressed package. Check its ownership in Switch Manager.");
        Need(Packages.Hex(record.AsSpan(40,16))==id,"The Direct Play link points to a different content ID.");
        int end=Array.IndexOf(record,(byte)0,56);
        Need(end is >56 and <=311,"The Direct Play link has an invalid package path.");
        string name=new UTF8Encoding(false,true).GetString(record,56,end-56);
        Need(name.StartsWith('/') && name[1..].Split('/').All(p=>p.Length>0 && p is not "." and not ".." &&
             !p.EndsWith('.') && !p.EndsWith(' ') && !p.Any(c=>char.IsControl(c)||"\\:*\"<>?|".Contains(c))) &&
             (name.EndsWith(".nsp",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".xci",StringComparison.OrdinalIgnoreCase)),
             "The Direct Play link has an invalid package path.");
        Need(!name.StartsWith("/.nexus-netplay/",StringComparison.OrdinalIgnoreCase),"This game uses a network Direct Play link. Check this library with the server online in Switch Manager.");
        var backing=File.OpenRead(Installer.LocalPath(root,name[1..]));
        try{
            var offset=BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(24));
            long length=BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(32));
            Need(backing.Length==BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(16)) && offset>=0 &&
                 length>=0xc00 && length<=backing.Length && offset<=backing.Length-length,"The linked game package changed or is incomplete.");
            var entries=Packages.PackageDirectory(name,backing);
            Need(entries.Any(e=>e.Offset==offset && e.Size==length &&
                (e.Name.Equals(id+".nca",StringComparison.OrdinalIgnoreCase) || e.Name.Equals(id+".cnmt.nca",StringComparison.OrdinalIgnoreCase))),
                "The source package no longer contains the linked game file at its recorded position.");
            var storage=new StreamStorage(backing,true).Slice(offset,length,false);
            size=length;package=backing;
            return storage;
        }catch{backing.Dispose();throw;}
    }


    public static Inventory Scan(string root,KeySet keys,CancellationToken token,Action<string>? status=null,bool readControls=true)
    {
        var registered=Installer.LocalPath(root,"registered");
        Dictionary<string,long> files=[];
        List<Member> members=[];Dictionary<string,ControlInfo> controls=[];int unknown=0;
        string? blocker=null;
        var damagedPayloads=new Dictionary<string,(byte ExpectedType,string Detail)>();
        var reservedContent=new HashSet<string>();
        var reservedFamilies=new HashSet<ulong>();
        var linkedIds=new HashSet<string>();
        var linkedPackages=new Dictionary<string,string>();
        string Describe(string path,string reason)=>Path.GetRelativePath(root,path)+" — "+reason;
        var compressedContent=new HashSet<string>();
        if(!System.IO.Directory.Exists(registered))return new([],0,files);
        foreach(var folder in System.IO.Directory.EnumerateDirectories(registered)){
            token.ThrowIfCancellationRequested();
            if(!Hex(Path.GetFileName(folder),8))continue;
            Installer.LocalPath(root,Path.GetRelativePath(root,folder));
            foreach(var path in System.IO.Directory.EnumerateFiles(folder,"*.nca")){
                token.ThrowIfCancellationRequested();
                string id=Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
                if(!Hex(id,32)||!ContentPath(root,id).Equals(path,StringComparison.OrdinalIgnoreCase)){
                    unknown++;blocker??=Describe(path,"Unexpected content filename or location.");continue;
                }
                if(!files.TryAdd(id,new FileInfo(path).Length)){
                    unknown++;blocker??=Describe(path,"Duplicate content ID.");continue;
                }
                byte expectedType=0;
                try {
                    using var input=File.OpenRead(path);
                    using var storage=OpenArchive(root,input,id,out long size,out var package);
                    using var backing=package;
                    if(package!=null){linkedIds.Add(id);linkedPackages.Add(id,package.Name);files[id]=size;}
                    var nca=new Nca(keys,storage);
                    expectedType=nca.Header.ContentType switch{
                        NcaContentType.Program=>1,NcaContentType.Data=>2,NcaContentType.Control=>3,_=>0
                    };
                    if(nca.Header.NcaSize!=size)throw new InvalidDataException($"Truncated NCA or incorrect length. Its header declares {nca.Header.NcaSize:N0} bytes and the file contains {size:N0}.");
                    if(readControls && nca.Header.ContentType is NcaContentType.Program or NcaContentType.Data){
                        for(int i=0;i<4;i++)if(nca.Header.IsSectionEnabled(i)&&nca.Header.GetFsHeader(i).ExistsCompressionLayer()){
                            compressedContent.Add(id);break;
                        }
                    }
                    switch(nca.Header.ContentType){
                        case NcaContentType.Meta:
                            bool matches;
                            using(var meta=storage.AsStream(FileAccess.Read,true))
                                matches=Packages.Hex(SHA256.HashData(meta)[..16])==id;
                            // A rebuilt header can change the outer ID. Require the inner
                            // filesystem integrity checks, title, types and references.
                            // Never use a mismatched physical manifest to authorise removal.
                            var owner=Packages.ReadManifest(nca,(nca.Header.TitleId>>56)==5);
                            if(!matches){
                                if(package==null){
                                    unknown++;
                                    reservedContent.Add(id);
                                    reservedContent.UnionWith(owner.References.Select(r=>r.Id));
                                    reservedFamilies.Add(owner.Family);
                                    break;
                                }
                                // OpenArchive independently matched the exact file, name,
                                // offset and length in the backing package. Only a folder
                                // deletion can retire these links, never a physical NCA.
                                reservedFamilies.Add(owner.Family);
                            }
                            members.Add(new(id,owner));break;
                        case NcaContentType.Control when readControls:
                            var control=ControlInfo.Read(nca);if(control!=null)controls[id]=control;break;
                    }
                }catch(Exception ex) when(ex is not OperationCanceledException and not OutOfMemoryException){
                    unknown++;
                    var detail=Describe(path,ex.Message);
                    if(expectedType==0)blocker??=detail;
                    else damagedPayloads.Add(id,(expectedType,detail));
                }
                if(files.Count%128==0)status?.Invoke($"Reading USB library · {files.Count} files");
            }
        }
        // Only an independently read ownership manifest can identify a damaged
        // payload. Unreadable headers and manifests still block all removals.
        if(damagedPayloads.Count>0 && blocker==null){
            var unmatched=damagedPayloads.Keys.ToHashSet();
            foreach(var reference in members.SelectMany(m=>m.Metadata.References))
                if(damagedPayloads.TryGetValue(reference.Id,out var payload)&&payload.ExpectedType==reference.Type)
                    unmatched.Remove(reference.Id);
            if(unmatched.Count>0)blocker=damagedPayloads[unmatched.First()].Detail;
        }
        List<Family> games=[];
        foreach(var group in members.GroupBy(m=>m.Metadata.Family)){
            var items=group.OrderBy(m=>m.Metadata.Game.Id).ThenByDescending(m=>m.Metadata.Game.Version).ThenBy(m=>m.MetaId).Select(m=>{
                var required=m.Metadata.InstalledContent.ToList();
                var issues=new List<string>();
                foreach(var r in required){
                    if(!files.TryGetValue(r.Id,out long size))issues.Add($"Missing file {r.Id}.nca");
                    else if(size!=r.Size)issues.Add($"Size mismatch for {r.Id}.nca ({size:N0} of {r.Size:N0} bytes)");
                    else if(damagedPayloads.TryGetValue(r.Id,out var payload))issues.Add(payload.Detail);
                }
                var version=required.Where(r=>r.Type==3).Select(r=>controls.GetValueOrDefault(r.Id)?.DisplayVersion).FirstOrDefault(v=>v!=null);
                return m with {DisplayVersion=version,Issues=issues,Bytes=AllIds(m).Sum(id=>files.GetValueOrDefault(id))};
            }).ToList();
            var ids=items.SelectMany(AllIds).Distinct().ToArray();
            var artwork=items.Where(m=>m.Metadata.Type is 0x80 or 0x81)
                .OrderByDescending(m=>m.Metadata.Type==0x81).ThenByDescending(m=>m.Metadata.Game.Version)
                .SelectMany(m=>m.Metadata.InstalledContent).Where(r=>r.Type==3)
                .Select(r=>controls.GetValueOrDefault(r.Id)).OfType<ControlInfo>().ToList();
            var name=artwork.Select(c=>c.Name).FirstOrDefault(n=>n!=null);
            if(name==null)foreach(var m in items.OrderBy(m=>m.Metadata.Type!=0x80)){
                var hint=Installer.LocalPath(root,"nexus/pc-import/v1/names/"+m.MetaId+".name");
                if(!File.Exists(hint)||new FileInfo(hint).Length is <=0 or >1024)continue;
                var label=File.ReadAllText(hint);
                if(!string.IsNullOrWhiteSpace(label)&&!label.Any(char.IsControl)){name=label;break;}
            }
            name ??= items.Select(m => TitleCatalogue.GameName(m.Metadata)).FirstOrDefault(n => n != null);
            var complete=items.All(m=>m.Issues.Count==0);
            var bases=items.Where(m=>m.Metadata.Type==0x80).SelectMany(m=>m.Metadata.InstalledContent).ToList();
            var baseControls=bases.Where(r=>r.Type==3).Select(r=>controls.GetValueOrDefault(r.Id)).ToArray();
            var marks=baseControls.Select(c=>c?.Mark).OfType<(ulong Title,bool Nexus)>().Where(m=>m.Title==0||m.Title==group.Key).ToList();
            bool marked=marks.Count>0;
            bool separateUpdate=items.Any(m=>m.Metadata.Type==0x81);
            bool compressedBase=bases.Any(r=>compressedContent.Contains(r.Id));
            var state=marks.Any(m=>m.Nexus)&&compressedBase ? (separateUpdate?CompressionState.NexusBase:CompressionState.NexusCompressed)
                : marked&&compressedBase ? (separateUpdate?CompressionState.CompressedBase:CompressionState.Compressed)
                : marked ? CompressionState.Rebuilt : ids.Any(compressedContent.Contains) ? CompressionState.CompressedData
                : complete&&baseControls.Any(c=>c!=null) ? CompressionState.NoMarker : CompressionState.Unknown;
            games.Add(new Family(group.Key,name??$"Game {group.Key:X16}",items,ids.Sum(id=>files.GetValueOrDefault(id)),complete)
                {Compression=state,Icon=artwork.Select(c=>c.Icon).FirstOrDefault(icon=>icon!=null)});
        }
        if(readControls)CompressedReplacement.IdentifyPreviousCopies(root,games,token);
        return new(games.OrderBy(g=>g.Name,StringComparer.CurrentCultureIgnoreCase).ToList(),unknown,files){DeletionBlocker=blocker,LinkedIds=linkedIds,LinkedPackages=linkedPackages,ReservedContent=reservedContent,ReservedFamilies=reservedFamilies};
    }

    // Little-endian, versioned receipt. Paths and commands are never accepted from the drive.
    internal static byte[] Receipt(Family game)
    {
        using var bytes=new MemoryStream();using var writer=new BinaryWriter(bytes);
        writer.Write("NPD1"u8);writer.Write(game.Id);writer.Write(game.Members.Count);
        foreach(var m in game.Members){
            var info=m.Metadata;writer.Write(info.Game.Id);writer.Write(info.Game.Version);writer.Write(info.Type);
            var installed=info.InstalledContent.ToList();
            writer.Write(Convert.FromHexString(m.MetaId));writer.Write(installed.Count);
            foreach(var c in installed)writer.Write(Convert.FromHexString(c.Id));
        }
        var data=bytes.ToArray();Need(data.Length<=4*1024*1024-32 && game.Members.Count<=4096,"Too many records in this game.");
        return data.Concat(SHA256.HashData(data)).ToArray();
    }

    static string SyncPath(string root,string name)=>Installer.LocalPath(root,Sync+"/"+name);
    internal static FileStream Lock(string root){
        var path=Installer.LocalPath(root,"nexus/pc-import/v1/session.lock");
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    static void Recover(string root,Action check){
        var dir=SyncPath(root,"");System.IO.Directory.CreateDirectory(dir);
        foreach(var folder in System.IO.Directory.EnumerateDirectories(dir)){
            var tx=Path.GetFileName(folder);if(!Guid.TryParseExact(tx,"N",out _))continue;
            SyncPath(root,tx);
            if(File.Exists(SyncPath(root,tx+"/direct.json"))){
                RecoverDirect(root,tx,check);
                continue;
            }
            check();File.Delete(SyncPath(root,tx+"/direct.tmp"));
            bool committed=File.Exists(SyncPath(root,tx+".del"));
            foreach(var item in System.IO.Directory.EnumerateFiles(folder,"*.held")){
                var id=Path.GetFileNameWithoutExtension(item);Need(Hex(id,32),"Unexpected staged USB content.");
                var held=SyncPath(root,tx+"/"+id+".held");check();
                if(committed){File.Delete(held);continue;}
                var original=ContentPath(root,id);Need(!File.Exists(original),"Recovery stopped because the original path is already occupied.");
                using(var input=File.OpenRead(held))Need(Packages.Hex(SHA256.HashData(input)[..16])==id,"Recovery found changed staged content.");
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                File.Move(held,original,false);
            }
            check();File.Delete(SyncPath(root,tx+"/plan.tmp"));File.Delete(SyncPath(root,tx+"/rights.tmp"));
            if(!committed)File.Delete(SyncPath(root,tx+".rights"));
            System.IO.Directory.Delete(folder,false);
        }
    }
    public static bool NeedsRecovery(string root){
        var path=SyncPath(root,"");return System.IO.Directory.Exists(path)&&System.IO.Directory.EnumerateDirectories(path).Any(p=>Guid.TryParseExact(Path.GetFileName(p),"N",out _));
    }
    public static void RecoverInstallIfNeeded(string root,Action check){
        check();if(!InstallStaging.Pending(root)&&!CompressedReplacement.Pending(root))return;
        using var guard=Lock(root);CompressedReplacement.Recover(root,check);new InstallStaging(root,check).Recover();
    }
    public static void RecoverInterrupted(string root,Action check){check();using var guard=Lock(root);Recover(root,check);}

    public static (int Ready,List<string> Errors) CreateImports(string root,List<Family> selection,KeySet keyset,CancellationToken token,Action check) {
        var errors=new List<string>();
        check();using var guard=Library.Lock(root);
        if(InstallStaging.Pending(root)||CompressedReplacement.Pending(root)||Library.NeedsRecovery(root))
            throw new IOException("Finish USB library recovery first.");
        var registered=selection.Any(g=>g.DirectFolder==null)?Library.Scan(root,keyset,token,readControls:false):null;
        var folders=new GameFolderWriter(root,p=>GameFolderMetadata.Read(p,keyset,token),token,check);
        int count=0;
        foreach(var game in selection){
            token.ThrowIfCancellationRequested();check();
            try{
                if(game.DirectFolder!=null)folders.ImportExisting(game);
                else {
                    if((game.Id>>56)!=1)throw new IOException("Switch library import supports retail-format game title IDs.");
                    var fresh=registered!.Games.SingleOrDefault(g=>g.Id==game.Id);
                    if(fresh==null || !fresh.Complete || !Library.Receipt(game).SequenceEqual(Library.Receipt(fresh)))
                        throw new IOException("The game changed or has missing files. Refresh the library first.");
                    CompressedReplacement.PostImport(root,CompressedReplacement.ImportTicket(fresh,fresh),check);
                }
                ++count;
            }catch(Exception ex)when(PackageInstallQueue.CanReport(ex)){check();errors.Add(game.Name+" · "+ex.Message);}
        }
        return (count,errors);
    }

    static void WriteRights(string path,byte[] receipt,SortedSet<string> rights)
    {
        if(rights.Count>4096)throw new InvalidDataException("Too many permissions in this game.");
        using(var data=new MemoryStream()){
            using(var writer=new BinaryWriter(data,Encoding.UTF8,true)){
                writer.Write("NPR1"u8);writer.Write(receipt.AsSpan(receipt.Length-32));writer.Write(rights.Count);
                foreach(var id in rights)writer.Write(Convert.FromHexString(id));
            }
            var body=data.ToArray();
            using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(body);output.Write(SHA256.HashData(body));output.Flush(true);
        }
    }

    public static DeleteResult Delete(string root,KeySet keys,Family selected,CancellationToken token,Action check)
    {
        check();using var guard=Lock(root);CompressedReplacement.Recover(root,check);Recover(root,check);
        var now=Scan(root,keys,token,readControls:false);
        if(now.DeletionWarning is {} warning)throw new InvalidDataException(warning);
        if(selected.DirectFolder!=null)return DeleteDirect(root,keys,selected,now,token,check);
        Need(!now.ReservedFamilies.Contains(selected.Id),"This game's metadata changed. Restore it before deleting the installed copy.");
        var game=now.Games.SingleOrDefault(g=>g.Id==selected.Id);
        Need(game!=null && (game.Id>>56)==1 && game.Complete && Receipt(game).SequenceEqual(Receipt(selected)),"This game changed or is outside the supported deletion format. Refresh the library before deleting.");
        var protectedIds=now.Games.Where(g=>g.Id!=selected.Id).SelectMany(g=>g.Members).SelectMany(AllIds).ToHashSet();
        protectedIds.UnionWith(now.ReservedContent);
        var all=game!.Members.SelectMany(AllIds).Distinct().Where(now.Files.ContainsKey).ToArray();
        var remove=all.Where(id=>!protectedIds.Contains(id)).ToArray();
        Need(!remove.Any(now.LinkedIds.Contains),"This selection contains Direct Play links. Use Switch Manager to unlink the game.");
        var tx=Guid.NewGuid().ToString("N");check();System.IO.Directory.CreateDirectory(SyncPath(root,tx));
        var plan=SyncPath(root,tx+"/plan.tmp");
        try{
            var receipt=Receipt(game);
            using(var output=new FileStream(plan,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(receipt);output.Flush(true);}
            var rights=new SortedSet<string>(StringComparer.Ordinal);
            foreach(var id in remove){
                token.ThrowIfCancellationRequested();check();
                using var input=File.OpenRead(ContentPath(root,id));using var storage=new StreamStorage(input,true);
                var header=new Nca(keys,storage).Header;
                if(header.HasRightsId)rights.Add(Packages.Hex(header.RightsId));
            }
            WriteRights(SyncPath(root,tx+"/rights.tmp"),receipt,rights);
            foreach(var id in remove){
                token.ThrowIfCancellationRequested();check();var original=ContentPath(root,id);
                Need(new FileInfo(original).Length==now.Files[id],"A USB content file changed.");
                File.Move(original,SyncPath(root,tx+"/"+id+".held"),false);
            }
            token.ThrowIfCancellationRequested();check();
            File.Move(SyncPath(root,tx+"/rights.tmp"),SyncPath(root,tx+".rights"),false);
            File.Move(plan,SyncPath(root,tx+".del"),false);
        }finally{check();Recover(root,check);}
        return new(remove.Length,remove.Sum(id=>now.Files[id]),all.Length-remove.Length,tx);
    }
}
