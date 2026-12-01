using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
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
    readonly ComboBox category=new(){ItemsSource=new[]{"Switch games","NROs","Ticket Manager","USB Browser","Mods","SD Card Browser","Clean up"},SelectedIndex=0};
    readonly List<string> sdDirectory=[],usbDirectory=[];
    List<string> directory=>category.SelectedIndex==5?sdDirectory:usbDirectory;
    readonly ComboBox driveFilter=new(){ItemsSource=ConsoleLibrary.GameLocations[..3],SelectedIndex=0,MinWidth=150};
    ModFolders? visibleMods;
    readonly ComboBox gameLocation=new(){ItemsSource=ConsoleLibrary.GameLocations,SelectedIndex=0,MinWidth=150};
    readonly ComboBox gameSort=new(){ItemsSource=ConsoleLibrary.GameSorts,SelectedIndex=0,MinWidth=150};
    bool BrowserOpen=>category.SelectedIndex is 3 or 5;
    CleanupInventory? cleanup;
    RemoteDirectory? listing;
    readonly BrowserBatch browserBatch = new();
    void ClearBrowser(){sdDirectory.Clear();usbDirectory.Clear();listing=null;cleanup=null;browserBatch.Clear();}
    ISwitchConnection? link;
    ConsoleLibrary? snapshot;
    Control ConnectedPage()
    {
        var modButton=Button("Send mod folder…",SendMods);
        var deleteMod=Button("Delete mod…",DeleteMod);
        var sendGame=Button("Install files…",SendInstall);
        var folder=Button("Install folders…",async()=>{
            var folders=await StorageProvider.OpenFolderPickerAsync(new(){Title="Choose package folders",AllowMultiple=true});
            await InstallPaths(folders.Select(f=>f.TryGetLocalPath()).OfType<string>().ToArray());
        });
        var direct=Button("Direct Play…",SendDirect);
        var export=Button("Export USB library…",ExportLibrary);
        var nro=Button("Send NRO folder…",SendPort);
        var remove=Button("Remove…",RemoveRemote);
        var cut=Button("Cut",()=>ClipFile(true));
        var copy=Button("Copy",()=>ClipFile(false));
        var deleteClean=Button("Delete selected…",()=>RemoveCleanup(false));var deleteAllClean=Button("Delete all…",()=>RemoveCleanup(true));
        var deleteFile=Button("Delete…",DeleteBrowserItem);
        var paste=Button("Paste",PasteFile);
        var upload=Button("Upload files…",async()=>await DropBrowser(await Files("Upload to the current folder",["*"])));
        var up=Button("Up",async()=>{if(directory.Count>0)directory.RemoveAt(directory.Count-1);await ShowRemote();});
        void Actions(){
            int tab=category.SelectedIndex;
            deleteClean.IsVisible=deleteAllClean.IsVisible=tab==6;
            deleteClean.IsEnabled=cleanup!=null&&remote.SelectedItems?.Count>0;
            deleteAllClean.IsEnabled=cleanup?.Rows.Count>0;
            modButton.IsVisible=deleteMod.IsVisible=tab==4;
            deleteMod.IsEnabled=link is PairedSwitch && remote.SelectedItem is ModEntry{CanRemove:true};
            sendGame.IsVisible=folder.IsVisible=direct.IsVisible=export.IsVisible=tab==0;
            nro.IsVisible=tab==1;remove.IsVisible=tab is 0 or 1 or 2;
            driveFilter.IsVisible=tab is 1 or 4;
            gameLocation.IsVisible=gameSort.IsVisible=tab==0;
            deleteFile.IsVisible=BrowserOpen;
            int selected = BrowserOpen && listing!=null ? remote.SelectedItems?.Count ?? 0 : 0;
            deleteFile.Content=selected>1?$"Delete ({selected})…":"Delete…";
            cut.Content=selected>1?$"Cut ({selected})":"Cut";
            deleteFile.IsEnabled=selected>0&&snapshot?.BrowserDeletion==true;
            cut.IsVisible=copy.IsVisible=paste.IsVisible=upload.IsVisible=up.IsVisible=BrowserOpen;
            cut.IsEnabled=copy.IsEnabled=selected>0;
            paste.IsEnabled=browserBatch.Clipboard!=null&&listing!=null;
            upload.IsEnabled=listing!=null;
        }
        remote.SelectionChanged+=(_,_)=>Actions();
        browserActions=Actions;
        async void SortChanged(object? sender, SelectionChangedEventArgs e){
            if(!busy && snapshot!=null && category.SelectedIndex==0)await Run(ShowRemote);
        }
        driveFilter.SelectionChanged+=async (_,_)=>{
            if(busy||snapshot==null)return;
            if(category.SelectedIndex==4 && visibleMods!=null)ShowModRows(visibleMods);
            else if(category.SelectedIndex==1)await Run(ShowRemote);
        };
        gameLocation.SelectionChanged+=SortChanged;gameSort.SelectionChanged+=SortChanged;
        category.SelectionChanged+=async (_,_)=>{Actions();if(!busy && snapshot!=null)await Run(ShowRemote);};
        remote.DoubleTapped+=async (_,_)=>{if(BrowserOpen && remote.SelectedItems?.Count==1 && remote.SelectedItem is RemoteFile { Folder:true } sub)
            await Run(async()=>{directory.Add(SwitchFolders.Part(sub.Name));try{await ShowRemote();}catch{directory.RemoveAt(directory.Count-1);await ShowRemote();throw;}});};
        var panel=Page(Stack(
            Row(Button("Find Switch",FindSwitch),devices,code,Button("Pair / connect",Connect),Button("Forget",Forget)),
            Row(ftp,Button("Connect FTP",async()=>{await ReadRemote(new SwitchFtp(ftp.Text??""));}),Button("USB cable…",OpenCable),Button("Open saved library…",OpenMap)),
            Row(category,gameLocation,gameSort,driveFilter,Button("Refresh",async()=>{if(BrowserOpen||category.SelectedIndex is 4 or 6)await ShowRemote();else await ReadRemote(Connection);}),up),
            Row(modButton,deleteMod,sendGame,folder,direct,export,nro,remove,cut,copy,paste,upload,deleteFile,deleteClean,deleteAllClean)),remote);
        bool AcceptDrop()=>!busy&&link!=null&&(category.SelectedIndex==0||
            category.SelectedIndex==4&&link is PairedSwitch&&snapshot?.SharedUsbAvailable==true||
            BrowserOpen&&listing!=null&&link is PairedSwitch);
        DragDrop.SetAllowDrop(panel,true);
        panel.AddHandler(DragDrop.DragOverEvent,(_,e)=>{e.DragEffects=AcceptDrop()&&e.DataTransfer.TryGetFiles()!=null?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;});
        panel.AddHandler(DragDrop.DropEvent,async (_,e)=>{
            if(!AcceptDrop())return;
            var paths=e.DataTransfer.TryGetFiles()?.Select(f=>f.TryGetLocalPath()).OfType<string>().ToArray();
            if(paths is not {Length:>0})return;
            e.Handled=true;
            await Run(()=>category.SelectedIndex switch{0=>InstallPaths(paths),4=>SendModPaths(paths),_=>DropBrowser(paths)});
        });
        Actions();
        return panel;
    }
    Action? browserActions;
    ISwitchConnection Connection=>link??throw new IOException("Connect to your Switch first.");
    async Task OpenMap()
    {
        if (await Folder("Choose the root of the Nexus USB drive") is not string root) return;
        var rows = await Task.Run(() => ConsoleLibrary.MountedMap(root), Token);
        link = null;
        snapshot = new ConsoleLibrary("", rows, []);
        ClearBrowser();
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
        link=null;snapshot=null;ClearBrowser();remote.ItemsSource=null;browserActions?.Invoke();status.Text="Switch disconnected.";
    }
    async Task ReadRemote(ISwitchConnection client)
    {
        var next=ConsoleLibrary.Parse(await client.Library());var art=next.Rows.Select(x=>x.ArtworkKey).Where(x=>x.Length>0).ToHashSet();
        for(int i=0;i<next.ArtworkPages;i++){Token.ThrowIfCancellationRequested();try{next.ReadArtworkPage(await client.Library($"icons-{i:D4}.tsv"),art);}catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Net.WebException or System.Net.Sockets.SocketException){ next.Notices.Add("Some artwork could not be loaded.");break;}}
        if(!ReferenceEquals(client,link))ClearBrowser();
        link=client;snapshot=next;await ShowRemote();
    }
    async Task ShowRemote()
    {
        if(snapshot==null)return;
        listing=null;visibleMods=null;remote.SelectionMode=BrowserOpen||category.SelectedIndex==6?SelectionMode.Multiple:SelectionMode.Single;browserActions?.Invoke();
        if(category.SelectedIndex==6){
            cleanup=null;remote.ItemsSource=null;browserActions?.Invoke();
            if(link is not PairedSwitch paired||snapshot.PairedCleanup!=true){status.Text="Pair over Wi-Fi with Switch Manager 0.2.67 or later to scan.";return;}
            status.Text="Checking SD, USB, internal storage and tickets…";
            cleanup=await paired.ScanCleanup(Token);
            remote.ItemTemplate=new FuncDataTemplate<CleanupRow>((r,_)=>r==null?null:Stack(new TextBlock{Text=r.Game,FontWeight=FontWeight.Bold},
                Hint($"{r.Kind} · {r.Location}"+(r.Ticket?"":$" · {Size(r.Bytes)}")+" · "+r.Id)));
            remote.ItemsSource=cleanup.Rows.OrderBy(r=>r.Game,StringComparer.CurrentCultureIgnoreCase).ToArray();
            status.Text=cleanup.Summary;browserActions?.Invoke();return;
        }
        if(BrowserOpen){
            remote.ItemsSource=null;
            bool sd=category.SelectedIndex==5;
            if(link is PairedSwitch pairedClient && snapshot.PairedBrowsers)
                listing=await pairedClient.BrowseStorage(sd?"SD":"USB",directory,Token);
            else if(sd||link==null){status.Text="Pair over Wi-Fi with Switch Manager 0.2.65 or later to open this browser.";return;}
            var children=listing?.Items??await Connection.Browse(directory.ToArray());
            remote.ItemTemplate=new FuncDataTemplate<RemoteFile>((f,_)=>new TextBlock{Text=f==null?"":f.Folder?f.Name+"/":$"{f.Name}    {Size(f.Size)}"});
            remote.ItemsSource=children.OrderByDescending(x=>x.Folder).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
            status.Text=(sd?"SD:/":"USB:/")+string.Join("/",directory)+(browserBatch.Clipboard is {} clip?"   ·   Clipboard: "+clip.Label : OperatingSystem.IsMacOS()?"   ·   Command-click or Shift-click to select multiple items":"   ·   Ctrl-click or Shift-click to select multiple items");browserActions?.Invoke();return;
        }
        if(category.SelectedIndex==4){
            remote.ItemsSource=null;
            if(!snapshot.ModFoldersAvailable){status.Text="Update Switch Manager to 0.2.65 or later to list mod folders.";return;}
            status.Text="Reading SD and USB mod folders…";
            var raw=Connection is PairedSwitch paired?await paired.ListModFolders(Token):await Connection.Library("mods.tsv");
            visibleMods=ModFolders.Parse(raw);
            ShowModRows(visibleMods);return;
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
        var rows=(category.SelectedIndex==0?snapshot.InstalledGames(gameLocation.SelectedIndex,gameSort.SelectedIndex):
            snapshot.Rows.Where(x=>category.SelectedIndex switch{1=>((x.Kind is "nro" or "port") || snapshot.IsNroShortcut(x))&&ConsoleLibrary.MatchesDrive(x.Location,driveFilter.SelectedIndex),2=>x.Kind=="ticket",_=>false})
              .OrderByDescending(x=>x.Bytes).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase)).ToArray();
        remote.ItemsSource=rows;status.Text=$"{rows.Length} items. "+string.Join(" ",snapshot.Notices.Take(2));
    }
    void ShowModRows(ModFolders mods){
        var titles=snapshot!.Rows.Where(r=>r.Kind is "game" or "registeredGame").GroupBy(r=>r.Detail,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First().Name,StringComparer.OrdinalIgnoreCase);
        remote.ItemTemplate=new FuncDataTemplate<ModEntry>((m,_)=>{
            if(m==null)return null;
            var label=ModLabel.Identify(m,titles);
            var row=Stack(new TextBlock{Text=label.Name+" · "+label.Kind,FontWeight=FontWeight.Bold},
                Hint(label.Description),Hint(m.Address+"   ·   "+(m.Size is long size?Size(size):"Size unavailable")));
            if(label.Evidence.Length!=0)ToolTip.SetTip(row,label.Evidence);
            return row;
        });
        var filtered=mods.Entries.Where(m=>ConsoleLibrary.MatchesDrive(m.Storage,driveFilter.SelectedIndex)).ToList();
        remote.ItemsSource=filtered;status.Text=$"{filtered.Count} entries · {mods.Summary}";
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
    RemoteFile[] SelectedFiles() => remote.SelectedItems?.OfType<RemoteFile>().ToArray() ?? [];
    BrowserFeedback BrowserFeedback() => new(ConfirmBrowserSelection,text=>status.Text=text,ShowRemote);
    async Task RemoveCleanup(bool all){
        if(cleanup is not {} scan||link is not PairedSwitch paired)return;
        var items=all?scan.Rows.ToArray():remote.SelectedItems?.OfType<CleanupRow>().ToArray()??[];
        if(items.Length==0||!await ConfirmBrowserSelection("Clean up",scan.Prompt(items),items.Select(i=>i.Review).ToArray(),"Delete"))return;
        cleanup=null;remote.ItemsSource=null;browserActions?.Invoke();status.Text="The Switch is checking and removing the selected items…";
        var result=await paired.RemoveCleanup(scan,items,Token);
        try{await ShowRemote();}catch(Exception){result+=" Scan again to refresh the list.";}
        status.Text=result;
    }
    Task ClipFile(bool cut){
        var items=SelectedFiles();
        if(listing!=null && items.Length>0){
            status.Text=browserBatch.Stage(listing,items,cut);
            browserActions?.Invoke();
        }
        return Task.CompletedTask;
    }
    Task DeleteBrowserItem() => link is PairedSwitch paired && snapshot?.BrowserDeletion==true && listing is {} parent
        ? browserBatch.Delete(paired,parent,SelectedFiles(),BrowserFeedback(),Token) : Task.CompletedTask;
    Task PasteFile() => link is PairedSwitch paired && listing is {} dest
        ? browserBatch.Paste(paired,dest,BrowserFeedback(),Token) : Task.CompletedTask;

    async Task<bool> ConfirmBrowserSelection(string title,string summary,string[] paths,string action){
        var dialog=new Window{Title=title,Width=580,Height=360,MinWidth=380,MinHeight=260,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var accept=new Button{Content=$"{action} ({paths.Length:N0})"};
        var cancel=new Button{Content="Cancel",IsCancel=true};
        accept.Click+=(_,_)=>dialog.Close(true);cancel.Click+=(_,_)=>dialog.Close(false);
        var grid=new Grid{Margin=new Avalonia.Thickness(16),RowDefinitions=new RowDefinitions("Auto,*,Auto"),RowSpacing=8};
        var label=new TextBlock{Text=summary,TextWrapping=TextWrapping.Wrap};
        var list=new ListBox{ItemsSource=paths};
        Avalonia.Controls.ScrollViewer.SetHorizontalScrollBarVisibility(list,Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        var buttons=Row(cancel,accept);
        Grid.SetRow(list,1);Grid.SetRow(buttons,2);
        grid.Children.Add(label);grid.Children.Add(list);grid.Children.Add(buttons);dialog.Content=grid;
        dialog.Opened+=(_,_)=>cancel.Focus();
        return await dialog.ShowDialog<bool>(this);
    }
    async Task DropBrowser(string[] paths){
        if(paths.Length==0||link is not PairedSwitch paired||listing is not {} dest)return;
        try{await paired.UploadBrowser(dest,paths,new Progress<string>(s=>status.Text=s),null,Token);}
        finally{await ShowRemote();}
        status.Text="Upload complete · "+dest.Volume+":"+dest.Path;
    }
    async Task SendInstall()=>await InstallPaths(await Files("Choose packages",["*.nsz","*.nsp","*.nsx","*.xci","*.xcz"]));
    async Task InstallPaths(string[] paths)
    {
        var client=Connection;
        if(paths.Length==0||snapshot==null)return;
        var scan=await Task.Run(()=>PackageDiscovery.Scan(paths,[],Token),Token);
        if(scan.Files.Count==0)throw new IOException("No readable game packages were found.");
        var choices=client is PairedSwitch && snapshot.WifiStorageDestinations
            ? new[]{ConsoleLibrary.SdCard,ConsoleLibrary.SystemMemory,ConsoleLibrary.UsbDrive} : new[]{ConsoleLibrary.UsbDrive};
        var destination=await Choice("Install games",$"Where should the Switch install these {scan.Files.Count} packages?",choices);
        if(destination==null)return;
        var volume=snapshot.InstallTarget(destination);
        List<string> errors=[];int done=0,index=0;
        if(scan.Unreadable>0)errors.Add($"{scan.Unreadable} paths could not be read during folder scanning.");
        long processed=0,total=scan.Files.Sum(f=>f.Size);
        foreach(var file in scan.Files){
            Token.ThrowIfCancellationRequested();
            var prefix=$"File {++index}/{scan.Files.Count} · ";var name=Path.GetFileName(file.Path);bool active=true;
            status.Text=prefix+name;
            var stage=new Progress<string>(s=>{if(active)status.Text=prefix+s;});
            var progress=new Progress<UploadSample>(s=>{
                if(!active)return;
                bar.Value=total>0?Math.Clamp((processed+s.Bytes)*100d/total,0,100):0;
                status.Text=prefix+name+$" · {bar.Value:0}% · {s.BytesPerSecond/1048576d:0.0} MiB/s";
            });
            try{await client.Upload(volume,file.Path,false,stage,progress);done++;}
            catch(Exception e)when(PackageInstallQueue.CanReport(e)){errors.Add(name+" — "+e.GetBaseException().Message);}
            finally{active=false;processed+=file.Size;}
        }
        await ReadRemote(client);
        status.Text=$"{done}/{scan.Files.Count} installed. "+string.Join("\n",errors);
    }
    async Task SendPort()
    {
        var client=Connection;if(await Folder("Choose the folder containing the NRO") is not string path)return;
        var destination=await Choice("Send homebrew","Choose storage for "+Path.GetFileName(path),["SD card","USB drive"]);
        if(destination==null)return;
        string saved=await SwitchFolders.SendNro(client,snapshot?.PairedBrowsers==true,destination=="USB drive",path,
            new Progress<string>(s=>status.Text=s),Token);
        try{await ReadRemote(client);status.Text="NRO folder copied to "+saved;}
        catch(IOException){status.Text="NRO folder copied to "+saved+". Reconnect to refresh the NRO list.";}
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
    async Task ExportLibrary(){
        if(Connection is not PairedSwitch paired || snapshot?.SharedUsbAvailable!=true)throw new IOException("Connect a USB drive and pair with Switch Manager 0.2.64 or later.");
        if(!await Confirm("Export USB library","Save the library index on the shared USB drive?","Export"))return;
        await ReadRemote(paired);
        var path=await paired.ExportLibrary(snapshot!,Token);
        status.Text="Saved "+path+". On the second Switch open Install Games → Import shared USB library.";
    }
    async Task DeleteMod(){
        if(Connection is not PairedSwitch paired||remote.SelectedItem is not ModEntry{CanRemove:true} mod)return;
        if(!await Confirm("Delete mod",mod.Confirmation,"Delete"))return;
        try{await paired.RemoveMod(mod,Token);}
        finally{await ShowRemote();}
        status.Text="Removed "+mod.Address;
    }
    async Task SendMods(){
        if(Connection is not PairedSwitch paired || snapshot?.SharedUsbAvailable!=true)throw new IOException("Connect a USB drive and pair with Switch Manager 0.2.64 or later.");
        var folder=await Folder("Choose atmosphere, contents, or a game title-ID folder");if(folder==null)return;
        await SendModPaths([folder]);
    }
    async Task SendModPaths(string[] paths){
        if(Connection is not PairedSwitch paired || snapshot?.SharedUsbAvailable!=true)throw new IOException("Pair with Switch Manager to send mods.");
        var mods=await Task.Run(()=>SharedUsb.DroppedMods(paths,Token));
        if(!await Confirm("Send mods",$"Send and register mods for {mods.Count} game(s)? Close the affected games first.","Send"))return;
        foreach(var mod in mods)await paired.SendMod(mod,new Progress<string>(s=>status.Text=s),Token);
        await ReadRemote(paired);status.Text=$"Registered mods for {mods.Count} game(s). Restart the games to use them.";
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
                    string? digest=null;
                    if(temp!=null){
                        status.Text="Preparing "+title+"…";
                        digest=await Task.Run(()=>{var plan=GameFolderPreparation.Open(part.SourcePath,input,k,Token)??throw new IOException("Invalid compressed package.");plan.Write(input,temp,Token,_=>{});temp.Flush();return plan.VerifyAndGetDigest(temp,Token);});
                        ext=ext==".nsz"?".nsp":".xci";
                    }
                    var stream=temp??input;stream.Position=0;digest??=Convert.ToHexString(await SHA256.HashDataAsync(stream,Token)).ToLowerInvariant();stream.Position=0;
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


