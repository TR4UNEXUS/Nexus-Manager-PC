using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed record GameSave(string Key,string Title,string Name,string User,long Bytes);
internal sealed record SaveFileEntry(string Path,long Bytes);
internal sealed record SaveFileListing(List<SaveFileEntry> Files,long Used)
{
    public string Summary => $"{Files.Count:N0} {(Files.Count==1?"file":"files")} · {Used:N0} bytes used";

    internal static async Task<SaveFileListing> Read(string key,Func<int,Task<string>> fetch,CancellationToken token)
    {
        const int pageSize=128;
        var files=new List<SaveFileEntry>();
        var utf8=new UTF8Encoding(false,true);
        int count=0;long used=0,sum=0;
        for(int page=0;page==0 || files.Count<count;page++){
            token.ThrowIfCancellationRequested();
            using var reader=new StringReader(await fetch(page));
            var h=reader.ReadLine()?.Split('\t');
            if(h is not ["NXSAVEFILES1",var target,var n,var bytes,var part] || target!=key ||
                !int.TryParse(n,NumberStyles.None,CultureInfo.InvariantCulture,out var expected)||expected>32768||
                !long.TryParse(bytes,NumberStyles.None,CultureInfo.InvariantCulture,out var total)||total>(1L<<40)||
                part!=page.ToString(CultureInfo.InvariantCulture)||(page!=0&&(expected!=count||total!=used)))
                throw new InvalidDataException("The save listing changed. Open it again.");
            count=expected;used=total;
            int end=Math.Min(count,files.Count+pageSize);
            while(files.Count<end){
                var fields=reader.ReadLine()?.Split('\t');
                if(fields is not [var length,var hex] || !long.TryParse(length,NumberStyles.None,CultureInfo.InvariantCulture,out var size)
                    || size>used-sum || hex.Length is <4 or >8192)
                    throw new InvalidDataException("Incomplete save file listing.");
                string path;
                try{path=utf8.GetString(Convert.FromHexString(hex));}
                catch(Exception ex)when(ex is FormatException or DecoderFallbackException){throw new InvalidDataException("Invalid filename in save listing.",ex);}
                if(!path.StartsWith('/')||path.Length==1)throw new InvalidDataException("Invalid save path.");
                files.Add(new(string.Concat(path.Select(c=>char.IsControl(c)?'�':c)),size));
                sum+=size;
            }
            if(reader.ReadLine()!=null)throw new InvalidDataException("Unexpected entries in save listing.");
        }
        if(sum!=used)throw new InvalidDataException("The save file sizes do not match the total. Refresh the listing.");
        return new(files,used);
    }
}
internal sealed record SaveCopy(string Key,string Label,string Folder);
internal sealed partial class PairedSwitch
{
    async Task<string> SaveJob(string verb,string args,CancellationToken token,string? nonce=null)
    {
        nonce??=RandomKey(16);
        var ack=await Call(verb,"-",0,nonce+args,(tls,ct)=>Line(tls,ct),token);
        if(ack!="ACCEPTED")throw new IOException(ack=="BUSY"?"The Switch is busy. Try again after the current task.":"Reconnect and open Saves again.");
        await WaitForFolder(verb,nonce,token);
        return await Data("SAVERESULT",nonce,token);
    }

    internal Task<SaveFileListing> InspectSave(GameSave save,CancellationToken token){
        string nonce=RandomKey(16);
        return SaveFileListing.Read(save.Key,page=>page==0?SaveJob("SAVEFILES","|"+save.Key,token,nonce):
            Data("SAVERESULT",nonce+"/"+page.ToString(CultureInfo.InvariantCulture),token),token);
    }
    internal async Task<List<GameSave>> GameSaves(CancellationToken token)
    {
        var lines=(await SaveJob("SAVESCAN","",token)).Split('\n',StringSplitOptions.RemoveEmptyEntries);
        if(lines.FirstOrDefault()!="NXSAVES1")throw new InvalidDataException("Could not read the save list.");
        var rows=new List<GameSave>();
        foreach(var line in lines.Skip(1)){
            var f=line.Split('\t');
            if(f.Length!=4||!Regex.IsMatch(f[0],@"\A[0-9A-F]{16}-[0-9A-F]{16}-[0-9A-F]{32}-[0-9]+-[0-9]+\z")||
                !long.TryParse(f[3],NumberStyles.None,CultureInfo.InvariantCulture,out long bytes))throw new InvalidDataException("Invalid game save.");
            var id=f[0][..16];string name=f[1];
            if(name=="Game "+id && GameCatalog.Get(Convert.ToUInt64(id,16)) is {Length:>0} hit && !string.IsNullOrWhiteSpace(hit[0]))name=hit[0];
            rows.Add(new(f[0],id.ToLowerInvariant(),name,f[2],bytes));
        }
        return rows.OrderBy(s=>s.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(s=>s.User).ToList();
    }
    internal async Task<List<SaveCopy>> SaveCopies(GameSave row,CancellationToken token)
    {
        var lines=(await SaveJob("SAVEOPTIONS","|"+row.Key,token)).Split('\n',StringSplitOptions.RemoveEmptyEntries);
        if(lines.FirstOrDefault()!="NXBACKUPS1")throw new InvalidDataException("Could not read the backup list.");
        return lines.Skip(1).Select(l=>{
            var f=l.Split('\t');
            if(f.Length!=3||f[0].Length!=64||!f[0].All(char.IsAsciiHexDigit))throw new InvalidDataException("Invalid backup listing.");
            return new SaveCopy(f[0],f[1],SwitchFolders.Part(f[2]));
        }).OrderByDescending(c=>c.Label,StringComparer.Ordinal).ToList();
    }
    internal Task<string> RestoreCopy(GameSave row,SaveCopy copy,CancellationToken token)=>
        SaveJob("SAVERESTORE","|"+row.Key+"|"+copy.Key,token);

    internal async Task<string> BackUpToComputer(GameSave row,string parent,CancellationToken token)
    {
        var name=SwitchFolders.Part(await SaveJob("SAVEBACK","|"+row.Key,token));
        var partial=Path.Combine(parent,".nexus-save-"+Guid.NewGuid().ToString("N")+".partial");
        // The manifest carries the save identity, so the folder can have a readable name.
        var label=new StringBuilder();
        foreach(var rune in (row.Name+" - "+row.User).EnumerateRunes()){
            if(label.Length+rune.Utf16SequenceLength>76)break;
            label.Append(rune.Value<32 || "<>:\"/\\|?*".Contains(rune.ToString(),StringComparison.Ordinal)?"_":rune.ToString());
        }
        var final=Path.Combine(parent,"Save - "+label.ToString().Trim()+" - "+LocalPart(name));
        Directory.CreateDirectory(partial);
        var pending=new Stack<(string Remote,string Local)>();pending.Push((name,partial));
        try{
            int entries=0;
            var downloads=new List<(string Remote,string Local,long Size)>();
            while(pending.TryPop(out var dir)){
                var text=await Data("SAVEDIR",dir.Remote,token);
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var line in text.Split('\n',StringSplitOptions.RemoveEmptyEntries)){
                    var f=line.Split('\t');
                    if(f.Length!=3||!long.TryParse(f[1],NumberStyles.None,CultureInfo.InvariantCulture,out long size)||!seen.Add(f[2])||++entries>32772)throw new InvalidDataException("Invalid backup directory.");
                    var part=LocalPart(f[2]);var remote=dir.Remote+"/"+part;var local=Path.Combine(dir.Local,part);
                    if(f[0]=="D"){Directory.CreateDirectory(local);pending.Push((remote,local));continue;}
                    if(f[0]!="F")throw new InvalidDataException("Invalid backup file.");
                    downloads.Add((remote,local,size));
                }
            }
            for(int i=0;i<downloads.Count;i++){
                var (remote,local,size)=downloads[i];
                await Call("SAVEGET",await QueueArgument("-",i+1,downloads.Count,token),0,remote,async(tls,ct)=>{
                    if(await Line(tls,ct)!="DATA "+size.ToString(CultureInfo.InvariantCulture))throw new IOException("The backup file changed. Try again.");
                    await using var dst=new FileStream(local,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                    byte[] buf=new byte[65536];long remaining=size;
                    while(remaining>0){int n=await tls.ReadAsync(buf.AsMemory(0,(int)Math.Min(buf.Length,remaining)),ct);if(n==0)throw new EndOfStreamException();await dst.WriteAsync(buf.AsMemory(0,n),ct);remaining-=n;}
                    return true;
                },token);
            }
            await CheckSaveFolder(partial,row,token);
            Directory.Move(partial,final);
            return final;
        } finally { if(Directory.Exists(partial))Directory.Delete(partial,true); }
    }
    static string LocalPart(string name){
        SwitchFolders.Part(name);
        if(name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.EndsWith('.')||name.EndsWith(' ')||Regex.IsMatch(name,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))throw new InvalidDataException("This backup has a filename that cannot be copied to the computer.");
        return name;
    }
    static List<FileSystemInfo> SaveTree(DirectoryInfo root){
        var entries=new List<FileSystemInfo>();var pending=new Queue<DirectoryInfo>();pending.Enqueue(root);
        while(pending.TryDequeue(out var dir)){
            if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked folders cannot be imported.");
            foreach(var item in dir.EnumerateFileSystemInfos()){
                LocalPart(item.Name);
                if((item.Attributes&FileAttributes.ReparsePoint)!=0||entries.Count>=32772)throw new InvalidDataException("Invalid backup contents.");
                entries.Add(item);if(item is DirectoryInfo d)pending.Enqueue(d);
            }
        }
        return entries;
    }
    internal static async Task<List<FileSystemInfo>> CheckSaveFolder(string path,GameSave row,CancellationToken token){
        var entries=await Task.Run(()=>SaveTree(new DirectoryInfo(path)),token);
        var info=new FileInfo(Path.Combine(path,"backup.txt"));
        if(!info.Exists||info.Length>32*1024*1024||!Directory.Exists(Path.Combine(path,"data")))throw new InvalidDataException("Choose the complete Nexus backup folder containing backup.txt and data.");
        var lines=await File.ReadAllLinesAsync(info.FullName,token);
        if(lines.FirstOrDefault()!="NEXUS-SAVE-BACKUP 2")throw new InvalidDataException("This backup format is not supported.");
        var fields=new Dictionary<string,string>();
        var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var line in lines.Skip(1)){
            int i=line.IndexOf('=');if(i<1)throw new InvalidDataException("Invalid save manifest.");
            string k=line[..i],v=line[(i+1)..];
            if(k=="sha256"){if(v.Length<66||v[64]!=' '||!hashes.TryAdd(v[65..],v[..64]))throw new InvalidDataException("Invalid file checksum.");}
            else if(!fields.TryAdd(k,v))throw new InvalidDataException("Duplicate save detail.");
        }
        var key=string.Join("-",new[]{"application","save","user","type","index"}.Select(k=>fields.GetValueOrDefault(k,"")));
        if(key!=row.Key)throw new InvalidDataException("This backup belongs to a different game or Switch user.");
        int count=0;long total=0;
        foreach(var item in entries){
            token.ThrowIfCancellationRequested();
            string rel=Path.GetRelativePath(path,item.FullName).Replace(Path.DirectorySeparatorChar,'/');
            if(rel=="backup.txt"||rel=="data")continue;
            if(!rel.StartsWith("data/",StringComparison.Ordinal))throw new InvalidDataException("Unexpected file outside the save data folder.");
            count++;if(item is not FileInfo f)continue;
            if(!hashes.Remove(rel[5..],out var h))throw new InvalidDataException("An unexpected file was found in the backup.");
            using var stream=f.OpenRead();
            if(!Convert.ToHexString(await SHA256.HashDataAsync(stream,token)).Equals(h,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Backup checksum failed for "+rel);
            total=checked(total+stream.Length);
        }
        if(hashes.Count!=0||fields.GetValueOrDefault("entries")!=count.ToString(CultureInfo.InvariantCulture)||fields.GetValueOrDefault("bytes")!=total.ToString(CultureInfo.InvariantCulture))throw new InvalidDataException("The backup is incomplete.");
        return entries;
    }
    internal async Task<string> RestoreFromComputer(GameSave row,string folder,CancellationToken token){
        var entries=await CheckSaveFolder(folder,row,token);
        string name="pc-"+RandomKey(16);
        async Task Mk(string path){if(await Call("SAVEMK","-",0,path,(tls,ct)=>Line(tls,ct),token)!="OK")throw new IOException("The Switch could not create the backup folder.");}
        await Mk(name);
        int fileIndex=0,fileCount=entries.Count(item=>item is FileInfo);
        foreach(var item in entries.OrderBy(x=>x.FullName==Path.Combine(folder,"backup.txt")?1:0)){
            token.ThrowIfCancellationRequested();
            var remote=name+"/"+Path.GetRelativePath(folder,item.FullName).Replace(Path.DirectorySeparatorChar,'/');
            if(item is DirectoryInfo){await Mk(remote);continue;}
            await using var src=((FileInfo)item).OpenRead();
            await Call("SAVEPUT",await QueueArgument("-",++fileIndex,fileCount,token),src.Length,remote,async(tls,ct)=>{
                if(await Line(tls,ct)!="READY")throw new IOException("The Switch could not receive the backup.");
                await src.CopyToAsync(tls,65536,ct);
                if(await Line(tls,ct,1800)!="OK")throw new IOException("The backup file did not finish uploading.");
                return true;
            },token);
        }
        var copies=await SaveCopies(row,token);
        var copy=copies.SingleOrDefault(c=>c.Folder==name)??throw new IOException("The Switch could not verify this backup for the selected save.");
        return await RestoreCopy(row,copy,token);
    }
}
