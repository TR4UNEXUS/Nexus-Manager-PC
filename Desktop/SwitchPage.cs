using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.Net;
using System.Security.Cryptography;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class MainWindow
{
    readonly ComboBox devices=new(){MinWidth=150,PlaceholderText="Select Switch"};
    readonly TextBox code=new(){PlaceholderText="Pairing code",MaxLength=6,Width=125};
    readonly TextBox ftp=new(){PlaceholderText="FTP address",Width=155};
    readonly ListBox remote=new();
    readonly ComboBox category=new(){ItemsSource=new[]{"Switch games","NROs","Ticket Manager","USB browser"},SelectedIndex=0};
    readonly List<string> directory=[];
    ISwitchConnection? link;
    ConsoleLibrary? snapshot;
    Control ConnectedPage()
    {
        category.SelectionChanged+=async (_,_)=>{if(!busy && snapshot!=null)await Run(ShowRemote);};
        remote.DoubleTapped+=async (_,_)=>{if(remote.SelectedItem is RemoteFile { Folder:true } sub)await Run(async()=>{directory.Add(SwitchFolders.Part(sub.Name));await ShowRemote();});};
        return Page(Stack(
            Row(Button("Find Switch",FindSwitch),devices,code,Button("Pair / connect",Connect),Button("Forget",Forget)),
            Row(ftp,Button("Connect FTP",async()=>{await ReadRemote(new SwitchFtp(ftp.Text??""));}),Button("USB cable…",OpenCable),Button("Open saved library…",OpenMap)),
            Row(category,Button("Refresh",async()=>await ReadRemote(Connection)),Button("Up",async()=>{if(directory.Count>0)directory.RemoveAt(directory.Count-1);await ShowRemote();})),
            Row(Button("Install to USB…",SendInstall),Button("Direct Play…",SendDirect),Button("Send NRO folder…",SendPort),Button("Remove…",RemoveRemote))),remote);
    }
    ISwitchConnection Connection=>link??throw new IOException("Connect to your Switch first.");
    async Task OpenMap()
    {
        if (await Folder("Choose the root of the Nexus USB drive") is not string root) return;
        var rows = await Task.Run(() => ConsoleLibrary.MountedMap(root), Token);
        link = null;
        snapshot = new ConsoleLibrary("", rows, []);
        directory.Clear();
        category.SelectedIndex = 0;
        await ShowRemote();
        status.Text = $"Saved USB library · {rows.Count} games";
    }
    async Task FindSwitch()
    {
        var list=await PairedSwitch.Discover(WifiTrust.Load()?.Address,Token);
        devices.ItemsSource=list;devices.SelectedIndex=list.Count>0?0:-1;
        status.Text=list.Count==0?"Open Switch Manager on the same network.":"Choose your Switch and enter the code shown on it.";
    }
    async Task Connect()
    {
        var trust=WifiTrust.Load();
        if(trust!=null) {
            var found=await PairedSwitch.Discover(trust.Address,Token);
            var match=found.Find(x=>x.Fingerprint==trust.Fingerprint)??throw new IOException("Open Manager on your paired Switch to reconnect.");
            var known=new PairedSwitch(match,trust.Token);
            if(await known.Hello(Token)!="OK")throw new IOException("Your Switch is unavailable. Check its connection settings.");
            await ReadRemote(known);
            if(!match.Address.Equals(trust.Address))(trust with {Address=match.Address}).Save();
            return;
        }
        if(devices.SelectedItem is not WifiSwitch device){await FindSwitch();return;}
        if(code.Text is not {Length:6} pin || !pin.All(char.IsAsciiDigit))throw new IOException("Enter the six digits shown on Switch.");
        var pair=new WifiTrust(device.Fingerprint,PairedSwitch.RandomKey(32),device.Address);
        var client=new PairedSwitch(device,pair.Token);
        if(await client.Pair(pin,Token)!="OK")throw new IOException("Pairing failed. Check your code and Switch ID.");
        pair.Save();code.Text="";await ReadRemote(client);
    }
    async Task Forget()
    {
        if(!await Confirm("Forget Switch","Remove this computer’s saved pairing?","Forget"))return;
        if(WifiTrust.Load()!=null)Preferences.Forget("switch-pairing");
        link=null;snapshot=null;remote.ItemsSource=null;status.Text="Switch disconnected.";
    }
    async Task ReadRemote(ISwitchConnection client)
    {
        var next=ConsoleLibrary.Parse(await client.Library());var art=next.Rows.Select(x=>x.ArtworkKey).Where(x=>x.Length>0).ToHashSet();
        for(int i=0;i<next.ArtworkPages;i++){Token.ThrowIfCancellationRequested();try{next.ReadArtworkPage(await client.Library($"icons-{i:D4}.tsv"),art);}catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Net.WebException or System.Net.Sockets.SocketException){ next.Notices.Add("Some artwork could not be loaded.");break;}}
        link=client;snapshot=next;directory.Clear();await ShowRemote();
    }
    async Task ShowRemote()
    {
        if(snapshot==null)return;
        if(category.SelectedIndex==3){
            var children=await Connection.Browse(directory.ToArray());
            remote.ItemTemplate=new FuncDataTemplate<RemoteFile>((f,_)=>new TextBlock{Text=f==null?"":f.Folder?f.Name+"/":$"{f.Name}    {Size(f.Size)}"});
            remote.ItemsSource=children;status.Text="/"+string.Join("/",directory);return;
        }
        remote.ItemTemplate=new FuncDataTemplate<ConsoleLibraryRow>((row,_)=>{
            if(row==null)return null;
            var image=new Image{Width=36,Height=36};
            string artwork = row.ArtworkKey;
            if (snapshot!.IsNroShortcut(row) && !snapshot.Artwork.ContainsKey(artwork))
                artwork = snapshot.NroShortcuts[row.Detail];
            if(snapshot.Artwork.TryGetValue(artwork,out var bytes))AttachArtwork(image,bytes);
            return Row(image,Stack(new TextBlock{Text=row.Name,FontWeight=FontWeight.Bold},Hint($"{LocationLabel(row.Location)}   {row.Detail}" + (row.Bytes > 0 ? "   ·   " + Size(row.Bytes) : ""))));
        });
        var rows=snapshot.Rows.Where(x=>category.SelectedIndex switch{0=>(x.Kind is "game" or "mapped" or "registeredGame") && !snapshot.IsNroShortcut(x),1=>(x.Kind is "nro" or "port") || snapshot.IsNroShortcut(x),2=>x.Kind=="ticket",_=>false}).OrderByDescending(x=>x.Bytes).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        remote.ItemsSource=rows;status.Text=$"{rows.Length} items. "+string.Join(" ",snapshot.Notices.Take(2));
    }
    static string LocationLabel(string label) => label switch
    {
        "used" => "In use", "unused" => "Unused", "uncertain" => "Usage unknown",
        "registered" => "Title registered", "HOME" => "Location unknown", "Internal" => "Internal storage", _ => label
    };
    IProgress<UploadSample> UploadMeter(string name,long size)=>new Progress<UploadSample>(s=>{
        bar.Value=size>0?Math.Clamp(100d*s.Bytes/size,0,100):0;
        status.Text=$"{name}  ·  {bar.Value:0}%  ·  {s.BytesPerSecond/1048576d:0.0} MiB/s";
    });
    async Task SendInstall()
    {
        var client=Connection;var paths=await Files("Choose packages",["*.nsz","*.nsp","*.nsx","*.xci","*.xcz"]);
        if(paths.Length==0)return;
        List<string> errors=[];int done=0;
        foreach(var p in paths)try{await client.Upload(snapshot!.InstallVolume,p,false,new Progress<string>(s=>status.Text=s),UploadMeter(Path.GetFileNameWithoutExtension(p),new FileInfo(p).Length));done++;}
        catch(Exception e)when(PackageInstallQueue.CanReport(e)){errors.Add(Path.GetFileName(p)+" — "+e.Message);}
        await ReadRemote(client);status.Text=$"{done} installed. "+string.Join("\n",errors);
    }
    async Task SendPort()
    {
        var client=Connection;if(await Folder("Choose the folder containing the NRO") is not string path)return;
        var destination=await Choice("Send homebrew","Choose storage for "+Path.GetFileName(path),["SD card","USB drive"]);
        if(destination==null)return;
        await client.Upload(destination=="USB drive"?SwitchFolders.UsbPorts:SwitchFolders.SdPorts,path,true,new Progress<string>(s=>status.Text=s));await ReadRemote(client);
    }
    async Task RemoveRemote()
    {
        var client=Connection;if(remote.SelectedItem is not ConsoleLibraryRow row||!row.CanRequest)throw new IOException("Select a removable game, NRO or confirmed unused ticket.");
        bool folder=false;
        if(row.Kind=="nro"&&row.NroFolder){
            var selection=await Choice("Remove homebrew",row.Detail,["NRO only","NRO and its app folder"]);if(selection==null)return;folder=selection.StartsWith("NRO and");
        }
        if(!await Confirm("Confirm removal",$"Remove {row.Name} from {row.Location}"+(folder?" including its dedicated app folder?":"?"),"Remove"))return;
        string result;
        if(row.Kind=="game"&&client is PairedSwitch paired)result=await paired.RemoveGame(snapshot!.Session,row,Token);
        else {
            var tmp=Directory.CreateTempSubdirectory("nexus-request-");
            try {var file=Path.Combine(tmp.FullName,"r-"+Guid.NewGuid().ToString("N")+".request");await File.WriteAllBytesAsync(file,snapshot!.Request(row,folder));await client.Upload(SwitchFolders.Requests,file,false,new Progress<string>());}
            finally{tmp.Delete(true);}
            result="Review the removal in Switch Manager.";
        }
        await ReadRemote(client);status.Text=result switch { "DONE" or "DONE-RECONNECT"=>"Removed "+row.Name+". Saved progress was kept.", "BUSY"=>"The Switch is busy. Try again after the current operation.", _=>result };
    }
    async Task SendDirect()
    {
        if(Connection is not PairedSwitch paired||snapshot?.DirectUploads!=true)throw new IOException("Pair over Wi-Fi with Switch Manager 0.2.63 or later for Direct Play.");
        var paths=await Files("Choose Direct Play packages",["*.nsp","*.nsz","*.xci","*.xcz"]);if(paths.Length==0)return;
        var k=RememberedKeys.Current.Open(KeyFile);var selected=new List<GameFolderPackage>();List<string> errors=[];
        foreach(var p in paths)try{selected.Add(await Task.Run(()=>GameFolderMetadata.Read(p,k,Token)));}catch(Exception e)when(PackageInstallQueue.CanReport(e)){errors.Add(Path.GetFileName(p)+" — "+e.Message);}
        var root=await paired.Browse([]);var folders=root.Any(f=>f.Folder && f.Name.Equals("Games",StringComparison.OrdinalIgnoreCase))?await paired.Browse(["Games"]):[];
        int done=0;
        foreach(var group in selected.GroupBy(p=>p.FamilyId)){
            string title=GameFolderWriter.SuggestedName(group), family=group.Key.ToString("X16"), suffix=" ["+family+"]";
            try{
                var matches=folders.Where(f=>f.Folder && f.Name.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)).ToArray();
                if(matches.Length>1)throw new IOException("Multiple game folders match this title.");
                var folder=matches.FirstOrDefault()?.Name??title+suffix;
                foreach(var part in group){
                    string ext=Path.GetExtension(part.SourcePath).ToLowerInvariant();
                    using var input=File.OpenRead(part.SourcePath);
                    if(input.Length!=part.SourceLength || File.GetLastWriteTimeUtc(part.SourcePath)!=part.LastWriteUtc)throw new IOException("The package changed after selection.");
                    using var temp=ext is ".nsz" or ".xcz"?new FileStream(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,262144,FileOptions.DeleteOnClose):null;
                    if(temp!=null){
                        status.Text="Preparing "+title+"…";
                        await Task.Run(()=>{var plan=GameFolderPreparation.Open(part.SourcePath,input,k,Token)??throw new IOException("Invalid compressed package.");plan.Write(input,temp,Token,_=>{});temp.Flush();plan.VerifyWritten(temp,Token);});
                        ext=ext==".nsz"?".nsp":".xci";
                    }
                    var stream=temp??input;stream.Position=0;var digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,Token)).ToLowerInvariant();stream.Position=0;
                    var game=part.Games.OrderBy(g=>g.Id).First();await paired.SendDirect(folder,family,$"{game.Id:X16} [v{game.Version}]{ext}",stream,digest,UploadMeter(title,stream.Length),Token);
                }
                await paired.LinkDirect(family,folder,Token);done++;
            }catch(Exception e)when(PackageInstallQueue.CanReport(e)){errors.Add(title+" — "+e.Message);}
        }
        await ReadRemote(paired);status.Text=$"{done} games linked to HOME. "+string.Join("\n",errors);
    }
    async Task<string?> Choice(string title,string prompt,string[] choices)
    {
        var window=new Window{Title=title,Width=540,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var select=new ComboBox{ItemsSource=choices,SelectedIndex=0};
        var ok=new Button{Content="Continue"};var back=new Button{Content="Cancel"};
        ok.Click+=(_,_)=>window.Close(select.SelectedItem as string);back.Click+=(_,_)=>window.Close();
        var panel=Stack(Hint(prompt),select,Row(back,ok));panel.Margin=new Avalonia.Thickness(18);window.Content=panel;
        return await window.ShowDialog<string?>(this);
    }
}


