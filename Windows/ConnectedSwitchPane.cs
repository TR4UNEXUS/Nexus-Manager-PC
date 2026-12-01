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
    enum LibraryView { Games, Nros, DirectPlay, Tickets, Browser }
    LibraryView view=LibraryView.Games;
    readonly Dictionary<LibraryView,WorkspaceTab> tabs=[];
    ImageList? artImages;
    readonly Dictionary<string,int> artIndices=new(StringComparer.Ordinal);
    readonly WorkspaceEmpty welcome=new(WorkspaceIcon.Connection);
    readonly FlowLayoutPanel views=new(){Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=true};
    readonly List<string> path=[];
    readonly Button remove,removeFolder,up,sendGame,sendPort,sendDirect;
    readonly FlowLayoutPanel top=new(){AutoSize=true,Dock=DockStyle.Fill};
    readonly Button connect,openMap,disconnect;
    readonly Label libraryTitle=new(){AutoSize=true,Anchor=AnchorStyles.Left,Margin=new Padding(3,6,9,3)};
    ISwitchConnection? connection;
    ConsoleLibrary? catalog;
    bool browsing;
    public bool Busy{get;private set;}
    public event Action? BusyChanged;
    public event Action<bool>? ConnectionChanged;
    bool shownConnected;
    public ConnectedSwitchPane(){
        Dock=DockStyle.Fill;Padding=new Padding(12,8,12,4);
        if(NexusTheme.Enabled){
            BackColor=NexusTheme.Background;ForeColor=NexusTheme.Text;
            foreach(var entry in new Control[]{address,transport}){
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
        grid.Controls.Add(top,0,0);
        foreach(var (section,label,icon) in new[]{
            (LibraryView.Games,"Switch games",WorkspaceIcon.Library),(LibraryView.Nros,"NROs",WorkspaceIcon.Homebrew),
            (LibraryView.DirectPlay,"Direct Play",WorkspaceIcon.Play),
            (LibraryView.Tickets,"Ticket Manager",WorkspaceIcon.Ticket),(LibraryView.Browser,"USB browser",WorkspaceIcon.Folder)}){
            var tab=new WorkspaceTab(label,icon,()=>SelectView(section)){
                Dock=DockStyle.None,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new Padding(0,2,8,4)
            };
            tabs.Add(section,tab);views.Controls.Add(tab);
        }
        up=Button("Up a folder",async()=>{if(path.Count>0)path.RemoveAt(path.Count-1);await ListFiles();});views.Controls.Add(up);grid.Controls.Add(views,0,1);
        rows.Columns.Add("Name",400);rows.Columns.Add("Type",90);rows.Columns.Add("Storage / status",170);rows.Columns.Add("Size",100);rows.Columns.Add("ID or location",280);
        rows.Resize+=(_,_)=>{int width=rows.ClientSize.Width;if(width<100)return;
            rows.Columns[0].Width=Math.Clamp(width*36/100,185,450);
            rows.Columns[4].Width=Math.Max(160,width-rows.Columns.Cast<ColumnHeader>().Take(4).Sum(c=>c.Width)-2);};
        rows.SelectedIndexChanged+=(_,_)=>Ready();
        rows.DoubleClick+=async (_,_)=>{if(!Busy&&Selected is RemoteFile{Folder:true} f)await Run(async()=>{path.Add(SwitchFolders.Part(f.Name));try{await ListFiles();}catch{path.RemoveAt(path.Count-1);throw;}});};
        var body=new Panel{Dock=DockStyle.Fill};body.Controls.Add(rows);body.Controls.Add(welcome);
        grid.Controls.Add(body,0,2);
        sendGame=Button("Install games to USB…",Install);sendPort=Button("Send a port…",Port);
        remove=Button("Request deletion…",()=>Delete());
        removeFolder=Button("Delete app folder…",()=>Delete(true));
        sendDirect=Button("Upload games to USB…",DirectUpload);
        actions.Controls.AddRange([sendGame,sendPort,sendDirect,remove,removeFolder]);grid.Controls.Add(actions,0,3);var status=new Panel{Dock=DockStyle.Fill};status.Controls.Add(message);status.Controls.Add(uploadBar);grid.Controls.Add(status,0,4);Controls.Add(grid);Reset();
    }
    Button Button(string text,Func<Task> work)=>LibraryWindow.ButtonFor(text,async()=>await Run(work));
    object? Selected=>rows.SelectedItems.Count==1?rows.SelectedItems[0].Tag:null;
    async void SelectView(LibraryView next){
        if(Busy||catalog==null||next==view)return;
        var previous=view;view=next;
        if(next==LibraryView.Browser)await Run(async()=>{
            try{await ListFiles();}catch{view=previous;ShowRows();throw;}
        });else ShowRows();
    }
    async Task<ConsoleLibrary> ReadLibrary(ISwitchConnection link){
        var result=ConsoleLibrary.Parse(await link.Library());
        if(result.ArtworkPages==0)return result;
        var keys=result.Rows.Select(row=>row.ArtworkKey).Where(k=>k.Length>0).ToHashSet(StringComparer.Ordinal);
        for(int page=0;page<result.ArtworkPages;++page){
            lifetime.Token.ThrowIfCancellationRequested();
            try{result.ReadArtworkPage(await link.Library(FormattableString.Invariant($"icons-{page:D4}.tsv")),keys);}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Net.WebException or
                System.Runtime.InteropServices.COMException or System.Net.Sockets.SocketException or InvalidDataException){
                result.Notices.Add("Some artwork could not be loaded.");break;
            }
        }
        return result;
    }
    void BindArtwork(){
        rows.SmallImageList=null;artImages?.Dispose();artImages=null;artIndices.Clear();
        if(catalog==null)return;
        int side=Math.Clamp(LogicalToDeviceUnits(32),24,64);
        var images=new ImageList{ColorDepth=ColorDepth.Depth32Bit,ImageSize=new Size(side,side)};
        _=images.Handle;
        foreach(var symbol in new[]{WorkspaceIcon.Library,WorkspaceIcon.Homebrew}){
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
        connection=null;catalog=null;directResults.Clear();rows.Items.Clear();path.Clear();view=LibraryView.Games;BindArtwork();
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
        if(remove==null)return;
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
        up.Visible=browsing;
        sendGame.Visible=view==LibraryView.Games;sendPort.Visible=view==LibraryView.Nros;
        remove.Visible=connected&&(view is LibraryView.Games or LibraryView.Tickets or LibraryView.Nros);
        removeFolder.Visible=view==LibraryView.Nros&&Selected is ConsoleLibraryRow{Kind:"nro",NroFolder:true};
        removeFolder.Enabled=!Busy&&connected;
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
    static string Bytes(long value)=>value>=1024L*1024*1024?$"{value/(1024d*1024*1024):0.00} GiB":$"{value/(1024d*1024):0.0} MiB";
    void ShowRows(){
        browsing=false;rows.BeginUpdate();
        try{
            rows.Items.Clear();if(catalog==null)return;
            if(view==LibraryView.DirectPlay){
                rows.SmallImageList=null;
                rows.Columns[0].Text="Game";rows.Columns[2].Text="Status";rows.Columns[3].Width=0;rows.Columns[4].Text="";
                foreach(var game in directResults)rows.Items.Add(new ListViewItem([game.Name,"Direct Play",game.Status,"",""]));
                message.Text=connection is not PairedSwitch?"Connect using paired Wi-Fi to upload Direct Play games.":
                    !catalog.DirectUploads?"Connect a USB drive and open Switch Manager 0.2.63 or later.":
                    "Choose NSP, XCI, NSZ or XCZ files. Completed games are added to HOME.";
                return;
            }
            rows.SmallImageList=view is LibraryView.Games or LibraryView.Nros?artImages:null;
            rows.Columns[0].Text=view switch{LibraryView.Games=>"Game",LibraryView.Nros=>"Homebrew",_=>"Game / ticket"};
            rows.Columns[2].Text=view==LibraryView.Tickets?"Ticket status":"Storage";
            rows.Columns[3].Width=view==LibraryView.Games?100:0;
            rows.Columns[4].Text=view switch{LibraryView.Tickets=>"Rights ID",LibraryView.Nros=>"File or folder",_=>"Title ID"};
            foreach(var r in catalog.Rows.Where(r=>view switch{LibraryView.Games=>(r.Kind is "game" or "mapped" or "registeredGame")&&!catalog.IsNroShortcut(r),LibraryView.Nros=>r.Kind is "nro" or "port"||catalog.IsNroShortcut(r),LibraryView.Tickets=>r.Kind=="ticket",_=>false}).OrderByDescending(r=>r.Bytes).ThenBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase)){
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
        if(connection==null){ShowRows();throw new InvalidOperationException("Connect to the Switch to browse its USB drive.");}
        var entries=await connection.Browse(path.ToArray());rows.BeginUpdate();
        try{
            rows.Items.Clear();rows.SmallImageList=null;browsing=true;
            rows.Columns[0].Text="Name";rows.Columns[2].Text="Storage";rows.Columns[3].Width=100;rows.Columns[4].Text="";
            foreach(var f in entries.OrderByDescending(e=>e.Folder).ThenBy(e=>e.Name,StringComparer.CurrentCultureIgnoreCase))
                rows.Items.Add(new ListViewItem([f.Name,f.Folder?"Folder":f.Name.EndsWith(".nro",StringComparison.OrdinalIgnoreCase)?"NRO":"File","USB",f.Folder?"":Bytes(f.Size),""]){Tag=f});
            message.Text="USB:/"+string.Join("/",path);
        }finally{rows.EndUpdate();Ready();}
    }
    async Task Install(){
        if(connection==null)return;
        using var pick=new OpenFileDialog{Filter="Game packages|*.nsp;*.nsz;*.xci;*.xcz",Multiselect=true};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        if(MessageBox.Show(this,$"Send {pick.FileNames.Length} package(s) for installation on the Switch USB drive?","Install games",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        var failed=new List<string>();
        var queue=new List<(string path,long length)>();
        foreach(var file in pick.FileNames){
            try{queue.Add((file,new FileInfo(file).Length));}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){failed.Add(Path.GetFileName(file)+" — "+e.Message);}
        }
        long total=queue.Sum(x=>x.length);
        long sent=0;
        uploadBar.Value=0;
        uploadBar.Visible=connection is PairedSwitch or SwitchFtp;
        try {
            foreach(var (file,length) in queue){
                long fileBytes=0;
                bool active=true;
                var progress=new Progress<string>(s=>{if(active)message.Text=s;});
                var bytes=new Progress<UploadSample>(sample=>{
                    if(!active)return;
                    fileBytes=sample.Bytes;
                    double fraction=total==0?0:Math.Clamp((sent+fileBytes)/(double)total,0,1);
                    uploadBar.Value=(int)(fraction*uploadBar.Maximum);
                    message.Text=sample.BytesPerSecond==0 ? "Upload sent. Finishing on Switch…" :
                        $"{Path.GetFileNameWithoutExtension(file)}   ·   {fraction:P0}   ·   {sample.BytesPerSecond/1048576:F1} MiB/s";
                });
                try{await connection.Upload(catalog!.InstallVolume,file,false,progress,bytes);sent+=length;}
                catch(Exception e){sent+=fileBytes;failed.Add(Path.GetFileName(file)+" — "+e.GetBaseException().Message);}
                finally{active=false;}
            }
        } finally {uploadBar.Visible=false;}
        message.Text=$"{pick.FileNames.Length-failed.Count} of {pick.FileNames.Length} transfers finished.";
        if(failed.Count>0)MessageBox.Show(this,string.Join(Environment.NewLine,failed),"Transfers that stopped");
    }
    async Task Port(){
        if(connection==null)return;
        using var pick=new FolderBrowserDialog{Description="Select the folder containing the port NRO and its data"};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        using var dest=new Form{Text="Send port",Width=410,Height=145,StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false};
        var options=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(10)};
        options.Controls.Add(new Label{Text="Choose where to put this port",AutoSize=true,Width=360});
        var sd=new Button{Text="SD card",DialogResult=DialogResult.Yes};var usb=new Button{Text="USB drive",DialogResult=DialogResult.No};
        options.Controls.AddRange([sd,usb]);dest.Controls.Add(options);var result=dest.ShowDialog(this);
        if(result is not (DialogResult.No or DialogResult.Yes))return;
        await connection.Upload(result==DialogResult.Yes?SwitchFolders.SdPorts:SwitchFolders.UsbPorts,pick.SelectedPath,true,new Progress<string>(s=>message.Text=s));
        message.Text="Port copied. On Switch, open Library & storage → Ports & shortcuts.";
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
