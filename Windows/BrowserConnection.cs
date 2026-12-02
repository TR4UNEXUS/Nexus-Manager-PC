using System.Globalization;
using System.Security.Cryptography;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed record RemoteDirectory(string Volume,ulong Generation,string Path,List<RemoteFile> Items)
{
    public string Child(string name)=>(Path=="/"?"":Path)+"/"+SwitchFolders.Part(name);
}

internal sealed record BrowserDeleteReview(string Selection,string Fingerprint,string Address,bool Folder,long Files,long Folders,long Bytes)
{
    internal static BrowserDeleteReview Parse(RemoteDirectory parent,RemoteFile item,string reply){
        var fields=reply.TrimEnd('\n').Split('\t');
        static bool Number(string s,out long n)=>long.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out n);
        if(fields is not ["NXDEL1",var hash,var f,var d,var b] || hash.Length!=64 || !hash.All(char.IsAsciiHexDigit) ||
           !Number(f,out var files)||!Number(d,out var dirs)||!Number(b,out var bytes)||
           (item.Folder?dirs<1:files!=1||dirs!=0||bytes!=item.Size))
            throw new InvalidDataException("The Switch could not confirm the selected file or folder. Refresh the browser.");
        return new(Describe(parent,item),hash,parent.Volume+":"+parent.Child(item.Name),item.Folder,files,dirs,bytes);
    }
    internal static string Describe(RemoteDirectory parent,RemoteFile item)=>
        FormattableString.Invariant($"{parent.Volume}|{parent.Generation}|{(item.Folder?"D":"F")}|{item.Size}|{parent.Child(item.Name)}");
}
internal sealed partial class PairedSwitch : IBrowserStorage
{
    public async Task<RemoteDirectory> BrowseStorage(string volume,IEnumerable<string> parts,CancellationToken cancel){
        var path="/"+string.Join('/',parts.Select(SwitchFolders.Part));
        var payload=await Data(volume=="SD"?"BROWSESD":"BROWSEUSB",path,cancel);
        using var reader=new StringReader(payload);var header=reader.ReadLine()?.Split('\t');
        if(header is not ["NXDIR1",var g]||!ulong.TryParse(g,out var gen)||gen==0)throw new InvalidDataException("Refresh the storage browser.");
        List<RemoteFile> entries=[];
        while(reader.ReadLine() is {} line){
            if(line.Split('\t') is not [("D" or "F"),var len,var name]||!long.TryParse(len,out var n)||n<0)throw new InvalidDataException("Invalid folder listing.");
            entries.Add(new(SwitchFolders.Part(name),line[0]=='D',n));
        }
        return new(volume,gen,path,entries);
    }
    public async Task<BrowserDeleteReview> ReviewDeletion(RemoteDirectory parent,RemoteFile item,CancellationToken cancel){
        var reply=await Data("FILEREVIEW",BrowserDeleteReview.Describe(parent,item),cancel);
        return BrowserDeleteReview.Parse(parent,item,reply);
    }
    public Task DeleteReviewed(BrowserDeleteReview review,CancellationToken cancel)=>
        ApplyFolder("FILEREMOVE",review.Fingerprint+"|"+review.Selection,cancel);
    public Task PasteItem(RemoteDirectory src,RemoteFile item,bool cut,RemoteDirectory dest,CancellationToken cancel){
        string args=FormattableString.Invariant($"{(cut?"CUT":"COPY")}|{src.Volume}|{src.Generation}|{(item.Folder?"D":"F")}|{item.Size}|{src.Child(item.Name)}|{dest.Volume}|{dest.Generation}|{dest.Path}");
        return ApplyFolder("FILEPASTE",args,cancel);
    }
    async Task CreateBrowserDirectory(RemoteDirectory dest,string path,CancellationToken token){
        string args=FormattableString.Invariant($"{dest.Volume}|{dest.Generation}|{path}");
        string ack=await Call("FILEDIR","-",0,args,(tls,ct)=>Line(tls,ct),token);
        if(ack!="OK")throw new IOException($"Could not create {dest.Volume}:{path}. {ack}");
    }
    async Task UploadBrowserFile(RemoteDirectory dest,FileInfo entry,string path,IProgress<string> stage,IProgress<UploadSample>? progress,CancellationToken token,int index,int count){
        string prefix=FormattableString.Invariant($"{dest.Volume}|{dest.Generation}|");
        stage.Report("Uploading "+entry.Name);
        await using var source=File.OpenRead(entry.FullName);
        var sha=Convert.ToHexString(await SHA256.HashDataAsync(source,token)).ToLowerInvariant();source.Position=0;
        await Call("FILEPUT",await QueueArgument("-",index,count,token),source.Length,prefix+sha+"|"+path,async(tls,ct)=>{
            var ack=await Line(tls,ct,60);
            if(ack!="READY")throw new IOException(ack=="EXISTS"?"A file already exists there.":"Could not start the upload. "+ack);
            await WifiInstallProgress.Copy(source,tls,progress,ct);
            var result=await Line(tls,ct,1800);if(result!="OK")throw new IOException("The Switch could not verify and save this file. "+result);
            return true;
        },token);
    }
    internal async Task<string> UploadNroFolder(string volume,string local,IProgress<string> stage,CancellationToken token){
        var tree=SwitchFolders.NroUploadTree(local);
        var root=(DirectoryInfo)tree[0];
        var device=await BrowseStorage(volume,[],token);
        var switchDir=device.Items.Find(f=>f.Name.Equals("switch",StringComparison.OrdinalIgnoreCase));
        if(switchDir is {Folder:false})throw new IOException("A file occupies the switch folder on this drive.");
        string folderName=switchDir?.Name??"switch";
        if(switchDir==null)await CreateBrowserDirectory(device,device.Child(folderName),token);
        var apps=await BrowseStorage(volume,[folderName],token);
        if(apps.Generation!=device.Generation)throw new IOException("The drive changed. Reopen the browser.");
        string target=apps.Child(root.Name);
        if(apps.Items.Any(i=>i.Name.Equals(root.Name,StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"{volume}:{target} already exists. Review its contents before sending the folder again.");
        int fileIndex=0,fileCount=tree.Count(entry=>entry is FileInfo);
        foreach(var entry in tree){
            token.ThrowIfCancellationRequested();
            if((entry.Attributes & FileAttributes.ReparsePoint)!=0)throw new IOException("A linked file or folder was found in the NRO folder.");
            string relative=Path.GetRelativePath(root.FullName,entry.FullName);
            string path=relative=="."?target:target+"/"+string.Join('/',relative.Split(Path.DirectorySeparatorChar).Select(SwitchFolders.Part));
            if(entry is DirectoryInfo)await CreateBrowserDirectory(apps,path,token);
            else await UploadBrowserFile(apps,(FileInfo)entry,path,stage,null,token,++fileIndex,fileCount);
        }
        return volume+":"+target;
    }
    internal async Task UploadBrowser(RemoteDirectory dest,IEnumerable<string> input,IProgress<string> stage,IProgress<UploadSample>? progress,CancellationToken token){
        var errors=new List<string>();
        var files=new List<(FileInfo Entry,string Path)>();
        var work=new Stack<(FileSystemInfo Entry,string Path)>();
        foreach(var path in input.Reverse()){
            FileSystemInfo e=Directory.Exists(path)?new DirectoryInfo(path):new FileInfo(path);
            work.Push((e,dest.Child(e.Name)));
        }
        while(work.TryPop(out var next)){
            token.ThrowIfCancellationRequested();
            var (entry,path)=next;
            try{
                if((entry.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked files and folders cannot be uploaded.");
                if(entry is DirectoryInfo dir){
                    await CreateBrowserDirectory(dest,path,token);
                    foreach(var file in dir.GetFileSystemInfos().OrderByDescending(x=>x.Name,StringComparer.Ordinal))
                        work.Push((file,path+"/"+SwitchFolders.Part(file.Name)));
                    continue;
                }
                files.Add(((FileInfo)entry,path));
            }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){errors.Add(path+" — "+e.Message);}
        }
        for(int index=0;index<files.Count;index++){
            token.ThrowIfCancellationRequested();
            var (entry,path)=files[index];
            try{await UploadBrowserFile(dest,entry,path,stage,progress,token,index+1,files.Count);}
            catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){errors.Add(path+" - "+e.Message);}
        }
        if(errors.Count!=0)throw new IOException(string.Join(Environment.NewLine,errors.Take(25))+(errors.Count>25?$"\n{errors.Count-25} more failures.":""));
    }
}

