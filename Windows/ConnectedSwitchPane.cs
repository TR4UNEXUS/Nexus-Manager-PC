using Nexus.Pc;
using System.Text;

namespace Nexus.Desktop;

internal sealed partial class ConnectedSwitchPane : UserControl
{
    readonly ComboBox transport=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=190};
    readonly TextBox address=new(){PlaceholderText="Address shown on Switch",AccessibleName="Switch address",Width=204};
    readonly Label message=new(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
    readonly ProgressBar uploadBar=new(){Dock=DockStyle.Bottom,Height=8,Maximum=1000,Visible=false,AccessibleName="Overall Wi-Fi upload progress"};
    readonly ListView rows=new NexusTable{Dock=DockStyle.Fill,View=View.Details,ShowItemToolTips=true,FullRowSelect=true,MultiSelect=false,HideSelection=false};
    readonly FlowLayoutPanel actions=new(){Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
    enum LibraryView { Games, Nros, DirectPlay, Mods, Tickets, Browser, SdBrowser, Cleanup, Saves }
    readonly Button saveFiles,saveExport,saveImport,saveRestore,saveRefresh;
    List<GameSave>? gameSaves;
    LibraryView view=LibraryView.Games;
    readonly Dictionary<LibraryView,WorkspaceTab> tabs=[];
    ImageList? artImages;
    readonly Dictionary<string,int> artIndices=new(StringComparer.Ordinal);
    readonly WorkspaceEmpty welcome=new(WorkspaceIcon.Connection);
    readonly FlowLayoutPanel views=new(){Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=true};
    readonly List<string> usbPath=[],sdPath=[];
    List<string> path=>view==LibraryView.SdBrowser?sdPath:usbPath;
    bool InBrowser=>view is LibraryView.Browser or LibraryView.SdBrowser;
    readonly ComboBox driveFilter=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=154,AccessibleName="Filter by drive"};
    readonly ComboBox gameLocation=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=154,AccessibleName="Filter games by storage"};
    readonly ComboBox gameSort=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=167,AccessibleName="Sort installed games"};
    readonly Button rescanCleanup,deleteClean,deleteAllClean;
    CleanupInventory? cleanup;
    readonly Button deleteFile;
    readonly Button cutFile,copyFile,pasteFile,uploadFiles,installFolder;
    RemoteDirectory? browserDirectory;
    readonly BrowserBatch browserBatch = new();
    ModFolders? modFolders;
    readonly Button refreshMods,deleteMod;
    readonly Button remove,removeFolder,up,sendGame,sendPort,sendDirect,networkExplorer,sendMods,exportLibrary;
    readonly FlowLayoutPanel top=new(){AutoSize=true,Dock=DockStyle.Fill};
    readonly Button connect,openMap,disconnect;
    readonly Label libraryTitle=new(){AutoSize=true,Anchor=AnchorStyles.Left,Margin=new Padding(3,6,9,3)};
    ISwitchConnection? connection;
    ConsoleLibrary? catalog;
    bool browsing,bulkSelecting;
    public bool Busy{get;private set;}
    public event Action? BusyChanged;
    public event Action<bool>? ConnectionChanged;
    bool shownConnected;
    public ConnectedSwitchPane(){
        Dock=DockStyle.Fill;Padding=new Padding(12,8,12,4);
        if(NexusTheme.Enabled){
            BackColor=NexusTheme.Background;ForeColor=NexusTheme.Text;
            foreach(var entry in new Control[]{address,transport,gameLocation,gameSort,driveFilter}){
                entry.BackColor=NexusTheme.Header;entry.ForeColor=NexusTheme.Text;NexusTheme.NativeDark(entry);
            }
        }
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(var style in new[]{new RowStyle(SizeType.AutoSize),new RowStyle(SizeType.AutoSize),new RowStyle(SizeType.Percent,100),new RowStyle(SizeType.AutoSize),new RowStyle(SizeType.Absolute,42)})grid.RowStyles.Add(style);
        top.AccessibleName="Connect to your Switch";
        transport.Items.AddRange(["Automatic Wi-Fi","USB cable","Manual FTP"]);transport.SelectedIndex=0;
        transport.SelectedIndexChanged+=(_,_)=>{address.Visible=transport.SelectedIndex==2;Reset();};
        address.TextChanged+=(_,_)=>Reset();
        connect=Button("Connect",Connect);openMap=Button("Open saved USB library…",OpenMap);
        disconnect=Button("Close library",()=>{pauseAutomatic=true;Reset();return Task.CompletedTask;});
        forget=Button("Forget Switch",ForgetSwitch);
        top.Controls.AddRange([libraryTitle,transport,address,connect,openMap,disconnect,forget]);
        gameLocation.Items.AddRange(ConsoleLibrary.GameLocations);gameLocation.SelectedIndex=0;
        gameSort.Items.AddRange(ConsoleLibrary.GameSorts);gameSort.SelectedIndex=0;
        gameLocation.SelectedIndexChanged+=(_,_)=>{if(view==LibraryView.Games&&catalog!=null)ShowRows();};
        gameSort.SelectedIndexChanged+=(_,_)=>{if(view==LibraryView.Games&&catalog!=null)ShowRows();};
        driveFilter.Items.AddRange(ConsoleLibrary.GameLocations[..3]);driveFilter.SelectedIndex=0;
        driveFilter.SelectedIndexChanged+=(_,_)=>{if(catalog!=null&&view is LibraryView.Nros or LibraryView.Mods)ShowRows();};
        top.Controls.AddRange([gameLocation,gameSort,driveFilter]);
        grid.Controls.Add(top,0,0);
        foreach(var (section,label,icon) in new[]{
            (LibraryView.Games,"Switch games",WorkspaceIcon.Library),(LibraryView.Nros,"NROs",WorkspaceIcon.Homebrew),
            (LibraryView.DirectPlay,"Direct Play",WorkspaceIcon.Play),(LibraryView.Mods,"Mods",WorkspaceIcon.Hats),
            (LibraryView.Saves,"Saves",WorkspaceIcon.Folder),(LibraryView.Tickets,"Ticket Manager",WorkspaceIcon.Ticket),(LibraryView.Browser,"USB browser",WorkspaceIcon.Folder),(LibraryView.SdBrowser,"SD Card Browser",WorkspaceIcon.Folder),(LibraryView.Cleanup,"Clean up",WorkspaceIcon.Formatter)}){
            var tab=new WorkspaceTab(label,icon,()=>_ = SelectView(section)){
                Dock=DockStyle.None,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new Padding(0,2,8,4)
            };
            tab.AllowDrop=true;
            tab.DragEnter+=(_,e)=>{if(CanDropOn(section)&&e.Data?.GetDataPresent(DataFormats.FileDrop)==true)e.Effect=e.AllowedEffect&DragDropEffects.Copy;};
            tab.DragDrop+=async (_,e)=>{
                if(!CanDropOn(section)||e.Data?.GetData(DataFormats.FileDrop) is not string[] files)return;
                await SelectView(section);
                if(view==section)await DropItems(files);
            };
            tabs.Add(section,tab);views.Controls.Add(tab);
        }
        up=Button("Up a folder",async()=>{if(path.Count>0)path.RemoveAt(path.Count-1);await ListFiles();});views.Controls.Add(up);grid.Controls.Add(views,0,1);
        rows.Columns.Add("Name",400);rows.Columns.Add("Type",90);rows.Columns.Add("Storage / status",170);rows.Columns.Add("Size",100);rows.Columns.Add("ID or location",280);
        rows.Resize+=(_,_)=>FitLibraryColumns();
        rows.SelectedIndexChanged+=(_,_)=>Ready();
        rows.KeyDown+=(_,e)=>{
            if(Busy||(!InBrowser&&view!=LibraryView.Cleanup)||!e.Control||e.KeyCode!=Keys.A)return;
            e.SuppressKeyPress=true;
            rows.BeginUpdate();
            bulkSelecting=true;
            try{foreach(ListViewItem row in rows.Items)row.Selected=true;}
            finally{bulkSelecting=false;rows.EndUpdate();Ready();}
        };
        rows.DoubleClick+=async (_,_)=>{if(!Busy&&Selected is GameSave&&catalog?.HasSaveFiles==true){await Run(ViewSaveFiles);return;}if(!Busy&&Selected is RemoteFile{Folder:true} f)await Run(async()=>{path.Add(SwitchFolders.Part(f.Name));try{await ListFiles();}catch{path.RemoveAt(path.Count-1);throw;}});};
        var body=new Panel{Dock=DockStyle.Fill};body.Controls.Add(rows);body.Controls.Add(welcome);
        grid.Controls.Add(body,0,2);
        sendGame=Button("Install files…",Install);
        installFolder=Button("Install folder…",async()=>{
            using var picker=new FolderBrowserDialog{Description="Choose a folder of Switch packages, including its subfolders"};
            if(picker.ShowDialog(this)==DialogResult.OK)await InstallPaths([picker.SelectedPath]);
        });
        deleteFile=Button("Delete…",DeleteBrowserItem);
        cutFile=Button("Cut",()=>Clip(true));copyFile=Button("Copy",()=>Clip(false));
        pasteFile=Button("Paste",Paste);uploadFiles=Button("Upload files…",async()=>{
            using var pick=new OpenFileDialog{Title="Upload files to the current folder",Multiselect=true};
            if(pick.ShowDialog(this)==DialogResult.OK)await BrowserUpload(pick.FileNames);
        });sendPort=Button("Send NRO folder…",Port);
        remove=Button("Request deletion…",()=>Delete());
        removeFolder=Button("Delete app folder…",()=>Delete(true));
        sendDirect=Button("Upload games to USB…",DirectUpload);
        networkExplorer=Button("Browse SMB / NFS…",BrowseNetworkGames);
        sendMods=Button("Send mod folder…",SendMods);
        refreshMods=Button("Refresh mods",LoadMods);
        deleteMod=Button("Delete mod…",DeleteMod);
        exportLibrary=Button("Export USB library…",ExportLibrary);
        rescanCleanup=Button("Scan again",ScanCleanup);
        deleteClean=Button("Delete selected…",()=>RemoveCleanup(false));deleteAllClean=Button("Delete all…",()=>RemoveCleanup(true));
        saveFiles=Button("View save files",ViewSaveFiles);
        saveExport=Button("Back up to computer…",()=>ManageSave(false,false));
        saveImport=Button("Restore from computer…",()=>ManageSave(true,false));
        saveRestore=Button("Restore SD backup…",()=>ManageSave(true,true));
        saveRefresh=Button("Refresh saves",LoadSaves);
        actions.Controls.AddRange([saveFiles,saveExport,saveImport,saveRestore,saveRefresh,rescanCleanup,deleteClean,deleteAllClean,sendGame,installFolder,cutFile,copyFile,pasteFile,uploadFiles,deleteFile,sendPort,sendDirect,networkExplorer,sendMods,refreshMods,deleteMod,exportLibrary,remove,removeFolder]);grid.Controls.Add(actions,0,3);var status=new Panel{Dock=DockStyle.Fill};status.Controls.Add(message);status.Controls.Add(uploadBar);grid.Controls.Add(status,0,4);Controls.Add(grid);Reset();
        rows.AllowDrop=true;
        rows.DragEnter+=(_,e)=>{if(AcceptsDrops&&e.Data?.GetDataPresent(DataFormats.FileDrop)==true)e.Effect=DragDropEffects.Copy;};
        rows.DragDrop+=async (_,e)=>{if(e.Data?.GetData(DataFormats.FileDrop) is string[] paths)await DropItems(paths);};
    }
    Button Button(string text,Func<Task> work)=>LibraryWindow.ButtonFor(text,async()=>await Run(work));
    object? Selected=>rows.SelectedItems.Count==1?rows.SelectedItems[0].Tag:null;
    async Task SelectView(LibraryView next){
        if(Busy||catalog==null||next==view)return;
        var previous=view;view=next;
        if(InBrowser)await Run(async()=>{
            try{await ListFiles();}catch{view=previous;if(InBrowser)await ListFiles();else ShowRows();throw;}
        });else if(next==LibraryView.Saves)await Run(LoadSaves);else if(next==LibraryView.Mods)await Run(LoadMods);else ShowRows();
    }
    async Task<ConsoleLibrary> ReadLibrary(ISwitchConnection link){
        var result=ConsoleLibrary.Parse(await link.Library());
        try{await LibraryArtworkCache.Load(result,file=>link.Library(file),lifetime.Token);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Net.WebException or System.Runtime.InteropServices.COMException or System.Net.Sockets.SocketException or InvalidDataException){result.Notices.Add("Some artwork could not be loaded.");}
        return result;
    }
    void BindArtwork(){
        rows.SmallImageList=null;artImages?.Dispose();artImages=null;artIndices.Clear();
        if(catalog==null)return;
        int side=Math.Clamp(LogicalToDeviceUnits(32),24,64);
        var images=new ImageList{ColorDepth=ColorDepth.Depth32Bit,ImageSize=new Size(side,side)};
        _=images.Handle;
        foreach(var symbol in new[]{WorkspaceIcon.Library,WorkspaceIcon.Homebrew,WorkspaceIcon.Hats}){
            using var tile=new Bitmap(side,side);using var graphics=Graphics.FromImage(tile);
            graphics.Clear(Color.Transparent);WorkspaceArt.Draw(graphics,new(3,3,side-6,side-6),symbol,WorkspaceArt.Tint(symbol));
            images.Images.Add(tile);
        }
        foreach(var (key,bytes) in catalog.Artwork){
            using var image=UsbLibraryPane.Thumbnail(bytes,side);if(image==null)continue;
            artIndices[key]=images.Images.Count;images.Images.Add(image);
        }
        artImages=images;
    }
    void Reset(){
        connection=null;catalog=null;gameSaves=null;modFolders=null;browserBatch.Clear();browserDirectory=null;cleanup=null;sdPath.Clear();usbPath.Clear();directResults.Clear();rows.Items.Clear();path.Clear();view=LibraryView.Games;BindArtwork();
        browsing=false;
        welcome.SetMessage(trust!=null&&transport.SelectedIndex==0?"Looking for your paired Switch":"Connect your Switch",transport.SelectedIndex switch{
            0 when trust!=null=>"Open Nexus Manager on your Switch and keep both devices on the same network.",
            0=>"On Switch, open Library & storage → Connect a PC → Pair a PC over Wi-Fi.",
            1=>"On Switch, open Library & storage → Connect a PC → USB cable.",
            _=>"On Switch, open Library & storage → Connect a PC → Wi-Fi / FTP."});
        message.Text=transport.SelectedIndex switch{0 when pauseAutomatic=>"Automatic connection paused. Select Find Switch to reconnect.",
            0 when trust!=null=>"Your paired Switch will connect automatically.",0=>"Pair once. Next time, just open both apps.",
            1=>"Use a USB data cable.",_=>"Enter the address shown on the Switch, then select Connect."};
        Ready();
    }
    void Ready(){
        if(remove==null||bulkSelecting)return;
        bool connected=connection!=null;
        bool loaded=catalog!=null;
        transport.Visible=connect.Visible=openMap.Visible=!loaded;
        address.Visible=!loaded&&transport.SelectedIndex==2;connect.Text=transport.SelectedIndex==0?"Find Switch":"Connect";
        forget.Visible=trust!=null&&(!loaded||connection is PairedSwitch);
        disconnect.Visible=libraryTitle.Visible=loaded;
        libraryTitle.Text=connection switch{PairedSwitch=>"Paired Switch · Wi-Fi",SwitchFtp=>"Switch library over Wi-Fi",SwitchCable=>"Switch library over USB cable",_=>"Saved USB library"};
        welcome.Visible=!loaded;rows.Visible=loaded;views.Visible=connected;actions.Visible=connected;
        if(welcome.Visible)welcome.BringToFront();
        if(shownConnected!=connected){shownConnected=connected;ConnectionChanged?.Invoke(connected);}
        foreach(var (section,tab) in tabs)tab.Selected=section==view;
        driveFilter.Visible=loaded&&view is LibraryView.Nros or LibraryView.Mods;
        gameLocation.Visible=gameSort.Visible=loaded&&view==LibraryView.Games;
        gameLocation.Enabled=gameSort.Enabled=!Busy;
        saveFiles.Visible=view==LibraryView.Saves;
        saveFiles.Enabled=!Busy&&Selected is GameSave&&connection is PairedSwitch&&catalog?.HasSaveFiles==true;
        saveImport.Visible=saveExport.Visible=saveRestore.Visible=saveRefresh.Visible=view==LibraryView.Saves;
        saveRefresh.Enabled=!Busy&&connection is PairedSwitch&&catalog?.HasGameSaves==true;
        saveImport.Enabled=saveExport.Enabled=saveRestore.Enabled=saveRefresh.Enabled&&Selected is GameSave;
        bool clean=view==LibraryView.Cleanup;
        rescanCleanup.Visible=deleteClean.Visible=deleteAllClean.Visible=clean;
        rescanCleanup.Enabled=!Busy&&connection is PairedSwitch&&catalog?.PairedCleanup==true;
        deleteClean.Enabled=!Busy&&clean&&cleanup!=null&&rows.SelectedItems.Count>0;
        deleteAllClean.Enabled=!Busy&&clean&&cleanup?.Rows.Count>0;
        up.Visible=browsing;
        bool writable=InBrowser&&browserDirectory!=null&&connection is PairedSwitch&&catalog?.PairedBrowsers==true;
        cutFile.Visible=copyFile.Visible=pasteFile.Visible=uploadFiles.Visible=InBrowser;
        deleteFile.Visible=InBrowser;
        int selected = writable ? rows.SelectedItems.Count : 0;
        deleteFile.Text = selected > 1 ? $"Delete ({selected})…" : "Delete…";
        cutFile.Text = selected > 1 ? $"Cut ({selected})" : "Cut";
        deleteFile.Enabled=!Busy&&writable&&catalog?.BrowserDeletion==true&&selected>0;
        cutFile.Enabled=copyFile.Enabled=!Busy&&writable&&selected>0;
        pasteFile.Enabled=!Busy&&writable&&browserBatch.Clipboard!=null;
        uploadFiles.Enabled=!Busy&&writable;
        installFolder.Visible=view==LibraryView.Games;installFolder.Enabled=!Busy&&connected;
        refreshMods.Visible=deleteMod.Visible=view==LibraryView.Mods;
        refreshMods.Enabled=!Busy&&catalog?.ModFoldersAvailable==true;
        deleteMod.Enabled=!Busy&&connection is PairedSwitch && Selected is ModEntry{CanRemove:true};
        sendMods.Visible=view==LibraryView.Mods;exportLibrary.Visible=view==LibraryView.Games;
        sendMods.Enabled=exportLibrary.Enabled=!Busy && connection is PairedSwitch && catalog?.SharedUsbAvailable==true;
        sendGame.Visible=view==LibraryView.Games;sendPort.Visible=view==LibraryView.Nros;
        remove.Visible=connected&&(view is LibraryView.Games or LibraryView.Tickets or LibraryView.Nros);
        removeFolder.Visible=view==LibraryView.Nros&&Selected is ConsoleLibraryRow{Kind:"nro",NroFolder:true};
        removeFolder.Enabled=!Busy&&connected;
        networkExplorer.Visible=view==LibraryView.DirectPlay;networkExplorer.Enabled=!Busy && connection is PairedSwitch;
        sendDirect.Visible=view==LibraryView.DirectPlay;sendDirect.Enabled=!Busy&&connection is PairedSwitch&&catalog?.DirectUploads==true;
        remove.Text=Selected is ConsoleLibraryRow{Kind:"nro"}?"Delete NRO file…":connection is PairedSwitch && Selected is ConsoleLibraryRow{Kind:"game"}?"Delete game…":"Request deletion…";
        remove.Enabled=!Busy&&connection!=null&&Selected is ConsoleLibraryRow{CanRequest:true};
        up.Enabled=!Busy&&browsing&&path.Count>0;sendGame.Enabled=sendPort.Enabled=!Busy&&connection!=null;
    }
    async Task Run(Func<Task> action){
        if(Busy)return;Busy=true;BusyChanged?.Invoke();Ready();
        top.Enabled=false;views.Enabled=false;
        try{await action();}
        catch(Exception e){message.Text=e.GetBaseException().Message;MessageBox.Show(this,message.Text,"Connected Switch",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        finally{top.Enabled=true;views.Enabled=true;Busy=false;Ready();BusyChanged?.Invoke();}
    }
    async Task Connect(){
        Reset();
        if(transport.SelectedIndex==0){pauseAutomatic=false;message.Text="Looking for your Switch…";await FindOrPair();return;}
        message.Text="Reading the Switch library…";
        ISwitchConnection link=transport.SelectedIndex==2?new SwitchFtp(address.Text):new SwitchCable();
        var found=await ReadLibrary(link);catalog=found;connection=link;view=LibraryView.Games;BindArtwork();ShowRows();
    }
    async Task OpenMap(){
        using var chooser=new FolderBrowserDialog{Description="Choose the root of the Nexus USB drive"};
        if(chooser.ShowDialog(this)!=DialogResult.OK)return;
        var entries=await Task.Run(()=>ConsoleLibrary.MountedMap(chooser.SelectedPath));
        connection=null;catalog=new("",entries,[]);view=LibraryView.Games;path.Clear();BindArtwork();ShowRows();
    }
    async Task LoadSaves(){
        gameSaves=null;ShowRows();
        if(connection is not PairedSwitch paired||catalog?.HasGameSaves!=true)return;
        gameSaves=await paired.GameSaves(lifetime.Token);ShowRows();
    }
    async Task ViewSaveFiles(){
        if(Selected is not GameSave save||connection is not PairedSwitch paired||catalog?.HasSaveFiles!=true)return;
        message.Text="Reading save files for "+save.Name+"…";
        var listing=await paired.InspectSave(save,lifetime.Token);
        message.Text=save.Name+" · "+listing.Summary;
        using var dialog=new Form{Text=save.Name+" · Save files",StartPosition=FormStartPosition.CenterParent,Size=new(780,480),MinimumSize=new(450,280)};
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=3,ColumnCount=1,Padding=new(12)};
        grid.RowStyles.Add(new(SizeType.AutoSize));grid.RowStyles.Add(new(SizeType.Percent,100));grid.RowStyles.Add(new(SizeType.AutoSize));
        var heading=new Label{AutoSize=true,Text=save.User+" · "+listing.Summary,Margin=new Padding(3,3,3,10)};
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,VirtualMode=true};
        list.Columns.Add("Save file",505);list.Columns.Add("Size in bytes",150,HorizontalAlignment.Right);
        list.RetrieveVirtualItem+=(_,e)=>{var f=listing.Files[e.ItemIndex];e.Item=new ListViewItem([f.Path,f.Bytes.ToString("N0")]);};
        list.Resize+=(_,_)=>list.Columns[0].Width=Math.Max(180,list.ClientSize.Width-list.Columns[1].Width-SystemInformation.VerticalScrollBarWidth-4);
        list.VirtualListSize=listing.Files.Count;
        var close=new Button{Text="Close",DialogResult=DialogResult.OK,AutoSize=true,Anchor=AnchorStyles.Right};
        grid.Controls.Add(heading,0,0);grid.Controls.Add(list,0,1);grid.Controls.Add(close,0,2);
        dialog.Controls.Add(grid);dialog.CancelButton=close;dialog.ShowDialog(this);
    }
    async Task ManageSave(bool restore,bool onCard){
        if(Selected is not GameSave save||connection is not PairedSwitch paired)return;
        var token=lifetime.Token;
        SaveCopy? copy=null;string? folder=null;
        if(onCard){
            var backups=await paired.SaveCopies(save,token);
            if(backups.Count==0){message.Text="No compatible backups for this player and game.";return;}
            using var dialog=new Form{Text="Choose a save backup",StartPosition=FormStartPosition.CenterParent,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog};
            var layout=new FlowLayoutPanel{AutoSize=true,FlowDirection=FlowDirection.TopDown,Padding=new Padding(12)};
            var list=new ComboBox{Width=420,DropDownStyle=ComboBoxStyle.DropDownList};
            list.Items.AddRange(backups.Select(b=>(object)(b.Label+" · "+b.Folder)).ToArray());list.SelectedIndex=0;
            var buttons=new FlowLayoutPanel{AutoSize=true};var choose=new Button{Text="Choose",DialogResult=DialogResult.OK};var cancel=new Button{Text="Cancel",DialogResult=DialogResult.Cancel};
            buttons.Controls.AddRange([choose,cancel]);layout.Controls.AddRange([new Label{AutoSize=true,Text=save.Name+" · "+save.User},list,buttons]);
            dialog.Controls.Add(layout);dialog.AcceptButton=choose;dialog.CancelButton=cancel;
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;copy=backups[list.SelectedIndex];
        }else{
            using var picker=new FolderBrowserDialog{Description=restore?"Choose the Nexus backup folder containing backup.txt":"Choose where to keep your save backup",UseDescriptionForTitle=true};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;folder=picker.SelectedPath;
        }
        if(!restore){message.Text="Backing up "+save.Name+"…";message.Text="Backup saved to "+await paired.BackUpToComputer(save,folder!,token);return;}
        if(MessageBox.Show(this,$"Replace progress in {save.Name} for {save.User}? Close the game first. A backup of the current progress will be kept on the SD card.","Restore save",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        message.Text="Restoring "+save.Name+"…";
        message.Text=copy==null?await paired.RestoreFromComputer(save,folder!,token):await paired.RestoreCopy(save,copy,token);
    }
    static string Bytes(long value)=>value>=1024L*1024*1024?$"{value/(1024d*1024*1024):0.00} GiB":$"{value/(1024d*1024):0.0} MiB";
    void FitLibraryColumns(){
        int width=rows.ClientSize.Width;
        if(width<100||rows.Columns.Count<5)return;
        bool mods=rows.Columns.Count==6;
        rows.Columns[0].Width=mods?Math.Clamp(width/5,160,290):Math.Clamp(width*36/100,185,450);
        rows.Columns[4].Width=Math.Max(mods?220:160,width-rows.Columns.Cast<ColumnHeader>().Where((_,i)=>i!=4).Sum(c=>c.Width)-2);
    }
    void UseModColumns(bool enabled){
        if(enabled && rows.Columns.Count==5){
            rows.Columns.Add("Title ID",180);
            rows.Columns[1].Width=150;rows.Columns[2].Width=75;
        }else if(!enabled && rows.Columns.Count==6){
            rows.Columns.RemoveAt(5);rows.Columns[1].Width=90;rows.Columns[2].Width=170;
        }
        rows.Columns[1].Text="Type";rows.Columns[3].Text="Size";
        FitLibraryColumns();
    }
    void ShowRows(){
        browsing=false;rows.MultiSelect=false;rows.BeginUpdate();
        try{
            rows.Items.Clear();if(catalog==null)return;
            UseModColumns(view==LibraryView.Mods);
            if(view==LibraryView.Saves){
                rows.SmallImageList=artImages;rows.Columns[0].Text="Game";rows.Columns[2].Text="Player";rows.Columns[3].Text="Reserved";rows.Columns[3].Width=100;rows.Columns[4].Text="Title ID";
                if(gameSaves!=null)foreach(var save in gameSaves)
                    rows.Items.Add(new ListViewItem([save.Name,"Save",save.User,Bytes(save.Bytes),save.Title],artIndices.GetValueOrDefault("g:"+save.Title,0)){Tag=save});
                message.Text=gameSaves!=null?$"{gameSaves.Count} game saves"+(catalog.HasSaveFiles?"":" · Switch Manager 0.2.72 or later is needed to view files."):connection is PairedSwitch && catalog.HasGameSaves?"Reading game saves…":"Pair over Wi-Fi with Switch Manager 0.2.71 or later to manage saves.";
                return;
            }
            if(view==LibraryView.Cleanup){
                rows.MultiSelect=true;rows.SmallImageList=null;
                rows.Columns[0].Text="Game";rows.Columns[1].Text="Item";rows.Columns[2].Text="Storage";rows.Columns[3].Width=110;rows.Columns[4].Text="Content or rights ID";
                if(cleanup!=null)foreach(var item in cleanup.Rows.OrderBy(r=>r.Game,StringComparer.CurrentCultureIgnoreCase)){
                    rows.Items.Add(new ListViewItem([item.Game,item.Kind,item.Location,item.Ticket?"—":Bytes(item.Bytes),item.Id]){Tag=item,ToolTipText=item.Review});
                }
                message.Text=cleanup?.Summary??"Pair over Wi-Fi with Switch Manager 0.2.67 or later and scan.";
                return;
            }
            if(view==LibraryView.Mods){
                rows.SmallImageList=artImages;rows.Columns[0].Text="Name";rows.Columns[2].Text="Storage";rows.Columns[3].Width=100;rows.Columns[4].Text="What it does";FitLibraryColumns();
                if(modFolders==null){message.Text=catalog.ModFoldersAvailable?"Reading the mod folders…":"Update Switch Manager to 0.2.65 or later to list the SD and USB mod folders.";return;}
                var titles=catalog.Rows.Where(r=>r.Kind is "game" or "registeredGame").GroupBy(r=>r.Detail,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First().Name,StringComparer.OrdinalIgnoreCase);
                foreach(var mod in modFolders.Entries.Where(r=>ConsoleLibrary.MatchesDrive(r.Storage,driveFilter.SelectedIndex))){
                    var label=ModLabel.Identify(mod,titles);
                    var icon=label.Kind.StartsWith("Sysmodule",StringComparison.Ordinal)?2:artIndices.GetValueOrDefault("g:"+mod.TitleId,0);
                    rows.Items.Add(new ListViewItem([label.Name,label.Kind,mod.Storage,mod.Size is long n?Bytes(n):"Unknown",label.Description,label.TitleId],icon){
                        Tag=mod,ToolTipText=string.Join("\n",new[]{label.Description,label.Evidence,mod.Address}.Where(s=>s.Length>0))});
                }
                message.Text=$"{rows.Items.Count} entries · {modFolders.Summary}";
                return;
            }
            if(view==LibraryView.DirectPlay){
                rows.SmallImageList=null;
                rows.Columns[0].Text="Game";rows.Columns[2].Text="Status";rows.Columns[3].Width=0;rows.Columns[4].Text="";
                foreach(var game in directResults)rows.Items.Add(new ListViewItem([game.Name,"Direct Play",game.Status,"",""]));
                message.Text=connection is not PairedSwitch?"Connect using paired Wi-Fi to upload Direct Play games.":
                    !catalog.DirectUploads?"Connect a USB drive and open Switch Manager 0.2.63 or later.":
                    "Drop NSP, NSZ, XCI or XCZ files or folders here to add games to HOME.";
                return;
            }
            rows.SmallImageList=view is LibraryView.Games or LibraryView.Nros?artImages:null;
            rows.Columns[0].Text=view switch{LibraryView.Games=>"Game",LibraryView.Nros=>"Homebrew",_=>"Game / ticket"};
            rows.Columns[2].Text=view==LibraryView.Tickets?"Ticket status":"Storage";
            rows.Columns[3].Width=view==LibraryView.Games?100:0;
            rows.Columns[4].Text=view switch{LibraryView.Tickets=>"Rights ID",LibraryView.Nros=>"File or folder",_=>"Title ID"};
            var display=view==LibraryView.Games?catalog.InstalledGames(gameLocation.SelectedIndex,gameSort.SelectedIndex):
                catalog.Rows.Where(r=>view switch{LibraryView.Nros=>(r.Kind is "nro" or "port"||catalog.IsNroShortcut(r))&&ConsoleLibrary.MatchesDrive(r.Location,driveFilter.SelectedIndex),LibraryView.Tickets=>r.Kind=="ticket",_=>false})
                    .OrderByDescending(r=>r.Bytes).ThenBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase);
            foreach(var r in display){
                bool shortcut=catalog.IsNroShortcut(r);
                string artwork=r.ArtworkKey;
                if(shortcut&&!artIndices.ContainsKey(artwork))artwork=catalog.NroShortcuts[r.Detail];
                rows.Items.Add(new ListViewItem([r.Name,shortcut?"HOME shortcut":r.Kind switch{"game" or "mapped" or "registeredGame"=>"Game","nro"=>"NRO","port"=>"Port","ticket"=>"Ticket",_=>r.Kind},
                    r.Location switch{"used"=>"In use","unused"=>"Unused","uncertain"=>"Usage unknown","registered"=>"Title registered","HOME"=>"Location unknown","Internal"=>"Internal storage",_=>r.Location},r.Bytes>0?Bytes(r.Bytes):"",r.Detail],view==LibraryView.Tickets?-1:artIndices.GetValueOrDefault(artwork,view==LibraryView.Games?0:1)){Tag=r,ToolTipText=r.Kind=="ticket"
                        ?$"{r.Name}\nTitle ID: {r.Detail[..16]}\nRights ID: {r.Detail}"
                        :r.Name});
            }
            string section=view switch{LibraryView.Games=>"Switch games",LibraryView.Nros=>"NROs and homebrew",_=>"Tickets"};
            message.Text=section+" · "+rows.Items.Count+" items. "+string.Join(" ",catalog.Notices);
            if(catalog.Notices.Any(n=>n.StartsWith("Ports could not be checked on ",StringComparison.Ordinal)))
                message.Text+=" For the updated scan, open Switch Manager 0.2.61 or later and reconnect.";
        }finally{rows.EndUpdate();Ready();}
    }
    async Task ListFiles(){
        UseModColumns(false);
        if(connection==null){ShowRows();throw new InvalidOperationException("Connect to the Switch to browse its USB drive.");}
        browserDirectory=null;
        bool sd=view==LibraryView.SdBrowser;
        if(connection is PairedSwitch paired && catalog?.PairedBrowsers==true)
            browserDirectory=await paired.BrowseStorage(sd?"SD":"USB",path,lifetime.Token);
        else if(sd)throw new IOException("Pair over Wi-Fi with Switch Manager 0.2.65 or later to use the SD browser.");
        var entries=browserDirectory?.Items??await connection.Browse(path.ToArray());rows.BeginUpdate();
        try{
            rows.Items.Clear();rows.SmallImageList=null;browsing=true;rows.MultiSelect=true;
            rows.Columns[0].Text="Name";rows.Columns[2].Text="Storage";rows.Columns[3].Width=100;rows.Columns[4].Text="";
            foreach(var f in entries.OrderByDescending(e=>e.Folder).ThenBy(e=>e.Name,StringComparer.CurrentCultureIgnoreCase))
                rows.Items.Add(new ListViewItem([f.Name,f.Folder?"Folder":f.Name.EndsWith(".nro",StringComparison.OrdinalIgnoreCase)?"NRO":"File",sd?"SD":"USB",f.Folder?"":Bytes(f.Size),""]){Tag=f});
            message.Text=(sd?"SD:/":"USB:/")+string.Join("/",path)+(browserBatch.Clipboard is {} clip ? "   ·   Clipboard: "+clip.Label : "   ·   Ctrl-click or Shift-click to select multiple items");
        }finally{rows.EndUpdate();Ready();}
    }
    bool CanDropOn(LibraryView target)=>!Busy&&connection!=null&&(target switch{
        LibraryView.Games=>true,
        LibraryView.DirectPlay=>connection is PairedSwitch && catalog?.DirectUploads==true,
        LibraryView.Mods=>connection is PairedSwitch && catalog?.SharedUsbAvailable==true,
        LibraryView.Browser or LibraryView.SdBrowser=>connection is PairedSwitch && catalog?.PairedBrowsers==true,
        _=>false
    });
    internal bool AcceptsDrops=>CanDropOn(view)&&(!InBrowser||browserDirectory!=null);
    internal Task DropItems(string[] paths)=>!AcceptsDrops?Task.CompletedTask:Run(()=>view switch{
        LibraryView.Games=>InstallPaths(paths),
        LibraryView.DirectPlay=>DirectUpload(paths),
        LibraryView.Mods=>SendModPaths(paths),
        LibraryView.Browser or LibraryView.SdBrowser=>BrowserUpload(paths),
        _=>Task.CompletedTask
    });
    RemoteFile[] SelectedFiles() => rows.SelectedItems.Cast<ListViewItem>().Select(row=>row.Tag).OfType<RemoteFile>().ToArray();
    BrowserFeedback BrowserFeedback() => new(ConfirmBrowserSelection, text=>message.Text=text, ListFiles);
    async Task ScanCleanup(){
        cleanup=null;ShowRows();
        if(connection is not PairedSwitch paired||catalog?.PairedCleanup!=true)return;
        message.Text="Checking SD, USB, internal storage and tickets…";
        cleanup=await paired.ScanCleanup(lifetime.Token);ShowRows();
    }
    async Task RemoveCleanup(bool all){
        if(cleanup is not {} scan||connection is not PairedSwitch paired)return;
        var items=all?scan.Rows.ToArray():rows.SelectedItems.Cast<ListViewItem>().Select(x=>x.Tag).OfType<CleanupRow>().ToArray();
        if(items.Length==0||!await ConfirmBrowserSelection("Clean up",scan.Prompt(items),items.Select(i=>i.Review).ToArray(),"Delete"))return;
        cleanup=null;ShowRows();message.Text="The Switch is checking and removing the selected items…";
        string result=await paired.RemoveCleanup(scan,items,lifetime.Token);
        try{await ScanCleanup();}catch(Exception){cleanup=null;ShowRows();result+=" Scan again to refresh the list.";}
        message.Text=result;MessageBox.Show(this,result,"Cleanup result",MessageBoxButtons.OK,MessageBoxIcon.Information);
    }
    Task Clip(bool cut){
        var items=SelectedFiles();
        if(browserDirectory!=null && items.Length>0)message.Text=browserBatch.Stage(browserDirectory,items,cut);
        return Task.CompletedTask;
    }
    Task DeleteBrowserItem() => connection is PairedSwitch client && catalog?.BrowserDeletion==true && browserDirectory is {} parent
        ? browserBatch.Delete(client,parent,SelectedFiles(),BrowserFeedback(),lifetime.Token) : Task.CompletedTask;
    Task Paste() => connection is PairedSwitch client && browserDirectory is {} dest
        ? browserBatch.Paste(client,dest,BrowserFeedback(),lifetime.Token) : Task.CompletedTask;

    Task<bool> ConfirmBrowserSelection(string title,string summary,string[] paths,string action){
        using var dialog=new Form{Text=title,StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,
            ShowInTaskbar=false,AutoScaleMode=AutoScaleMode.Dpi,Font=Font,ClientSize=new Size(580,340),MinimumSize=new Size(400,260)};
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=3};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(new Label{Text=summary,AutoSize=true,Dock=DockStyle.Fill,Padding=new Padding(0,0,0,8)},0,0);
        var list=new ListBox{Dock=DockStyle.Fill,IntegralHeight=false,HorizontalScrollbar=true,AccessibleName="Selected paths"};
        list.Items.AddRange(paths);grid.Controls.Add(list,0,1);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};
        var accept=new Button{Text=$"{action} ({paths.Length:N0})",AutoSize=true,DialogResult=DialogResult.Yes};
        var cancel=new Button{Text="Cancel",AutoSize=true,DialogResult=DialogResult.Cancel};
        NexusTheme.ButtonStyle(accept);NexusTheme.ButtonStyle(cancel);
        if(NexusTheme.Enabled){dialog.BackColor=NexusTheme.Background;dialog.ForeColor=NexusTheme.Text;list.BackColor=NexusTheme.Surface;list.ForeColor=NexusTheme.Text;NexusTheme.TitleBar(dialog);}
        buttons.Controls.AddRange([accept,cancel]);grid.Controls.Add(buttons,0,2);dialog.Controls.Add(grid);
        dialog.AcceptButton=cancel;dialog.CancelButton=cancel;dialog.ActiveControl=cancel;
        return Task.FromResult(dialog.ShowDialog(this)==DialogResult.Yes);
    }
    async Task BrowserUpload(string[] files){
        if(connection is not PairedSwitch paired||browserDirectory==null)return;
        try{await paired.UploadBrowser(browserDirectory,files,new Progress<string>(s=>message.Text=s),null,lifetime.Token);}
        finally{await ListFiles();}
        message.Text="Upload complete · "+browserDirectory?.Volume+":"+browserDirectory?.Path;
    }
    async Task ExportLibrary(){
        if(connection is not PairedSwitch paired)return;
        if(MessageBox.Show(this,"Save this Switch’s game list on its USB drive? On the second Switch, open Install Games → Import shared USB library.","Export shared library",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        catalog=await ReadLibrary(paired);
        var path=await paired.ExportLibrary(catalog,lifetime.Token);
        message.Text="Library index saved to USB:"+path;
        MessageBox.Show(this,"Connect this drive to the second Switch and open Install Games → Import shared USB library.","Index saved");
    }
    async Task LoadMods(){
        modFolders=null;ShowRows();
        if(connection==null||catalog?.ModFoldersAvailable!=true)return;
        var listing=connection is PairedSwitch paired?await paired.ListModFolders(lifetime.Token):await connection.Library("mods.tsv");
        modFolders=ModFolders.Parse(listing);ShowRows();
    }
    async Task DeleteMod(){
        if(connection is not PairedSwitch paired||Selected is not ModEntry{CanRemove:true} row)return;
        if(MessageBox.Show(this,row.Confirmation,"Delete mod",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        try{await paired.RemoveMod(row,lifetime.Token);}
        finally{await LoadMods();}
        message.Text="Removed "+row.Address;
    }
    async Task SendMods(){
        if(connection is not PairedSwitch paired || catalog==null)return;
        using var pick=new FolderBrowserDialog{Description="Choose atmosphere, contents, or a game title-ID folder"};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        await SendModPaths([pick.SelectedPath]);
    }
    async Task SendModPaths(string[] paths){
        if(connection is not PairedSwitch paired)return;
        message.Text="Reading mod files…";
        var mods=await Task.Run(()=>SharedUsb.DroppedMods(paths,lifetime.Token));
        foreach(var mod in mods)SharedUsb.CheckModIndex(mod,catalog?.LargeUsbMods==true);
        if(MessageBox.Show(this,$"Send and register mods for {mods.Count} game(s)? Close the affected games before continuing.","Send mods",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        var stage=new Progress<string>(s=>message.Text=s);
        int firstFile=1,totalFiles=mods.Sum(mod=>mod.Files.Count);
        foreach(var mod in mods){
            await paired.SendMod(mod,stage,lifetime.Token,firstFile,totalFiles);
            firstFile+=mod.Files.Count;
        }
        catalog=await ReadLibrary(paired);BindArtwork();await LoadMods();message.Text=$"Registered mods for {mods.Count} game(s). Restart the games to use them.";
    }
    string? ChooseInstallDrive(int count){
        if(catalog==null)return null;
        if(connection is not PairedSwitch || !catalog.WifiStorageDestinations){
            string message=$"Install {count} package(s) on the USB drive?";
            if(connection is PairedSwitch)message+="\nUpdate Switch Manager to 0.2.64 or later to choose SD card or system memory.";
            return MessageBox.Show(this,message,"Install games",MessageBoxButtons.OKCancel)==DialogResult.OK ? catalog.InstallVolume : null;
        }
        using var dialog=new Form{Text="Install games",StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,MinimizeBox=false,MaximizeBox=false};
        var panel=new TableLayoutPanel{AutoSize=true,Padding=new Padding(14),Dock=DockStyle.Fill};
        panel.Controls.Add(new Label{AutoSize=true,Text=$"Where should the Switch install these packages ({count})?",Margin=new Padding(4,4,4,12)});
        var options=new FlowLayoutPanel{AutoSize=true,WrapContents=false};
        string? selected=null;
        foreach(var label in new[]{ConsoleLibrary.SdCard,ConsoleLibrary.SystemMemory,ConsoleLibrary.UsbDrive}){
            var button=new Button{Text=label,AutoSize=true};
            button.Click+=(_,_)=>{selected=catalog.InstallTarget(label);dialog.DialogResult=DialogResult.OK;};
            options.Controls.Add(button);
        }
        var cancel=new Button{Text="Cancel",AutoSize=true,DialogResult=DialogResult.Cancel};
        options.Controls.Add(cancel);dialog.CancelButton=cancel;
        panel.Controls.Add(options);dialog.Controls.Add(panel);
        return dialog.ShowDialog(this)==DialogResult.OK ? selected : null;
    }
    async Task Install(){
        if(connection==null)return;
        using var pick=new OpenFileDialog{Filter="Game packages|*.nsp;*.nsz;*.xci;*.xcz",Multiselect=true};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        await InstallPaths(pick.FileNames);
    }
    async Task InstallPaths(string[] paths){
        if(connection==null)return;
        var scan=await Task.Run(()=>PackageDiscovery.Scan(paths,[],lifetime.Token));
        if(scan.Files.Count==0)throw new IOException("No readable NSP, NSZ, XCI or XCZ packages were found.");
        string? destination=ChooseInstallDrive(scan.Files.Count);
        if(destination==null)return;
        var failed=new List<string>();
        if(scan.Unreadable>0)failed.Add($"{scan.Unreadable} paths could not be read during folder scanning.");
        var queue=scan.Files.Select(f=>(path:f.Path,length:f.Size)).ToList();
        int completed=0,index=0;
        long total=queue.Sum(x=>x.length);
        long sent=0;
        uploadBar.Value=0;
        uploadBar.Visible=connection is PairedSwitch or SwitchFtp;
        try {
            foreach(var (file,length) in queue){
                var prefix=$"File {++index}/{queue.Count} · ";message.Text=prefix+Path.GetFileName(file);
                long fileBytes=0;
                bool active=true;
                var progress=new Progress<string>(s=>{if(active)message.Text=prefix+s;});
                var bytes=new Progress<UploadSample>(sample=>{
                    if(!active)return;
                    fileBytes=sample.Bytes;
                    double fraction=total==0?0:Math.Clamp((sent+fileBytes)/(double)total,0,1);
                    uploadBar.Value=(int)(fraction*uploadBar.Maximum);
                    message.Text=prefix+(sample.BytesPerSecond==0 ? "Upload sent. Finishing on Switch…" :
                        $"{Path.GetFileNameWithoutExtension(file)}   ·   {fraction:P0}   ·   {sample.BytesPerSecond/1048576:F1} MiB/s");
                });
                try{await connection.Upload(destination,file,false,progress,bytes,index,queue.Count);sent+=length;++completed;}
                catch(Exception e)when(PackageInstallQueue.CanReport(e)){sent+=length;failed.Add(Path.GetFileName(file)+" — "+e.GetBaseException().Message);}
                finally{active=false;}
            }
        } finally {uploadBar.Visible=false;}
        message.Text=$"{completed} of {queue.Count} packages installed.";
        if(failed.Count>0)MessageBox.Show(this,string.Join(Environment.NewLine,failed),"Transfers that stopped");
    }
    async Task Port(){
        if(connection==null)return;
        using var pick=new FolderBrowserDialog{Description="Select the app folder containing its NRO and data"};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        using var dest=new Form{Text="Send NRO folder",Width=410,Height=145,StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false};
        var options=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(10)};
        options.Controls.Add(new Label{Text="Choose where to copy this app folder",AutoSize=true,Width=360});
        var sd=new Button{Text="SD card",DialogResult=DialogResult.Yes};var usb=new Button{Text="USB drive",DialogResult=DialogResult.No};
        options.Controls.AddRange([sd,usb]);dest.Controls.Add(options);var result=dest.ShowDialog(this);
        if(result is not (DialogResult.No or DialogResult.Yes))return;
        string path=await SwitchFolders.SendNro(connection,catalog?.PairedBrowsers==true,result==DialogResult.No,pick.SelectedPath,
            new Progress<string>(s=>message.Text=s),lifetime.Token);
        try{catalog=await ReadLibrary(connection);BindArtwork();ShowRows();message.Text="NRO folder copied to "+path;}
        catch(IOException){message.Text="NRO folder copied to "+path+". Reconnect to refresh the NRO list.";}
    }
    async Task Delete(bool folder=false){
        if(connection==null||catalog==null||Selected is not ConsoleLibraryRow row)return;
        if(connection is PairedSwitch paired && row.Kind=="game" && row.CanRequest){
            var where=row.Location=="Internal"?"internal storage":row.Location;
            if(MessageBox.Show(this,$"Permanently delete {row.Name} from {where}?\n\nThis removes its installed game, updates and DLC from that storage. Switch Manager 0.2.62 or later also removes their unused tickets. Saved progress, original Direct Play packages and copies on other storage are kept.",
                "Delete game",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            message.Text=$"Deleting {row.Name} from {where}…";
            string result=await paired.RemoveGame(catalog.Session,row,lifetime.Token);
            string outcome=result switch{
                "DONE" or "DONE-RECONNECT"=>$"Deleted {row.Name} from {where}. Saved progress was kept.",
                "CANCELLED"=>"The connection closed before removal started.",
                "BUSY"=>"An install is still in progress on the Switch. Wait for it to finish, then delete the game.",
                "FAILED 00001359"=>"Storage was unavailable. Use Switch Manager 0.2.60 or later, check the selected storage, then reconnect.",
                _ when result.StartsWith("FAILED",StringComparison.Ordinal)=>"The Switch could not complete its storage check. "+result,
                _ when result.StartsWith("STOPPED",StringComparison.Ordinal)=>"Removal stopped partway through. Check the refreshed library. "+result,
                _=>"The Switch could not confirm the result. Check the library before trying again."
            };
            if(result=="BUSY"||result=="FAILED 00001359"){
                message.Text=outcome;return;
            }
            try{
                if(result=="DONE-RECONNECT")throw new IOException();
                catalog=await ReadLibrary(paired);BindArtwork();ShowRows();
                var tickets=catalog.Notices.FirstOrDefault(n=>n.StartsWith("Ticket cleanup: ",StringComparison.Ordinal));
                message.Text=tickets==null?outcome:outcome+" "+tickets["Ticket cleanup: ".Length..];
            }catch(Exception e)when(e is IOException or System.Net.Sockets.SocketException or OperationCanceledException){
                Reset();message.Text=outcome+" Reconnect to refresh your library.";
            }
            return;
        }
        if(row.Kind=="nro"){
            string target=folder?row.Detail[..row.Detail.LastIndexOf('/')]:row.Detail;
            string warning=folder?"Everything in this folder, including any port saves, will be removed.":"Other files in the folder will be kept.";
            if(MessageBox.Show(this,$"{row.Location}:{target}\n\n{warning}\n\nSend this deletion to your Switch for confirmation?",
                folder?"Delete app folder":"Delete NRO file",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        }else if(MessageBox.Show(this,$"Ask the Switch to delete {row.Name} ({row.Location})? You will review and confirm there.","Request deletion",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        var temp=Directory.CreateTempSubdirectory("nexus-request-");try{
            string file=Path.Combine(temp.FullName,"r-"+Guid.NewGuid().ToString("N")+".request");await File.WriteAllBytesAsync(file,catalog.Request(row,folder));
            await connection.Upload(SwitchFolders.Requests,file,false,new Progress<string>());
        }finally{temp.Delete(true);}
        if(connection is PairedSwitch { ReviewOnSwitch: true }){
            Reset();
            message.Text=$"Confirm deletion of {row.Name} on your Switch. Your library will reconnect afterward.";
            welcome.SetMessage("Confirm on your Switch",message.Text);
        } else {
            message.Text="Request sent. On Switch, stop PC transfer and open Library & storage → Requests from PC.";
        }
    }
}
