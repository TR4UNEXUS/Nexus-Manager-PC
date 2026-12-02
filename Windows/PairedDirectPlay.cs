using System.Net.Sockets;
using System.Security.Cryptography;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class PairedSwitch
{
    internal async Task SendDirect(string folder,string family,string name,Stream input,string digest,
        IProgress<UploadSample> progress,CancellationToken cancel,Action checkingExisting,int fileIndex=1,int fileCount=1)
    {
        string path=family+"/"+SwitchFolders.Part(folder)+"/"+digest+"/"+SwitchFolders.Part(name);
        await SendFile("DIRECTFILE",path,input,progress,cancel,checkingExisting,fileIndex,fileCount);
    }
    async Task SendFile(string verb,string path,Stream input,IProgress<UploadSample>? progress,CancellationToken cancel,Action? checkingExisting=null,int fileIndex=1,int fileCount=1)
    {
        await Call(verb,await QueueArgument("-",fileIndex,fileCount,cancel),input.Length,path,async(tls,ct)=>{
            var reply=await Line(tls,ct,60);
            if(reply=="READY") {
                progress?.Report(new(0,0));
                await WifiInstallProgress.Copy(input,tls,progress,ct);
            }else if(reply=="CHECKING")checkingExisting?.Invoke();
            else throw new IOException(DirectError(reply));
            reply=await Line(tls,ct,3600);
            if(reply!="OK")throw new IOException(DirectError(reply));
            return true;
        },cancel);
    }
    internal async Task<string> ExportLibrary(ConsoleLibrary snapshot,CancellationToken token)
    {
        if(!snapshot.SharedUsbAvailable)throw new IOException("Connect the shared USB drive and use Switch Manager 0.2.64 or later.");
        var bytes=SharedUsb.Index(snapshot);
        var digest=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        string name=DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture)+"-"+digest[..8]+".nxi";
        using var stream=new MemoryStream(bytes,false);
        await SendFile("INDEXFILE",digest+"/"+name,stream,null,token);
        return "/NexusLibrary/"+name;
    }
    internal async Task SendMod(SharedUsb.Mod mod,IProgress<string> stage,CancellationToken token,int firstFile,int totalFiles)
    {
        string root=mod.TitleId+"/"+mod.Bundle+"/";
        for(int i=0;i<mod.Files.Count;i++){
            var file=mod.Files[i];
            using var source=File.OpenRead(file.Local);
            if(source.Length!=file.Size)throw new IOException("Mod file changed. Select the folder again.");
            stage.Report($"Sending {i+1} of {mod.Files.Count} Â· {file.Relative}");
            await SendFile("MODFILE",root+file.Hash+"/"+file.Relative,source,null,token,fileIndex:firstFile+i,fileCount:totalFiles);
        }
        stage.Report("Registering the mod on the Switchâ€¦");
        await ApplyFolder("MODAPPLY",root,token);
    }
    static string DirectError(string reply)=>reply switch{
        "TITLE"=>"This game is absent from the connected Switch library. Reconnect and check the game title ID.",
        "SPACE"=>"The Switch USB drive needs more free space.",
        "CONFLICT"=>"A different file already uses this name on USB. Review the game folder before retrying.",
        "BUSY"=>"The Switch is busy with another transfer.",
        "HASH"=>"The transferred file failed its checksum. Retry the upload.",
        _=>"The Switch could not finish the Direct Play upload. Check the USB drive and reconnect."
    };
    internal async Task LinkDirect(string family,string folder,CancellationToken cancel)
    {
        await ApplyFolder("DIRECTLINK",family+"/"+SwitchFolders.Part(folder)+"/",cancel);
    }
    async Task ApplyFolder(string verb,string path,CancellationToken cancel)
    {
        var nonce=RandomKey(16);
        try{
            var ack=await Call(verb,"-",0,verb is "FILEPASTE" or "FILEREMOVE"?nonce+"|"+path:path+nonce,(tls,ct)=>Line(tls,ct),cancel);
            if(ack!="ACCEPTED")throw new InvalidDataException(verb=="FILEREMOVE"?"The Switch declined the deletion. Refresh the folder and try again.":verb=="FILEPASTE"?"The Switch declined this paste. Refresh the source and destination.":verb=="MODREMOVE"?"The Switch declined this mod deletion. Refresh Mods and try again.":DirectError(ack));
        }catch(Exception e)when(!cancel.IsCancellationRequested && e is (SocketException or EndOfStreamException or OperationCanceledException)){
            // Read the existing receipt if the acknowledgement was interrupted.
        }
        await WaitForFolder(verb,nonce,cancel);
    }
    async Task WaitForFolder(string verb,string nonce,CancellationToken cancel){
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        wait.CancelAfter(verb is "FILEPASTE" or "FILEREMOVE" or "CLEANSCAN" or "CLEANAPPLY" or "SAVEBACK" or "SAVERESTORE"?TimeSpan.FromHours(12):TimeSpan.FromMinutes(30));
        int missed=0;
        while(true){
            await Task.Delay(800,wait.Token);
            string status;
            try{status=await Call("DIRECTSTATUS","-",0,nonce,(tls,ct)=>Line(tls,ct),wait.Token);missed=0;}
            catch(Exception e)when(e is IOException or SocketException or OperationCanceledException){
                if(!wait.IsCancellationRequested && ++missed<5)continue;
                throw new IOException(verb=="MODREMOVE"?"The connection was interrupted. Refresh Mods to check what remains.":"The Switch could not confirm the operation. Reconnect before retrying.",e);
            }
            if(status is "PENDING" or "WAIT")continue;
            if(status=="DONE")return;
            if(status=="DONE-RECONNECT")return;
            if(verb.StartsWith("SAVE",StringComparison.Ordinal))throw new IOException("The Switch could not complete the save operation. Check its screen for details. "+status);
            if(verb is "CLEANSCAN" or "CLEANAPPLY")throw new IOException("The Switch could not confirm cleanup. Scan again to see what remains. "+status);
            throw new IOException(verb=="FILEREMOVE"?"Deletion stopped. Refresh the folder to see what remains. "+status:verb=="FILEPASTE"?"Paste stopped. Check the Switch for details and refresh the folder. "+status:verb=="MODREMOVE"?"Mod deletion stopped. Check the message on your Switch, then refresh Mods. "+status:verb=="MODAPPLY"?"The Switch could not register this mod. Check the message on the console. "+status:"Files are on USB. The Switch could not confirm the HOME link. "+status);
        }
    }
}

