using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Nexus.Desktop;
using Nexus.Pc;

// Run on loopback with two synthetic packages made using Tests/make_fixture.py
// (different title IDs, first regular NCA > 2 MiB, same test key).
internal static class NetworkPcScanChecks
{
    static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
    public static async Task Run(string keys,string folder)
    {
        await Batch(keys,folder,false);
        await Batch(keys,folder,true);
    }
    static async Task Batch(string keys,string folder,bool rejectFirst)
    {
        var scan=NetworkPcScan.Read(folder,Packages.OpenKeys(keys),new Progress<string>(),default);
        Require(scan.Games.Count==2,"Expected two synthetic games. "+string.Join("\n",scan.Skipped));
        var files=Directory.GetFiles(folder,"*.nsp",SearchOption.AllDirectories)
            .ToDictionary(f=>Path.GetRelativePath(folder,f).Replace('\\','/'),File.ReadAllBytes);
        using var rsa=RSA.Create(2048);
        var req=new CertificateRequest("CN=nexus-switch",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var generated=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddHours(1));
        using var cert=X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx),null);
        var token=PairedSwitch.RandomKey(32);
        var peer=new PairedSwitch(new WifiSwitch(IPAddress.Loopback,Convert.ToHexString(SHA256.HashData(cert.RawData))),token);
        var profile=new string('d',64);
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct=cancel.Token;
        using var server=new TcpListener(IPAddress.Loopback,PairedSwitch.Port);server.Start();
        int scans=0,links=0,refreshes=0,results=0,bytes=0;
        int wanted=rejectFirst?1:2,draining=0;
        string? nonce=null,query=null,expected=null;
        async Task Serve()
        {
            while(results<3){
                using var client=await server.AcceptTcpClientAsync(ct);
                using var tls=new SslStream(client.GetStream(),false);
                await tls.AuthenticateAsServerAsync(cert,false,SslProtocols.Tls12,false);
                async Task Write(string text)=>await tls.WriteAsync(Encoding.UTF8.GetBytes(text),ct);
                using var reader=new StreamReader(tls,Encoding.UTF8,false,256,true);
                var command=(await reader.ReadLineAsync(ct))!.Split('\t');
                Require(command.Length==5 && command[1]==token,"Invalid control frame");
                string path=command[4];
                switch(command[0]){
                    case "NASCAPS":await Write("NASDIR2 SDNET1 NASCONVERT PCSCAN1\n");break;
                    case "NASPLAN":
                        Require(PairedSwitch.Hex(path,32) && nonce==null,"Plan identity");nonce=path;
                        await Write("READY\n");
                        var body=new byte[int.Parse(command[3])];await tls.ReadExactlyAsync(body,ct);
                        bytes+=body.Length;
                        var lines=Encoding.UTF8.GetString(body).Split('\n');
                        Require(lines.Length==3 && lines[0].StartsWith(profile+"\t/Home\t") && lines[0].EndsWith("\tSD"),"Bad relative plan");
                        var row=lines[1].Split('\t');var file=files[row[2]];
                        Require(row.Length==3 && row[0]==file.Length.ToString() && body.Length<500,"Too much data");
                        var off=16+24*BitConverter.ToInt32(file,4)+BitConverter.ToInt32(file,8)+(int)BinaryPrimitives.ReadInt64LittleEndian(file.AsSpan(16));
                        int len=(int)BinaryPrimitives.ReadInt64LittleEndian(file.AsSpan(24));
                        var challenge=PairedSwitch.RandomKey(8);
                        int mid=1048575;
                        query=$"HASH {challenge} 0 {off} {len} {mid}\n";
                        var hash=Convert.ToHexString(SHA256.HashData(file.AsSpan(off,len)));
                        var sample=Encoding.ASCII.GetBytes(challenge).Concat(file[off..(off+4096)])
                            .Concat(file[(off+mid)..(off+mid+4096)]).Concat(file[(off+len-4096)..(off+len)]).ToArray();
                        expected=nonce+"|"+challenge+"|"+hash+"|"+Convert.ToHexString(SHA256.HashData(sample));
                        if(rejectFirst && scans==0){
                            query=$"HASH {challenge} 0 {off+1} {len} {mid}\n";
                            expected=nonce+"|"+challenge+"|CANCEL";
                        }
                        scans++;await Write("ACCEPTED\n");break;
                    case "DIRECTSTATUS":
                        Require(path==nonce,"Status identity");
                        if(draining==2){draining--;await Write("PENDING\n");break;}
                        if(draining==1){draining=0;results++;nonce=null;await Write("FAILED 00000001\n");break;}
                        await Write(query??"DONE\n");break;
                    case "NASANSWER":
                        Require(path==expected,"Wrong challenge or hash");bytes+=path.Length;
                        if(path.EndsWith("|CANCEL"))draining=2;else links++;
                        query=expected=null;await Write("OK\n");break;
                    case "NASFINISH":Require(nonce==null && links==wanted,"Early catalogue refresh");nonce=path;refreshes++;await Write("ACCEPTED\n");break;
                    case "NASRESULT":Require(path==nonce,"Receipt identity");nonce=null;results++;await Write("DATA 3\nOK\n");break;
                    default:throw new Exception("Unexpected request "+command[0]);
                }
            }
        }
        var serving=Serve();
        async Task Client()
        {
            var caps=await peer.NetworkCapabilities(ct);
            Require(caps.PcScan,"No PC capability");
            var choices=new Queue<string>(["Lab","Home","Scan on PC","Link all 2 games","Switch microSD"]);
            int done=0;
            await NetworkExplorer.Run((op,id,arg,c)=>op switch {
                "NASROOTS"=>Task.FromResult("P\t"+profile+"\tSMB\tLab\n"),
                "NASDIR2"=>Task.FromResult(arg==profile+"/"?"D\tHome\t0\n":""),
                "NASFINISH"=>peer.NetworkRequest(op,id,arg,c),
                _=>throw new Exception("Unexpected Switch scan "+op)},
                (_,_,rows)=>{if(choices.Count==0)return Task.FromResult<int?>(null);var key=choices.Dequeue();
                    return Task.FromResult<int?>(rows.Select((r,i)=>(r,i)).Single(x=>x.r.Label==key).i);},
                _=>Task.FromResult(true),_=>{},text=>{Require(text.StartsWith($"{wanted} of 2"),text);return Task.CompletedTask;},
                _=>done++,ct,true,true,true,_=>Task.FromResult<NetworkPcScan?>(scan),peer.LinkFromPc);
            Require(done==wanted && choices.Count==0,"Batch failed");
        }
        var client=Client();
        await await Task.WhenAny(client,serving);
        await Task.WhenAll(client,serving);
        Require(scans==2 && links==wanted && refreshes==1,"Unexpected request count");
        Console.WriteLine($"Paired TLS loopback passed · Reject first = {rejectFirst} · {links} linked · {bytes} bytes of plans and full check replies · {refreshes} library refresh.");
    }
}
