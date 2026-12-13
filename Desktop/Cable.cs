using System.Diagnostics;
using System.Text;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class MainWindow
{
    async Task OpenCable()=>await ReadRemote(new Cable());
}
internal sealed class Cable : ISwitchConnection
{
    static Task<string> Call(params string[] args) => Call(null, args);

    static async Task<string> Call(IProgress<UploadSample>? meter, string[] args)
    {
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"nexus-mtp")){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in args)info.ArgumentList.Add(arg);
        using var p=Process.Start(info)??throw new IOException("Could not open USB cable support.");
        var error=p.StandardError.ReadToEndAsync();
        var result = new StringBuilder();
        var clock = Stopwatch.StartNew();
        TimeSpan previous = TimeSpan.Zero;
        long previousBytes = 0;
        while (await p.StandardOutput.ReadLineAsync().ConfigureAwait(false) is string line)
        {
            if (args[0] != "put") { result.AppendLine(line); continue; }
            if (meter == null || !long.TryParse(line, out long sent) || sent < previousBytes) continue;
            var elapsed = clock.Elapsed;
            if ((elapsed - previous).TotalMilliseconds < 300) continue;
            meter.Report(new(sent, (sent - previousBytes) / (elapsed - previous).TotalSeconds));
            previous = elapsed;
            previousBytes = sent;
        }
        await Task.WhenAll(error,p.WaitForExitAsync()).ConfigureAwait(false);
        if(p.ExitCode!=0)throw new IOException("USB cable: "+(await error).Trim());
        if (meter != null && args[0] == "put") meter.Report(new(new FileInfo(args[3]).Length, 0));
        return result.ToString();
    }
    public async Task<string> Library(string file="library.tsv")
    {
        var temp=Directory.CreateTempSubdirectory("nexus-cable-");var local=Path.Combine(temp.FullName,"library");
        try{
            await Call("get",SwitchFolders.Library,SwitchFolders.Part(file),local);
            if(new FileInfo(local).Length>ConsoleLibrary.Limit)throw new IOException("Switch library exceeds the supported size.");
            return SwitchLibraryText.DecodeFile(file, await File.ReadAllBytesAsync(local));
        }finally{File.Delete(local);temp.Delete();}
    }
    public async Task<List<RemoteFile>> Browse(string[] path)
    {
        string result=await Call("list",SwitchFolders.Browser,string.Join("/",path.Select(SwitchFolders.Part)));List<RemoteFile> files=[];
        foreach(var line in result.Split('\n',StringSplitOptions.RemoveEmptyEntries)){
            string[] f=line.Split('\t');if(f.Length!=3||!long.TryParse(f[1],out long size))continue;
            files.Add(new(SwitchFolders.Part(f[2]),f[0]=="D",size));
        }
        return files;
    }
    public async Task Upload(string volume,string source,bool directory,IProgress<string> progress,IProgress<UploadSample>? bytes=null,int fileIndex=1,int fileCount=1)
    {
        var parent=Path.GetDirectoryName(Path.GetFullPath(source))!;
        foreach(var f in directory?SwitchFolders.PortTree(source):new List<FileSystemInfo>{new FileInfo(source)}){
            var relative=string.Join("/",Path.GetRelativePath(parent,f.FullName).Split(Path.DirectorySeparatorChar).Select(SwitchFolders.Part));
            progress.Report("Sending "+relative);await Call(bytes, [f is DirectoryInfo?"mkdir":"put",volume,relative,f.FullName]);
        }
        if(directory){
            var local=Path.GetTempFileName();try{await File.WriteAllBytesAsync(local,SwitchFolders.ReadyBytes);await Call("put",volume,SwitchFolders.Part(Path.GetFileName(source))+"/"+SwitchFolders.PortMarker,local);}
            finally{File.Delete(local);}
        }
    }
}
