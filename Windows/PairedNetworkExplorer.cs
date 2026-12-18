using System.Net.Sockets;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class PairedSwitch
{
    internal async Task<(bool Full,bool SdLinks,bool ConvertOnNas,bool PcScan)> NetworkCapabilities(CancellationToken cancel)
    {
        try {
            var result=await Call("NASCAPS","-",0,"",(tls,ct)=>Line(tls,ct),cancel);
            var flags=result.Split(' ');return (flags.Contains("NASDIR2"),flags.Contains("SDNET1"),flags.Contains("NASCONVERT"),flags.Contains("PCSCAN1"));
        } catch(EndOfStreamException) when(!cancel.IsCancellationRequested) {
            return (false,false,false,false); // Older paired servers close an unknown request.
        }
    }

    internal async Task LinkFromPc(NetworkPcScan.Selection selection,string profile,string folder,bool sd,Action<string> status,CancellationToken cancel)
    {
        var plan=await Task.Run(()=>selection.Plan(profile,folder,sd,cancel),cancel);
        var nonce=RandomKey(16);
        await NetworkRequestCore("NASPLAN",nonce,"",cancel,plan,async (request,ct)=>{
            var fields=request.Split(' ');
            if(fields.Length!=6 || !Hex(fields[1],16))throw new InvalidDataException("Invalid PC check request.");
            var prefix=nonce+"|"+fields[1]+"|";
            async Task Answer(string reply,CancellationToken token)
            {
                var result=await Call("NASANSWER","-",0,prefix+reply,(tls,t)=>Line(tls,t),token);
                if(result!="OK")throw new IOException("The Switch stopped waiting for this check. Reconnect and scan again.");
            }
            using var worker=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var progress=new Progress<string>(text=>{if(!ct.IsCancellationRequested)status(text);});
            try{
                status("Checking game data on PC…");
                var check=Task.Run(()=>selection.Check(request,progress,worker.Token),worker.Token);
                try{
                    using var timer=new PeriodicTimer(TimeSpan.FromSeconds(6));
                    while(!check.IsCompleted){
                        var pulse=timer.WaitForNextTickAsync(ct).AsTask();
                        if(await Task.WhenAny(check,pulse)==check)break;
                        await pulse;
                        await Answer("WAIT",ct);
                    }
                    var result=await check;
                    status("Confirming the HOME link on Switch…");
                    await Answer(result,ct);
                }finally{
                    worker.Cancel();
                    if(!check.IsCompletedSuccessfully)try{await check;}catch(Exception){/* Propagate the original failure. */}
                }
            }catch{
                // Let the Switch unwind this title before sending the next.
                // Otherwise a single corrupt package can make the rest look busy.
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try{
                    await Answer("CANCEL",stop.Token);
                    while(!ct.IsCancellationRequested){
                        await Task.Delay(200,stop.Token);
                        var state=await Call("DIRECTSTATUS","-",0,nonce,(tls,t)=>Line(tls,t),stop.Token);
                        if(state is not ("PENDING" or "WAIT"))break;
                    }
                }catch(Exception e)when(e is IOException or SocketException or OperationCanceledException){
                    // The Switch has its own timeout if the connection dropped.
                }
                throw;
            }
        });
    }

    internal Task<string> NetworkRequest(string op,string nonce,string argument,CancellationToken cancel)=>
        NetworkRequestCore(op,nonce,argument,cancel,null,null);

    async Task<string> NetworkRequestCore(string op,string nonce,string argument,CancellationToken cancel,byte[]? plan,
        Func<string,CancellationToken,Task>? check)
    {
        string path=argument.Length==0?nonce:nonce+"|"+argument;
        string accepted;
        try {
            accepted=await Call(op,"-",plan?.Length??0,path,async(tls,ct)=>{
                var response=await Line(tls,ct);
                if(plan==null || response!="READY")return response;
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                await tls.WriteAsync(plan,timeout.Token);
                return await Line(tls,ct);
            },cancel);
        } catch(Exception e) when (!cancel.IsCancellationRequested && e is (SocketException or EndOfStreamException or OperationCanceledException)) {
            accepted="CHECK"; // The request may already have started. Poll the same receipt.
        }
        if(accepted=="BUSY")throw new IOException("The Switch is busy. Try again when the current transfer finishes.");
        if(accepted=="UNSUPPORTED" || accepted=="ERR" && op=="NASROOTS")
            throw new IOException("Update Nexus HATS and Nexus Manager on the Switch, open Manager, then reconnect.");
        if(accepted is not ("ACCEPTED" or "CHECK"))
            throw new IOException("The Switch declined the network request. Open Manager and reconnect.");
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        if(op!="NASCONVERT")wait.CancelAfter(TimeSpan.FromHours(1));
        int missed=0;
        while(true){
            await Task.Delay(plan==null?500:200,wait.Token);
            string state;
            try {
                state=await Call("DIRECTSTATUS","-",0,nonce,(tls,ct)=>Line(tls,ct),wait.Token);
                missed=0;
            } catch(Exception e) when(!wait.IsCancellationRequested && e is (IOException or SocketException or OperationCanceledException)){
                if(++missed<=4)continue;
                throw new IOException("Lost contact with the Switch. Reconnect and check HOME before retrying.",e);
            }
            if(state.StartsWith("HASH ",StringComparison.Ordinal) && check!=null){
                await check(state,wait.Token);
                continue;
            }
            if(state is "PENDING" or "WAIT")continue;
            if(state!="DONE" && !state.StartsWith("FAILED ",StringComparison.Ordinal))
                throw new IOException("The Switch session ended. Reopen the network explorer.");
            string body=await Data("NASRESULT",nonce,cancel);
            if(body.StartsWith("E\t",StringComparison.Ordinal))
                throw new IOException(body[2..].TrimEnd()+" ("+state+")");
            if(state!="DONE" || !body.StartsWith("OK\n",StringComparison.Ordinal))
                throw new InvalidDataException("The Switch returned an incomplete network result.");
            return body[3..];
        }
    }
}

internal sealed record ExplorerItem(string Label,string Key="",string Detail="",long? Bytes=null)
{
    internal string Format => Key=="F" ? Path.GetExtension(Label).ToLowerInvariant() : "";
    internal bool Ready => Format is ".nsp" or ".xci";
    internal bool Compressed => Format is ".nsz" or ".xcz";
    internal static string FileType(string name) => Path.GetExtension(name).ToLowerInvariant() switch {
        ".nsp"=>"NSP", ".xci"=>"XCI", ".nsz"=>"NSZ", ".xcz"=>"XCZ", ".nro"=>"NRO", _=>"File"
    };
    internal string Description => Ready ? FileType(Label)+" · Direct Play" : Format==".nsz" ? "NSZ · Convert to NSP" :
        Format==".xcz" ? "XCZ · Convert to XCI" : Detail;
    internal string Size => Bytes is long n ? (n<1024 ? $"{n:N0} B" : n<1048576 ? $"{n/1024d:N1} KiB" :
        n<1073741824 ? $"{n/1048576d:N1} MiB" : $"{n/1073741824d:N2} GiB") : "";
    internal bool Command => Key is "UP" or "SCAN" or "REFRESH" or "PCSCAN";
    public override string ToString()=>Detail.Length==0?Label:Label+"   ·   "+Detail;
}

internal static class NetworkExplorer
{
    internal const string ReadyLegend="Green · NSP and XCI are Direct Play formats.";
    internal const string CompressedLegend="Yellow · Convert NSZ to NSP or XCZ to XCI before linking.";
    internal delegate Task<int?> Pick(string title,string hint,IReadOnlyList<ExplorerItem> rows);
    internal delegate Task<string> Request(string op,string nonce,string argument,CancellationToken cancel);
    internal delegate Task LinkPlan(NetworkPcScan.Selection game,string profile,string path,bool sd,Action<string> report,CancellationToken token);
    internal static async Task Run(Request request,Pick pick,Func<string,Task<bool>> confirm,
        Action<string> status,Func<string,Task> notice,Action<string> linked,CancellationToken cancel,bool fullListing=false,bool sdLinks=false,bool convertOnNas=false,
        Func<string,Task<NetworkPcScan?>>? scanPc=null,LinkPlan? linkPc=null)
    {
        async Task<string[][]> Read(string op,string id,string arg){
            var body=await request(op,id,arg,cancel);
            return body.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(line=>line.Split('\t')).ToArray();
        }
        status("Reading saved servers from the Switch…");
        var profiles=new List<ExplorerItem>();
        foreach(var f in await Read("NASROOTS",PairedSwitch.RandomKey(16),"")){
            if(f is not ["P",var key,("SMB" or "NFS"),var name] || !PairedSwitch.Hex(key,64))
                throw new InvalidDataException("The Switch returned an unreadable server entry.");
            profiles.Add(new(name,key,f[2]));
        }
        if(profiles.Count==0){
            await notice("On the Switch, open Direct Play, choose SMB or NFS, and save your server. Then open this explorer again.");return;
        }
        profiles=profiles.OrderBy(p=>p.Label,StringComparer.CurrentCultureIgnoreCase).ToList();
        while(true){
            var selected=await pick("SMB / NFS Explorer","Choose a server saved on your Switch.",profiles);
            if(selected==null)return;
            var profile=profiles[selected.Value];var folders=new List<string>();
            string? lastPath=null;string[][] entries=[];
            while(true){
                cancel.ThrowIfCancellationRequested();
                var path="/"+string.Join('/',folders);
                var location=profile.Label+"  "+path;
                status("Opening "+location+"…");
                if(lastPath!=path){
                    entries=await Read(fullListing?"NASDIR2":"NASDIR",PairedSwitch.RandomKey(16),profile.Key+path);
                    lastPath=path;
                }
                var rows=new List<ExplorerItem>{new("Scan this folder","SCAN","Find games, updates and DLC"),new(folders.Count==0?"Back to servers":"Up one folder","UP"),new("Refresh","REFRESH")};
                if(scanPc!=null && linkPc!=null)rows.Add(new("Scan on PC","PCSCAN","Use the same folder on this PC"));
                foreach(var f in entries){
                    if(f.Length!=(fullListing?3:2) || f[0] is not ("D" or "F") || f[1] is "" or "." or ".." ||
                       f[1].Contains('/') || f[1].Any(char.IsControl) || (fullListing &&
                       (!long.TryParse(f[2],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var size) || size<0)))
                        throw new InvalidDataException("The Switch returned an unreadable folder entry.");
                }
                rows.AddRange(entries.OrderBy(f=>f[0]).ThenBy(f=>f[1],StringComparer.CurrentCultureIgnoreCase)
                    .Select(f=>new ExplorerItem(f[1],f[0],f[0]=="D"?"Folder":"File",fullListing && f[0]=="F"?long.Parse(f[2],System.Globalization.CultureInfo.InvariantCulture):null)));
                var choice=await pick(location,scanPc!=null?"Scan on PC uses the same server folder on this computer. Scan this folder uses the Switch.":fullListing?"Open a folder or scan it for games, updates and DLC.":"This Switch version lists folders and game packages. Update Switch Manager to see all files.",rows);
                if(choice==null)return;
                if(choice==1){if(folders.Count==0)break;folders.RemoveAt(folders.Count-1);continue;}
                if(choice==2){lastPath=null;continue;}
                if(choice>2 && rows[choice.Value].Key=="D"){folders.Add(rows[choice.Value].Label);continue;}
                bool assisted=rows[choice.Value].Key=="PCSCAN";
                if(choice>2 && !assisted){
                    var file=rows[choice.Value];
                    if(!file.Ready){
                        if(file.Compressed && convertOnNas){
                            string output=Path.ChangeExtension(file.Label,file.Format==".nsz"?".nsp":".xci");
                            if(await confirm($"Convert {file.Label} on the NAS? The Switch reads the original and writes {output} beside it. The share needs write access and space for the expanded file.")){
                                status("Converting on NAS · "+file.Label);
                                try {
                                    await Read("NASCONVERT",PairedSwitch.RandomKey(16),profile.Key+path.TrimEnd('/')+"/"+file.Label);
                                    lastPath=null;
                                    await notice(output+" is ready on the NAS. Scan this folder to link the game to HOME.");
                                } catch(IOException e){await notice(e.Message);}
                            }
                        }else await notice(file.Compressed?"Update Switch Manager to convert this file on the NAS, or select a prepared NSP or XCI.":"This file is not a Direct Play game package.");
                        continue;
                    }
                    // Review the folder so the selected base can include its update and DLC.

                }
                if(!assisted)status("Scanning "+location+" on the Switch…");
                var scan=PairedSwitch.RandomKey(16);
                var games=new List<ExplorerItem>();var skipped=new List<string>();
                Dictionary<string,NetworkPcScan.Selection>? local=null;
                if(assisted){
                    NetworkPcScan? result;
                    try{result=await scanPc!(location);}
                    catch(Exception e)when(PackageInstallQueue.CanReport(e)){await notice(e.Message);continue;}
                    if(result==null)continue;
                    local=result.Games.ToDictionary(g=>g.TitleId);
                    games.AddRange(result.Games.Select(g=>new ExplorerItem(g.Name,g.TitleId,g.Description)));
                    skipped.AddRange(result.Skipped);
                }else foreach(var f in await Read("NASSCAN",scan,profile.Key+path)){
                    if(f is ["G",var id,var title,var parts] && id.Length==16 && id.All(Uri.IsHexDigit))
                        games.Add(new(title,id,parts));
                    else if(f is ["S",var reason])skipped.Add(reason);
                    else throw new InvalidDataException("The Switch returned an incomplete folder scan.");
                }
                games=games.OrderBy(g=>g.Label,StringComparer.CurrentCultureIgnoreCase).ToList();
                if(games.Count==0){await notice(skipped.Count==0?"No game packages were found in this folder or its subfolders.":"No games are ready to link.\n\n"+string.Join("\n",skipped));continue;}
                while(true){
                    var options=new List<ExplorerItem>(games);
                    if(games.Count>1)options.Insert(assisted?0:games.Count,new($"Link all {games.Count} games","ALL"));
                    if(skipped.Count>0)options.Add(new($"View {skipped.Count} skipped files","SKIP"));
                    options.Add(new("Back to folders","BACK"));
                    var index=await pick("Games in "+location,"Choose a game to add its base, newest matching update and DLC to HOME.",options);
                    if(index==null)return;
                    var row=options[index.Value];
                    if(row.Key=="BACK")break;
                    if(row.Key=="SKIP"){await notice(string.Join("\n",skipped));continue;}
                    var selection=row.Key=="ALL"?games:[row];
                    string label=selection.Count==1?row.Label:$"{selection.Count} games";
                    bool sd=false;
                    if(sdLinks){
                        var target=await pick("Store HOME links on","The game files stay on your server.",[
                            new("Switch microSD","SD","Play with the server online. No USB drive needed."),
                            new("Switch USB drive","USB","Keep the server and USB drive connected."),
                            new("Back to games","BACK")]);
                        if(target is null)return;
                        if(target==2)continue;
                        sd=target==0;
                    }
                    var requirements=sd?"HOME links and artwork go on the Switch microSD. Keep the server online at the same address.":
                        "Keep the server at the same address and the USB drive that holds the links connected.";
                    if(!sdLinks)requirements+=" This Switch build supports USB links. Update the Direct Play firmware and Switch Manager to use microSD links.";
                    if(assisted)requirements+="\n\nThe paired PC will check game data from the same folder. Keep both apps open and leave the files unchanged. Game files stay on the server.";
                    if(!await confirm("Add "+label+" to Switch HOME?\n\n"+requirements))continue;
                    var results=new List<string>();int done=0;
                    foreach(var game in selection){
                        status($"Linking {game.Label} to HOME ({++done}/{selection.Count})…");
                        try{
                            if(local!=null){
                                int ordinal=done;
                                await linkPc!(local[game.Key],profile.Key,path,sd,
                                    message=>status($"{ordinal}/{selection.Count} · {message} · {game.Label}"),cancel);
                            }else await Read("NASLINK",PairedSwitch.RandomKey(16),scan+"|"+game.Key+(sd?"|SD":""));
                            linked(game.Label);
                        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){
                            results.Add(game.Label+" — "+e.Message);
                        }
                    }
                    string summary=$"{selection.Count-results.Count} of {selection.Count} games linked to HOME.";
                    if(local!=null){
                        status("Refreshing the Switch library…");
                        try{await Read("NASFINISH",PairedSwitch.RandomKey(16),"");}
                        catch(IOException){summary+=" Reconnect to refresh the Switch library.";}
                    }
                    status(summary);await notice(summary+(results.Count>0?"\n\n"+string.Join("\n",results):""));
                    if(fullListing)break;
                    return;
                }
            }
        }
    }
}
