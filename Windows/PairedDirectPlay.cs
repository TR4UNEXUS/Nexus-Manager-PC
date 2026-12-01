using System.Net.Sockets;
using System.Security.Cryptography;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class PairedSwitch
{
    internal async Task SendDirect(string folder,string family,string name,Stream input,string digest,
        IProgress<UploadSample> progress,CancellationToken cancel)
    {
        string path=family+"/"+SwitchFolders.Part(folder)+"/"+digest+"/"+SwitchFolders.Part(name);
        await Call("DIRECTFILE","-",input.Length,path,async(tls,ct)=>{
            var reply=await Line(tls,ct,60);
            if(reply=="READY")await WifiInstallProgress.Copy(input,tls,progress,ct);
            else if(reply!="CHECKING")throw new IOException(DirectError(reply));
            reply=await Line(tls,ct,3600);
            if(reply!="OK")throw new IOException(DirectError(reply));
            return true;
        },cancel);
    }
    static string DirectError(string reply)=>reply switch{
        "SPACE"=>"The Switch USB drive needs more free space.",
        "CONFLICT"=>"A different file already uses this name on USB. Review the game folder before retrying.",
        "BUSY"=>"The Switch is busy with another transfer.",
        "HASH"=>"The transferred file failed its checksum. Retry the upload.",
        _=>"The Switch could not finish the Direct Play upload. Check the USB drive and reconnect."
    };
    internal async Task LinkDirect(string family,string folder,CancellationToken cancel)
    {
        var nonce=RandomKey(16);
        try{
            var ack=await Call("DIRECTLINK","-",0,family+"/"+SwitchFolders.Part(folder)+"/"+nonce,(tls,ct)=>Line(tls,ct),cancel);
            if(ack!="ACCEPTED")throw new InvalidDataException(DirectError(ack));
        }catch(Exception e)when(!cancel.IsCancellationRequested && e is (SocketException or EndOfStreamException or OperationCanceledException)){
            // Read the existing receipt if the acknowledgement was interrupted.
        }
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        wait.CancelAfter(TimeSpan.FromMinutes(30));
        int missed=0;
        while(true){
            await Task.Delay(800,wait.Token);
            string status;
            try{status=await Call("DIRECTSTATUS","-",0,nonce,(tls,ct)=>Line(tls,ct),wait.Token);missed=0;}
            catch(Exception e)when(e is IOException or SocketException or OperationCanceledException){
                if(!wait.IsCancellationRequested && ++missed<5)continue;
                throw new IOException("The Switch could not confirm the HOME link. Check HOME before retrying.",e);
            }
            if(status is "PENDING" or "WAIT")continue;
            if(status=="DONE")return;
            if(status=="DONE-RECONNECT")return;
            throw new IOException("Files are on USB. The Switch could not confirm the HOME link. "+status);
        }
    }
}

