using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed record WifiSwitch(IPAddress Address,string Fingerprint)
{
    public override string ToString()=>"Switch "+Fingerprint[..8];
}
internal sealed partial class PairedSwitch(WifiSwitch device,string token) : ISwitchConnection
{
    internal const int Port=48732;
    public WifiSwitch Device=>device;
    internal static bool Hex(string value,int size)=>value.Length==size&&value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static string RandomKey(int count)=>Convert.ToHexString(RandomNumberGenerator.GetBytes(count)).ToLowerInvariant();
    internal static async Task<List<WifiSwitch>> Discover(IPAddress? previous,CancellationToken cancel){
        using var udp=new UdpClient(AddressFamily.InterNetwork){EnableBroadcast=true};
        udp.Client.Bind(new IPEndPoint(IPAddress.Any,0));
        var targets=new HashSet<IPAddress>{IPAddress.Broadcast};if(previous!=null)targets.Add(previous);
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)){
            foreach(var local in nic.GetIPProperties().UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork)){
                var bytes=local.Address.GetAddressBytes();var mask=local.IPv4Mask.GetAddressBytes();
                for(int i=0;i<4;i++)bytes[i]|=(byte)~mask[i];targets.Add(new IPAddress(bytes));
            }
        }
        string nonce=RandomKey(16);var query=Encoding.ASCII.GetBytes("NXDISC1 "+nonce);
        foreach(var ip in targets){try{await udp.SendAsync(query,new IPEndPoint(ip,Port),cancel);}catch(SocketException){}}
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);timeout.CancelAfter(1050);
        var found=new Dictionary<string,WifiSwitch>();
        try{while(found.Count<16){
            var reply=await udp.ReceiveAsync(timeout.Token);if(reply.Buffer.Length>128||reply.RemoteEndPoint.Port!=Port)continue;
            var f=Encoding.ASCII.GetString(reply.Buffer).Split(' ');
            if(f is ["NXSW1",var echoed,var id]&&echoed==nonce&&Hex(id,64))found.TryAdd(id,new(reply.RemoteEndPoint.Address,id));
        }}catch(OperationCanceledException)when(!cancel.IsCancellationRequested){}
        return found.Values.ToList();
    }
    async Task<T> Call<T>(string verb,string arg,long size,string path,Func<SslStream,CancellationToken,Task<T>> finish,CancellationToken cancel){
        if(path.Length>740||path.Any(char.IsControl))throw new InvalidDataException("Unsupported path.");
        using var socket=new TcpClient(AddressFamily.InterNetwork){NoDelay=true};
        using var start=CancellationTokenSource.CreateLinkedTokenSource(cancel);start.CancelAfter(TimeSpan.FromSeconds(6));
        await socket.ConnectAsync(device.Address,Port,start.Token);
        using var tls=new SslStream(socket.GetStream(),false,(_,cert,_,_)=>cert!=null&&
            CryptographicOperations.FixedTimeEquals(SHA256.HashData(cert.GetRawCertData()),Convert.FromHexString(device.Fingerprint)));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="nexus-switch",EnabledSslProtocols=SslProtocols.Tls12},start.Token);
        await tls.WriteAsync(Encoding.UTF8.GetBytes($"{verb}\t{token}\t{arg}\t{size.ToString(CultureInfo.InvariantCulture)}\t{path}\n"),start.Token);
        return await finish(tls,cancel);
    }
    static async Task<string> Line(SslStream tls,CancellationToken cancel,int seconds=10){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var buf=new byte[1];var result=new StringBuilder();while(result.Length<100){
            if(await tls.ReadAsync(buf,timeout.Token)==0)throw new EndOfStreamException("The Switch disconnected.");
            if(buf[0]==10)return result.ToString();result.Append((char)buf[0]);
        }throw new InvalidDataException("Invalid reply from the Switch.");
    }
    bool? supportsQueue;
    internal async Task<string> Hello(CancellationToken cancel){
        var reply=await Call("HELLO","queue1",0,"",(tls,ct)=>Line(tls,ct),cancel);
        if(reply is "OK" or "OK QUEUE1"){
            supportsQueue=reply=="OK QUEUE1";
            return "OK";
        }
        return reply;
    }
    async Task<string> QueueArgument(string argument,int index,int count,CancellationToken cancel){
        if(index<1 || count<index)return argument;
        if(supportsQueue==null)await Hello(cancel);
        return supportsQueue==true ? FormattableString.Invariant($"queue1/{index}/{count}/{argument}") : argument;
    }
    internal Task<string> Pair(string pin,CancellationToken cancel)=>Call("PAIR",pin,0,"",(tls,ct)=>Line(tls,ct),cancel);
    async Task<string> Data(string op,string path,CancellationToken cancel){
        return await Call(op,"-",0,path,async(tls,ct)=>{
            var status=await Line(tls,ct,op is "MODLIST" or "FILEREVIEW"?600:10);
            if(op=="FILEREVIEW"&&!status.StartsWith("DATA ",StringComparison.Ordinal))
                throw new IOException(status=="BUSY"?"The Switch is busy. Try again when the current task finishes.":
                    "This item is protected, has changed or could not be read. Refresh the folder. Switch response: "+status);
            if(!status.StartsWith("DATA ",StringComparison.Ordinal)||!int.TryParse(status.AsSpan(5),out int length)||length<0||length>ConsoleLibrary.Limit)
                throw new IOException("The Switch library is unavailable. Keep Manager open and reconnect.");
            var data=new byte[length];using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(30));
            await tls.ReadExactlyAsync(data,limit.Token);
            if(op=="LIB")return SwitchLibraryText.DecodeFile(path,data);
            try{return new UTF8Encoding(false,true).GetString(data);}
            catch(DecoderFallbackException){throw new InvalidDataException("The Switch sent unreadable text. Refresh the list.");}
        },cancel);
    }
    internal Task<string> ListModFolders(CancellationToken token)=>Data("MODLIST","",token);
    internal Task RemoveMod(ModEntry row,CancellationToken token){
        if(!row.CanRemove)throw new InvalidOperationException("Select a removable mod component.");
        return ApplyFolder("MODREMOVE",row.Review+"/",token);
    }
    public Task<string> Library(string file="library.tsv")=>Data("LIB",SwitchFolders.Part(file),CancellationToken.None);
    public async Task<List<RemoteFile>> Browse(string[] path){
        string listing=await Data("LIST",string.Join("/",path.Select(SwitchFolders.Part)),CancellationToken.None);
        var rows=new List<RemoteFile>();foreach(var line in listing.Split('\n',StringSplitOptions.RemoveEmptyEntries)){
            var f=line.Split('\t');if(f is not [("D" or "F"),var len,var name]||!long.TryParse(len,out var size)||size<0)throw new InvalidDataException("Invalid directory entry.");
            rows.Add(new(name,f[0]=="D",size));
        }return rows;
    }
    internal async Task<string> RemoveGame(string session,ConsoleLibraryRow row,CancellationToken cancel)
    {
        if(row.Kind!="game"||!row.CanRequest||!Hex(session,32))throw new InvalidOperationException("Choose an installed game and its storage.");
        string id=RandomKey(16);
        string reply;
        try{reply=await Call("REMOVEGAME","-",0,id+"/"+session+"/"+row.Key,(tls,ct)=>Line(tls,ct),cancel);}
        catch(Exception e)when(!cancel.IsCancellationRequested && e is (IOException or SocketException or OperationCanceledException)){
            // The Switch may already have accepted this exact job. Query its receipt without resending it.
            reply="CHECK";
        }
        if(reply=="BUSY")return reply;
        if(reply!="ACCEPTED" && reply!="CHECK")throw new IOException("The Switch declined this request. Use Switch Manager 0.2.60 or later and reconnect to refresh its library.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(30));
        int misses=0;
        while(!deadline.IsCancellationRequested){
            try{
                await Task.Delay(700,deadline.Token);
                reply=await Call("REMOVESTATUS","-",0,id,(tls,ct)=>Line(tls,ct),deadline.Token);
                misses=0;
            }catch(Exception e)when(e is IOException or SocketException or OperationCanceledException){
                if(deadline.IsCancellationRequested || ++misses>=4)break;
                // The Switch might be refreshing a large library. Retry the receipt only.
                await Task.Delay(1800,deadline.Token);
                continue;
            }
            if(reply=="PENDING"||reply=="WAIT")continue;
            return reply;
        }
        throw new IOException("The Switch has not confirmed the result. Reconnect and check the library before trying again.");
    }
    internal bool ReviewOnSwitch {get; private set;}
    public async Task Upload(string volume,string source,bool directory,IProgress<string> progress,IProgress<UploadSample>? bytes=null,int fileIndex=1,int fileCount=1){
        var verb=volume switch{ConsoleLibrary.SdCard=>"GAMESDCARD",ConsoleLibrary.SystemMemory=>"GAMEUSERCARD",SwitchFolders.UsbPorts=>"PORTUSB",SwitchFolders.SdPorts=>"PORTSD",SwitchFolders.Requests=>"REQUEST",_ when volume.StartsWith("2 - ",StringComparison.Ordinal)=>"GAME",_=>throw new ArgumentException("Unsupported destination.")};
        var items=directory?SwitchFolders.PortTree(source):new List<FileSystemInfo>{new FileInfo(source)};
        var parent=Path.GetDirectoryName(Path.GetFullPath(source))!;
        WifiGamePreview? preview=null;
        if(verb is "GAME" or "GAMESDCARD" or "GAMEUSERCARD"){
            progress.Report("Reading game details…");
            preview=await WifiGamePreview.Read(source,CancellationToken.None);
        }
        if(directory){fileIndex=0;fileCount=items.Count(item=>item is FileInfo);}
        async Task Put(string path,Stream input){
            var argument=verb=="REQUEST"?"review1":preview==null?"-":"card1";
            if(verb!="REQUEST")argument=await QueueArgument(argument,fileIndex,fileCount,CancellationToken.None);
            await Call(verb,argument,input.Length,path,async(tls,ct)=>{
                string reply=await Line(tls,ct);
                if(reply=="CARD1" && preview!=null){
                    await preview.Write(tls,ct);
                    reply=await Line(tls,ct);
                }
                if(reply!="READY")throw new IOException(reply switch{
                    "USB-OFFLINE" or "USB-CHANGED"=>"The USB drive is unavailable or was reconnected. Reconnect the Switch library and retry.",
                    "USB-FIRMWARE"=>"The Switch could not find the Nexus USB firmware. Boot with the Nexus HATS pack.",
                    "USB-WRITE-LOCK"=>"The USB library is locked for writing. Check Help & recovery on the Switch.",
                    "USB-CAPACITY"=>"The Switch could not read the free space on the USB drive. Check its connection.",
                    "STORAGE-CAPACITY"=>"The Switch could not read the free space on the selected storage.",
                    "SPACE"=>"There is too little free space on the selected storage.",
                    "BUSY"=>"Another install or library change is still running on the Switch. Wait for it to finish.",
                    "PACKAGE-PATH"=>"The Switch rejected this filename or destination. Use a simple filename ending in NSP, XCI, NSZ or XCZ.",
                    "PACKAGE-SIZE"=>"This file is empty or exceeds the supported package size.",
                    "WAIT" or "PAUSED"=>"Reopen the paired connection in Switch Manager and retry.",
                    _ when reply.StartsWith("START ",StringComparison.Ordinal)=>"The Switch could not open the install stream. Switch error 0x"+reply[6..]+".",
                    _=>"The Switch declined the upload ("+reply+"). Refresh the connection and check the selected storage on the Switch."
                });
                await WifiInstallProgress.Copy(input,tls,bytes,ct);
                if(preview!=null)progress.Report("Finishing "+preview.Name+" on Switch…");
                var finished=await Line(tls,ct,600);
                ReviewOnSwitch=verb=="REQUEST" && finished=="REVIEW";
                if(finished!="OK"&&!ReviewOnSwitch)throw new IOException("The Switch could not finish "+path+". Check its transfer screen.");
                return true;
            },CancellationToken.None);
        }
        foreach(var item in items){
            string path=string.Join("/",Path.GetRelativePath(parent,item.FullName).Split(Path.DirectorySeparatorChar).Select(SwitchFolders.Part));
            progress.Report("Sending "+path);
            if(item is DirectoryInfo){string status=await Call(verb=="PORTSD"?"MKSD":"MKUSB","-",0,path,(tls,ct)=>Line(tls,ct),CancellationToken.None);
                if(status!="OK")throw new IOException("The destination folder already exists or could not be created: "+path);}
            else{if(directory)++fileIndex;using var file=File.OpenRead(item.FullName);await Put(path,file);}
        }
        if(directory){using var marker=new MemoryStream(SwitchFolders.ReadyBytes);await Put(SwitchFolders.Part(Path.GetFileName(source))+"/"+SwitchFolders.PortMarker,marker);}
    }
}
