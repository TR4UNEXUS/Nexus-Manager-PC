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
    readonly CheckBox remoteCompression = new() { Content = DirectPlayCompression.Label };
    const int DirectPlayTab=8;
    readonly List<string> directResults=[];
    readonly ComboBox category=new(){ItemsSource=new[]{"Switch games","NROs","Ticket Manager","USB Browser","Mods","SD Card Browser","Clean up","Saves","Direct Play"},SelectedIndex=0};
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
    void ClearBrowser(){directResults.Clear();sdDirectory.Clear();usbDirectory.Clear();listing=null;cleanup=null;browserBatch.Clear();}
    ISwitchConnection? link;
    ConsoleLibrary? snapshot;
    Control ConnectedPage()
    {
        var modButton=Button("Send mod folderâ€¦",SendMods);
        var deleteMod=Button("Delete modâ€¦",DeleteMod);
        var sendGame=Button("Install filesâ€¦",SendInstall);
        var folder=Button("Install foldersâ€¦",async()=>{
            var folders=await StorageProvider.OpenFolderPickerAsync(new(){Title="Choose package folders",AllowMultiple=true});
            await InstallPaths(folders.Select(f=>f.TryGetLocalPath()).OfType<string>().ToArray());
        });
        var networkExplorer=Button("Browse SMB / NFS…",BrowseNetworkGames);
        var direct=Button("Direct Playâ€¦",SendDirect);
        var export=Button("Export USB libraryâ€¦",ExportLibrary);
        var nro=Button("Send NRO folderâ€¦",SendPort);
        var remove=Button("Removeâ€¦",RemoveRemote);
        var cut=Button("Cut",()=>ClipFile(true));
        var copy=Button("Copy",()=>ClipFile(false));
        var deleteClean=Button("Delete selectedâ€¦",()=>RemoveCleanup(false));var deleteAllClean=Button("Delete allâ€¦",()=>RemoveCleanup(true));
        var deleteFile=Button("Deleteâ€¦",DeleteBrowserItem);
        var paste=Button("Paste",PasteFile);
        var upload=Button("Upload filesâ€¦",async()=>await DropBrowser(await Files("Upload to the current folder",["*"])));
        var up=Button("Up",async()=>{if(directory.Count>0)directory.RemoveAt(directory.Count-1);await ShowRemote();});
        var saveFiles=Button("View save files",ViewSaveFiles);
        var saveOut=Button("Back up to computer…",()=>ManageSave(false,false));
        var saveIn=Button("Restore from computer…",()=>ManageSave(true,false));
        var saveSD=Button("Restore SD backup…",()=>ManageSave(true,true));
        void Actions(){
            int tab=category.SelectedIndex;
            saveFiles.IsVisible=tab==7;saveFiles.IsEnabled=snapshot?.HasSaveFiles==true&&remote.SelectedItem is GameSave&&link is PairedSwitch;
            saveOut.IsVisible=saveIn.IsVisible=saveSD.IsVisible=tab==7;
            saveOut.IsEnabled=saveIn.IsEnabled=saveSD.IsEnabled=remote.SelectedItem is GameSave&&link is PairedSwitch&&snapshot?.HasGameSaves==true;
            deleteClean.IsVisible=deleteAllClean.IsVisible=tab==6;
            deleteClean.IsEnabled=cleanup!=null&&remote.SelectedItems?.Count>0;
            deleteAllClean.IsEnabled=cleanup?.Rows.Count>0;
            modButton.IsVisible=deleteMod.IsVisible=tab==4;
            deleteMod.IsEnabled=link is PairedSwitch && remote.SelectedItem is ModEntry{CanRemove:true};
            sendGame.IsVisible=folder.IsVisible=export.IsVisible=tab==0;
            networkExplorer.IsVisible=tab==DirectPlayTab;networkExplorer.IsEnabled=link is PairedSwitch;
            remoteCompression.IsVisible=tab==DirectPlayTab;
            direct.IsVisible=tab is 0 or DirectPlayTab;
            direct.IsEnabled=link is PairedSwitch && snapshot?.DirectUploads==true;
            nro.IsVisible=tab==1;remove.IsVisible=tab is 0 or 1 or 2;
            driveFilter.IsVisible=tab is 1 or 4;
            gameLocation.IsVisible=gameSort.IsVisible=tab==0;
            deleteFile.IsVisible=BrowserOpen;
            int selected = BrowserOpen && listing!=null ? remote.SelectedItems?.Count ?? 0 : 0;
            deleteFile.Content=selected>1?$"Delete ({selected})â€¦":"Deleteâ€¦";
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
        remote.DoubleTapped+=async (_,_)=>{if(!busy && remote.SelectedItem is GameSave && snapshot?.HasSaveFiles==true){await Run(ViewSaveFiles);return;}if(BrowserOpen && remote.SelectedItems?.Count==1 && remote.SelectedItem is RemoteFile { Folder:true } sub)
            await Run(async()=>{directory.Add(SwitchFolders.Part(sub.Name));try{await ShowRemote();}catch{directory.RemoveAt(directory.Count-1);await ShowRemote();throw;}});};
        var panel=Page(Stack(
            Row(Button("Find Switch",FindSwitch),devices,code,Button("Pair / connect",Connect),Button("Forget",Forget)),
            Row(ftp,Button("Connect FTP",async()=>{await ReadRemote(new SwitchFtp(ftp.Text??""));}),Button("USB cableâ€¦",OpenCable),Button("Open saved libraryâ€¦",OpenMap)),
            Row(category,gameLocation,gameSort,driveFilter,Button("Refresh",async()=>{if(BrowserOpen||category.SelectedIndex is 4 or 6 or 7 or DirectPlayTab)await ShowRemote();else await ReadRemote(Connection);}),up),
            Row(modButton,deleteMod,sendGame,folder,direct,remoteCompression,networkExplorer,export,nro,remove,cut,copy,paste,upload,deleteFile,deleteClean,deleteAllClean,saveFiles,saveOut,saveIn,saveSD)),remote);
        bool AcceptDrop()=>!busy&&link!=null&&(category.SelectedIndex==0||
            category.SelectedIndex==DirectPlayTab&&link is PairedSwitch&&snapshot?.DirectUploads==true||
            category.SelectedIndex==4&&link is PairedSwitch&&snapshot?.SharedUsbAvailable==true||
            BrowserOpen&&listing!=null&&link is PairedSwitch);
        // The Direct Play button is also visible on Switch games. A drop on that button
        // must stay in Direct Play instead of bubbling to the normal install queue.
        DragDrop.SetAllowDrop(direct,true);
        direct.AddHandler(DragDrop.DragOverEvent,(_,e)=>{
            e.DragEffects=!busy&&direct.IsEnabled&&e.DataTransfer.TryGetFiles()!=null?DragDropEffects.Copy:DragDropEffects.None;
            e.Handled=true;
        });
        direct.AddHandler(DragDrop.DropEvent,async (_,e)=>{
            e.Handled=true;
            var files=e.DataTransfer.TryGetFiles()?.Select(f=>f.TryGetLocalPath()).OfType<string>().ToArray();
            if(!busy&&direct.IsEnabled&&files is {Length:>0})await Run(()=>SendDirectPaths(files));
        });
        DragDrop.SetAllowDrop(panel,true);
        panel.AddHandler(DragDrop.DragOverEvent,(_,e)=>{e.DragEffects=AcceptDrop()&&e.DataTransfer.TryGetFiles()!=null?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;});
        panel.AddHandler(DragDrop.DropEvent,async (_,e)=>{
            if(!AcceptDrop())return;
            var paths=e.DataTransfer.TryGetFiles()?.Select(f=>f.TryGetLocalPath()).OfType<string>().ToArray();
            if(paths is not {Length:>0})return;
            e.Handled=true;
            await Run(()=>category.SelectedIndex switch{0=>InstallPaths(paths),DirectPlayTab=>SendDirectPaths(paths),4=>SendModPaths(paths),_=>DropBrowser(paths)});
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
        status.Text = $"Saved USB library Â· {rows.Count} games";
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
        if(!await Confirm("Forget Switch","Remove this computerâ€™s saved pairing?","Forget"))return;
        if(WifiTrust.Load()!=null)Preferences.Forget("switch-pairing");
        link=null;snapshot=null;ClearBrowser();remote.ItemsSource=null;browserActions?.Invoke();status.Text="Switch disconnected.";
    }
    async Task ReadRemote(ISwitchConnection client)
    {
        var next=ConsoleLibrary.Parse(await client.Library());try{await LibraryArtworkCache.Load(next,file=>client.Library(file),Token);}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Net.WebException or System.Net.Sockets.SocketException){next.Notices.Add("Some artwork could not be loaded.");}
        if(!ReferenceEquals(client,link))ClearBrowser();
        link=client;snapshot=next;await ShowRemote();
    }
    async Task ShowRemote()
    {
        if(snapshot==null)return;
        listing=null;visibleMods=null;remote.SelectionMode=BrowserOpen||category.SelectedIndex==6?SelectionMode.Multiple:SelectionMode.Single;browserActions?.Invoke();
        if(category.SelectedIndex==DirectPlayTab){
            remote.ItemTemplate=null;remote.ItemsSource=directResults.ToArray();
            status.Text=link is PairedSwitch && snapshot.DirectUploads
                ? "Drop NSP, NSZ, XCI or XCZ files or folders here to add games to HOME."
                : "Pair over Wi-Fi and connect a USB drive to use Direct Play.";
            return;
        }
        if(category.SelectedIndex==7){
            remote.ItemsSource=null;
            if(link is not PairedSwitch paired||!snapshot.HasGameSaves){status.Text="Pair over Wi-Fi with Switch Manager 0.2.71 or later to manage saves.";return;}
            status.Text="Reading game saves…";
            var saves=await paired.GameSaves(Token);
            remote.ItemTemplate=new FuncDataTemplate<GameSave>((s,_)=>{
                if(s==null)return null;
                var image=new Image{Width=36,Height=36};
                if(snapshot.Artwork.TryGetValue("g:"+s.Title,out var bytes))AttachArtwork(image,bytes);
                return Row(image,Stack(new TextBlock{Text=s.Name,FontWeight=FontWeight.Bold},Hint($"{s.User} · {Size(s.Bytes)} reserved · {s.Title}")));
            });
            remote.ItemsSource=saves;status.Text=$"{saves.Count} game saves"+(snapshot.HasSaveFiles?"":" · Switch Manager 0.2.72 or later is needed to view files.");browserActions?.Invoke();return;
        }
        if(category.SelectedIndex==6){
            cleanup=null;remote.ItemsSource=null;browserActions?.Invoke();
            if(link is not PairedSwitch paired||snapshot.PairedCleanup!=true){status.Text="Pair over Wi-Fi with Switch Manager 0.2.67 or later to scan.";return;}
            status.Text="Checking SD, USB, internal storage and ticketsâ€¦";
            cleanup=await paired.ScanCleanup(Token);
            remote.ItemTemplate=new FuncDataTemplate<CleanupRow>((r,_)=>r==null?null:Stack(new TextBlock{Text=r.Game,FontWeight=FontWeight.Bold},
                Hint($"{r.Kind} Â· {r.Location}"+(r.Ticket?"":$" Â· {Size(r.Bytes)}")+" Â· "+r.Id)));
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
            remote.ItemTemplate=new FuncDataTemplate<RemoteFile>((f,_)=>new TextBlock{Text=f==null?"":f.Folder?f.Name+"/":$"{f.Name}    {ExplorerItem.FileType(f.Name)}    {Size(f.Size)}"});
            remote.ItemsSource=children.OrderByDescending(x=>x.Folder).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
            status.Text=(sd?"SD:/":"USB:/")+string.Join("/",directory)+(browserBatch.Clipboard is {} clip?"   Â·   Clipboard: "+clip.Label : OperatingSystem.IsMacOS()?"   Â·   Command-click or Shift-click to select multiple items":"   Â·   Ctrl-click or Shift-click to select multiple items");browserActions?.Invoke();return;
        }
        if(category.SelectedIndex==4){
            remote.ItemsSource=null;
            if(!snapshot.ModFoldersAvailable){status.Text="Update Switch Manager to 0.2.65 or later to list mod folders.";return;}
            status.Text="Reading SD and USB mod foldersâ€¦";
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
            return Row(image,Stack(new TextBlock{Text=row.Name,FontWeight=FontWeight.Bold},Hint($"{LocationLabel(row.Location)}   {row.Detail}" + (row.Bytes > 0 ? "   Â·   " + Size(row.Bytes) : ""))));
        });
        var rows=(category.SelectedIndex==0?snapshot.InstalledGames(gameLocation.SelectedIndex,gameSort.SelectedIndex):
            snapshot.Rows.Where(x=>category.SelectedIndex switch{1=>((x.Kind is "nro" or "port") || snapshot.IsNroShortcut(x))&&ConsoleLibrary.MatchesDrive(x.Location,driveFilter.SelectedIndex),2=>x.Kind=="ticket",_=>false})
              .OrderByDescending(x=>x.Bytes).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase)).ToArray();
        remote.ItemsSource=rows;status.Text=$"{rows.Length} items. "+string.Join(" ",snapshot.Notices.Take(2));
    }
    async Task ViewSaveFiles(){
        if(remote.SelectedItem is not GameSave save||link is not PairedSwitch paired||snapshot?.HasSaveFiles!=true)return;
        status.Text="Reading save files for "+save.Name+"…";
        var listing=await paired.InspectSave(save,Token);
        status.Text=save.Name+" · "+listing.Summary;
        var dialog=new Window{Title=save.Name+" · Save files",Width=780,Height=480,MinWidth=390,MinHeight=250,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var grid=new Grid{Margin=new Avalonia.Thickness(16),RowDefinitions=new RowDefinitions("Auto,*,Auto"),RowSpacing=10};
        var list=new ListBox{ItemsSource=listing.Files,ItemTemplate=new FuncDataTemplate<SaveFileEntry>((f,_)=>f==null?null:Stack(
            new TextBlock{Text=f.Path,TextWrapping=TextWrapping.Wrap},Hint($"{f.Bytes:N0} bytes")))};
        var close=new Button{Content="Close",IsCancel=true};close.Click+=(_,_)=>dialog.Close();
        grid.Children.Add(new TextBlock{Text=save.User+" · "+listing.Summary});Grid.SetRow(list,1);grid.Children.Add(list);
        Grid.SetRow(close,2);grid.Children.Add(close);dialog.Content=grid;
        await dialog.ShowDialog(this);
    }
    async Task ManageSave(bool restore,bool onCard){
        if(remote.SelectedItem is not GameSave save||link is not PairedSwitch paired)return;
        string? folder=null;SaveCopy? copy=null;
        if(onCard){
            var backups=await paired.SaveCopies(save,Token);
            if(backups.Count==0){status.Text="No compatible backups for this player and game.";return;}
            var labels=backups.Select((b,i)=>$"{i+1}. {b.Label} · {b.Folder}").ToArray();
            var chosen=await Choice("Choose a save backup",save.Name+" · "+save.User,labels);
            if(chosen==null)return;copy=backups[Array.IndexOf(labels,chosen)];
        }else{
            folder=await Folder(restore?"Choose the Nexus backup folder containing backup.txt":"Choose where to keep the save backup");
            if(folder==null)return;
        }
        if(!restore){status.Text="Backing up "+save.Name+"…";status.Text="Backup saved to "+await paired.BackUpToComputer(save,folder!,Token);return;}
        if(!await Confirm("Restore save",$"Replace progress in {save.Name} for {save.User}? Close the game first. A backup of the current progress will be kept on the SD card.","Replace progress"))return;
        status.Text="Restoring "+save.Name+"…";
        status.Text=copy==null?await paired.RestoreFromComputer(save,folder!,Token):await paired.RestoreCopy(save,copy,Token);
    }
    void ShowModRows(ModFolders mods){
        var titles=snapshot!.Rows.Where(r=>r.Kind is "game" or "registeredGame").GroupBy(r=>r.Detail,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First().Name,StringComparer.OrdinalIgnoreCase);
        remote.ItemTemplate=new FuncDataTemplate<ModEntry>((m,_)=>{
            if(m==null)return null;
            var label=ModLabel.Identify(m,titles);
            var row=Stack(new TextBlock{Text=label.Name+" Â· "+label.Kind,FontWeight=FontWeight.Bold},
                Hint(label.Description),Hint(m.Address+"   Â·   "+(m.Size is long size?Size(size):"Size unavailable")));
            if(label.Evidence.Length!=0)ToolTip.SetTip(row,label.Evidence);
            return row;
        });
        var filtered=mods.Entries.Where(m=>ConsoleLibrary.MatchesDrive(m.Storage,driveFilter.SelectedIndex)).ToList();
        remote.ItemsSource=filtered;status.Text=$"{filtered.Count} entries Â· {mods.Summary}";
    }
    static string LocationLabel(string label) => label switch
    {
        "used" => "In use", "unused" => "Unused", "uncertain" => "Usage unknown",
        "registered" => "Title registered", "HOME" => "Location unknown", "Internal" => "Internal storage", _ => label
    };
    RemoteFile[] SelectedFiles() => remote.SelectedItems?.OfType<RemoteFile>().ToArray() ?? [];
    BrowserFeedback BrowserFeedback() => new(ConfirmBrowserSelection,text=>status.Text=text,ShowRemote);
    async Task RemoveCleanup(bool all){
        if(cleanup is not {} scan||link is not PairedSwitch paired)return;
        var items=all?scan.Rows.ToArray():remote.SelectedItems?.OfType<CleanupRow>().ToArray()??[];
        if(items.Length==0||!await ConfirmBrowserSelection("Clean up",scan.Prompt(items),items.Select(i=>i.Review).ToArray(),"Delete"))return;
        cleanup=null;remote.ItemsSource=null;browserActions?.Invoke();status.Text="The Switch is checking and removing the selected itemsâ€¦";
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
        status.Text="Upload complete Â· "+dest.Volume+":"+dest.Path;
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
            var prefix=$"File {++index}/{scan.Files.Count} Â· ";var name=Path.GetFileName(file.Path);bool active=true;
            status.Text=prefix+name;
            var stage=new Progress<string>(s=>{if(active)status.Text=prefix+s;});
            var progress=new Progress<UploadSample>(s=>{
                if(!active)return;
                bar.Value=total>0?Math.Clamp((processed+s.Bytes)*100d/total,0,100):0;
                status.Text=prefix+name+$" Â· {bar.Value:0}% Â· {s.BytesPerSecond/1048576d:0.0} MiB/s";
            });
            try{await client.Upload(volume,file.Path,false,stage,progress,index,scan.Files.Count);done++;}
            catch(Exception e)when(PackageInstallQueue.CanReport(e)){errors.Add(name+" â€” "+e.GetBaseException().Message);}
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
        status.Text="Saved "+path+". On the second Switch open Install Games â†’ Import shared USB library.";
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
        foreach(var mod in mods)SharedUsb.CheckModIndex(mod,snapshot?.LargeUsbMods==true);
        if(!await Confirm("Send mods",$"Send and register mods for {mods.Count} game(s)? Close the affected games first.","Send"))return;
        int firstFile=1,totalFiles=mods.Sum(mod=>mod.Files.Count);
        foreach(var mod in mods){
            await paired.SendMod(mod,new Progress<string>(s=>status.Text=s),Token,firstFile,totalFiles);
            firstFile+=mod.Files.Count;
        }
        await ReadRemote(paired);status.Text=$"Registered mods for {mods.Count} game(s). Restart the games to use them.";
    }
    async Task SendDirect()
    {
        var paths=await Files("Choose Direct Play packages",["*.nsp","*.nsz","*.xci","*.xcz"]);if(paths.Length==0)return;
        await SendDirectPaths(paths);
    }
    async Task SendDirectPaths(string[] paths)
    {
        if(Connection is not PairedSwitch paired||snapshot?.DirectUploads!=true)throw new IOException("Pair over Wi-Fi with Switch Manager 0.2.63 or later for Direct Play.");
        category.SelectedIndex=DirectPlayTab;
        await ShowRemote();
        status.Text="Looking for Direct Play games...";
        var token=Token;
        var scan=await Task.Run(()=>PackageDiscovery.Scan(paths,[],token,directPlay:true),token);
        if(scan.Files.Count==0){
            status.Text="No readable NSP, NSZ, XCI or XCZ files found. Drop game files or a folder containing them.";
            return;
        }
        var k=RememberedKeys.Current.Open(KeyFile);var selected=new List<GameFolderPackage>();List<string> errors=[];
        directResults.Clear();
        if(scan.Unreadable>0)errors.Add($"{scan.Unreadable} paths could not be read.");
        foreach(var p in scan.Files.Select(file=>file.Path))try{selected.Add(await Task.Run(()=>GameFolderMetadata.Read(p,k,Token)));}catch(Exception e)when(PackageInstallQueue.CanReport(e)){errors.Add(Path.GetFileName(p)+" â€” "+e.Message);}
        if(selected.Count==0){await ShowRemote();status.Text=string.Join("\n",errors);return;}
        bool beta = remoteCompression.IsChecked==true;
        if(beta && !await Confirm(DirectPlayCompression.Label,DirectPlayCompression.Help,"Continue"))return;
        var stage = new Progress<string>(s => status.Text = s);
        var root=await paired.Browse([]);var folders=root.Any(f=>f.Folder && f.Name.Equals("Games",StringComparison.OrdinalIgnoreCase))?await paired.Browse(["Games"]):[];
        int done=0;
        if(!beta && selected.GroupBy(p=>p.FamilyId).Any(g=>g.Count()>256) &&
            !await Confirm("Large Direct Play game",GameFolderWriter.CapacityHelp,"Continue"))return;
        int familyCount=selected.Select(p=>p.FamilyId).Distinct().Count();
        int nextFile=1;
        foreach(var group in selected.GroupBy(p=>p.FamilyId)){
            int fileIndex=nextFile;
            nextFile+=beta ? 1 : group.Count();
            string title=GameFolderWriter.SuggestedName(group), family=group.Key.ToString("X16"), suffix=" ["+family+"]";
            try{
                var matches=folders.Where(f=>f.Folder && f.Name.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)).ToArray();
                if(matches.Length>1)throw new IOException("Multiple game folders match this title.");
                var folder=matches.FirstOrDefault()?.Name??title+suffix;
                using var job = beta ? new CompressionJob() : null;
                if (!beta && group.Count()>GameFolderWriter.MaxPackages)
                    throw new IOException($"Select up to {GameFolderWriter.MaxPackages:N0} packages per game, including the base, update and DLC.");
                IReadOnlyList<GameFolderPackage> parts = group.ToArray();
                if (job != null) {
                    parts = [await DirectPlayCompression.Prepare(job, parts, k, KeyFile, stage, token)];
                    if (matches.Length == 1) {
                        var existing = await paired.Browse(["Games", folder]);
                        var game = parts[0].Games.OrderBy(g=>g.Id).First();
                        var filename = $"{game.Id:X16} [v{game.Version}].nsp";
                        if (existing.Any(f => f.Folder || !f.Name.Equals(filename,StringComparison.OrdinalIgnoreCase)))
                            throw new IOException("This game folder contains other files. Use a fresh destination for the compressed copy.");
                    }
                }
                foreach(var part in parts){
                    var compressed=Path.GetExtension(part.SourcePath).ToLowerInvariant() is ".nsz" or ".xcz";
                    status.Text=(compressed?"Converting on this PC · ":"Checking on this PC · ")+title;
                    bar.Value=0;
                    using var package=await Task.Run(()=>DirectUploadPackage.Prepare(part,k,Token),Token);
                    long size=package.Content.Length;
                    status.Text="Waiting for the Switch · "+title;
                    bool active=true;
                    var progress=new Progress<UploadSample>(s=>{
                        if(!active)return;
                        bar.Value=Math.Clamp(100d*s.Bytes/size,0,100);
                        status.Text=s.DirectPlayStatus(title,size);
                    });
                    var game=part.Games.OrderBy(g=>g.Id).First();
                    try{
                        await paired.SendDirect(folder,family,$"{game.Id:X16} [v{game.Version}]{package.Extension}",
                            package.Content,package.Digest,progress,Token,
                            ()=>status.Text="Checking the existing file on Switch USB · "+title,fileIndex++,beta ? familyCount : selected.Count);
                    }finally{active=false;}
                }
                status.Text="Adding "+title+" to HOME…";
                await paired.LinkDirect(family,folder,Token);done++;
                directResults.Add(title+" - Ready on HOME");
            }catch(Exception e)when(PackageInstallQueue.CanReport(e)){directResults.Add(title+" - Needs attention");errors.Add(title+" â€” "+e.Message);}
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


