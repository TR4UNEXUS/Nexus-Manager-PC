using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed record RemoteFile(string Name,bool Folder,long Size);
internal interface ISwitchConnection
{
    Task<string> Library(string file="library.tsv");
    Task<List<RemoteFile>> Browse(string[] path);
    Task Upload(string volume,string source,bool directory,IProgress<string> progress,IProgress<UploadSample>? bytes=null,int fileIndex=1,int fileCount=1);
}
internal static class SwitchFolders
{
    public const string Library="Nexus Library",Browser="Nexus USB Browser",Requests="Nexus Requests",UsbPorts="Nexus Ports USB",SdPorts="Nexus Ports SD",Install="2 - Install to USB";
    public static string Part(string value){
        if(value.Length is 0 or >240||value is "." or ".."||value.EndsWith('.')||value.EndsWith(' ')||value.Any(c=>c<32||"\\/:*?\"<>|".Contains(c)))
            throw new InvalidDataException("Unsupported filename: "+value);
        return value;
    }
    public const string PortMarker="NexusPort.ready";
    public static readonly byte[] ReadyBytes="NXPORT1\r\n"u8.ToArray();
    public static List<FileSystemInfo> NroUploadTree(string local){
        // Publish launchable files only after their data folders and assets have arrived.
        return PortTree(local).OrderBy(e=>e is FileInfo && e.Extension.Equals(".nro",StringComparison.OrdinalIgnoreCase)).ToList();
    }
    public static async Task<string> SendNro(ISwitchConnection link,bool pairedBrowsers,bool usb,string local,IProgress<string> stage,CancellationToken token){
        string drive=usb?"USB":"SD";
        if(link is PairedSwitch paired && pairedBrowsers)return await paired.UploadNroFolder(drive,local,stage,token);
        await link.Upload(usb?UsbPorts:SdPorts,local,true,stage);
        return drive+":/switch/PC Ports/"+new DirectoryInfo(local).Name;
    }
    public static List<FileSystemInfo> PortTree(string source){
        var root=new DirectoryInfo(source);var list=new List<FileSystemInfo>();var pending=new Stack<DirectoryInfo>();pending.Push(root);
        string name=root.Name;
        if(name.Equals("switch",StringComparison.OrdinalIgnoreCase)||name.Equals("PC Ports",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Select the app’s own folder inside switch, such as recvx.");
        while(pending.TryPop(out var dir)){
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("Linked folders cannot be copied as ports.");
            Part(dir.Name);list.Add(dir);
            foreach(var item in dir.EnumerateFileSystemInfos()){
                Part(item.Name);
                if(item.Name.Equals(PortMarker,StringComparison.OrdinalIgnoreCase))throw new IOException("Select the original port folder without the Nexus transfer marker.");
                if(list.Count+pending.Count>=16384)throw new IOException("The port exceeds the Switch file limit.");
                if(item.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("A linked file or folder was found in the port.");
                if(item is DirectoryInfo child)pending.Push(child);else list.Add(item);
            }
        }
        if(!list.OfType<FileInfo>().Any(f=>f.DirectoryName==root.FullName&&f.Extension.Equals(".nro",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Pick the port folder containing its NRO.");
        return list;
    }
}
internal sealed class SwitchFtp : ISwitchConnection
{
    readonly Uri server;
    public SwitchFtp(string address){
        address=address.Trim();
        if(!Uri.TryCreate(address.Contains("://")?address:"ftp://"+address,UriKind.Absolute,out var uri)||
           uri.Scheme!="ftp"||uri.AbsolutePath!="/"||uri.UserInfo!=""||!string.IsNullOrEmpty(uri.Query)||uri.Fragment!="")
            throw new ArgumentException("Enter the FTP address shown on the Switch, including the port.");
        server=uri.IsDefaultPort&&!address.EndsWith(":21")?new UriBuilder(uri){Port=5000}.Uri:uri;
    }
    FtpWebRequest Command(string volume,IEnumerable<string> path,string method){
        var tail=string.Join("/",path.Select(s=>Uri.EscapeDataString(SwitchFolders.Part(s))));
        var uri=new Uri(server,"./"+Uri.EscapeDataString(volume)+":/"+tail);
#pragma warning disable SYSLIB0014
        var request=(FtpWebRequest)WebRequest.Create(uri);
#pragma warning restore SYSLIB0014
        request.Method=method;request.UseBinary=true;request.KeepAlive=false;request.Proxy=null;
        request.Credentials=new NetworkCredential("anonymous","nexus@localhost");request.ReadWriteTimeout=120000;
        return request;
    }
    public async Task<string> Library(string file="library.tsv"){
        var r=Command(SwitchFolders.Library,[file],WebRequestMethods.Ftp.DownloadFile);
        using var response=await r.GetResponseAsync();using var input=response.GetResponseStream();
        using var output=new MemoryStream();var buffer=new byte[32768];int count;
        while((count=await input.ReadAsync(buffer))>0){
            if(output.Length+count>ConsoleLibrary.Limit)throw new InvalidDataException("Switch library is too large.");
            output.Write(buffer,0,count);
        }
        return new UTF8Encoding(false,true).GetString(output.ToArray());
    }
    public async Task<List<RemoteFile>> Browse(string[] path){
        var r=Command(SwitchFolders.Browser,path,WebRequestMethods.Ftp.ListDirectoryDetails);
        using var response=await r.GetResponseAsync();using var reader=new StreamReader(response.GetResponseStream(),Encoding.UTF8);
        var result=new List<RemoteFile>();
        while(await reader.ReadLineAsync() is {} line){
            var fields=line.Split(' ',9,StringSplitOptions.RemoveEmptyEntries);
            if(fields.Length!=9||fields[0].Length==0||!long.TryParse(fields[4],out var size))continue;
            if(fields[8] is "." or "..")continue;
            result.Add(new(fields[8],fields[0][0]=='d',size));
        }
        return result;
    }
    public async Task Upload(string volume,string source,bool directory,IProgress<string> progress,IProgress<UploadSample>? bytes=null,int fileIndex=1,int fileCount=1){
        var files=directory?SwitchFolders.PortTree(source):new List<FileSystemInfo>{new FileInfo(source)};
        var parent=Path.GetDirectoryName(Path.GetFullPath(source))!;
        foreach(var item in files){
            var path=Path.GetRelativePath(parent,item.FullName).Split(Path.DirectorySeparatorChar);
            progress.Report("Sending "+string.Join("/",path));
            if(item is DirectoryInfo){
                var mkdir=Command(volume,path,WebRequestMethods.Ftp.MakeDirectory);using var result=await mkdir.GetResponseAsync();continue;
            }
            var request=Command(volume,path,WebRequestMethods.Ftp.UploadFile);
            using var input=File.OpenRead(item.FullName);request.ContentLength=input.Length;
            using(var output=await request.GetRequestStreamAsync())await WifiInstallProgress.Copy(input,output,bytes,CancellationToken.None);
            using var response=await request.GetResponseAsync();
        }
        if(directory){
            var marker=Command(volume,[Path.GetFileName(source),SwitchFolders.PortMarker],WebRequestMethods.Ftp.UploadFile);
            marker.ContentLength=SwitchFolders.ReadyBytes.Length;
            using(var output=await marker.GetRequestStreamAsync())await output.WriteAsync(SwitchFolders.ReadyBytes);
            using var done=await marker.GetResponseAsync();
        }
    }
}
