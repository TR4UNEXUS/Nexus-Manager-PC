using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class MainWindow : Window
{
    readonly TabControl tabs = new();
    readonly TextBlock status = new() { TextWrapping=TextWrapping.Wrap };
    readonly ProgressBar bar = new() { Minimum=0, Maximum=100, Height=4 };
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? job;
    bool busy, canCancel=true;
    DateTime nextReconnect;
    readonly ComboBox targets = new() { MinWidth=225, PlaceholderText="Select a USB drive or SD card" };
    readonly TextBlock keysLabel = new() { VerticalAlignment=VerticalAlignment.Center };
    readonly ListBox library = new(){SelectionMode=SelectionMode.Multiple};
    readonly TextBlock details = new() { TextWrapping=TextWrapping.Wrap,MaxHeight=160,Margin=new Thickness(5) };
    Volume Target => targets.SelectedItem is Volume item ? item : throw new IOException("Select your USB drive or SD card first.");
    string KeyFile => RememberedKeys.Current.Location is string f && File.Exists(f) ? f : throw new IOException("Choose your prod.keys file first.");
    CancellationToken Token => job?.Token ?? lifetime.Token;
    static readonly IBrush Accent = Brush.Parse("#96D6FF");

    internal MainWindow(bool smoke)
    {
        Title="Nexus Manager"; Width=1120; Height=740; MinWidth=880; MinHeight=520;
        Background=Brush.Parse("#101523");
        using var image = AssetLoader.Open(new Uri("avares://NexusManager/Assets/nexus.png"));
        var logo = new Bitmap(image);
        var heading = Row(new Image {Source=logo,Width=43,Height=43}, new TextBlock { Text="Nexus Manager",FontSize=28,FontWeight=FontWeight.Bold,VerticalAlignment=VerticalAlignment.Center });
        var header=Stack(heading,Row(targets,Button("Find drives",FindVolumes),Button("Choose volume…",ChooseVolume),Button("Choose keys…",ChooseKeys),keysLabel));
        var cancel=new Button{Content="Cancel",IsVisible=false};
        cancel.Click+=(_,_)=>job?.Cancel();
        var footer=Stack(bar,Row(cancel,status));
        var pulse=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
        pulse.Tick+=async (_,_)=>{
            cancel.IsVisible=busy && job!=null && canCancel;
            if(!busy && !smoke && !MountedPaths().SequenceEqual(mounted)){
                await Run(async()=>{await FindVolumes();if(targets.SelectedItem!=null && File.Exists(RememberedKeys.Current.Location))await RefreshLibrary();});return;
            }
            if(!smoke && !busy && link==null && snapshot==null && WifiTrust.Load()!=null && DateTime.UtcNow>=nextReconnect){
                nextReconnect=DateTime.UtcNow.AddSeconds(15);await Run(Connect);
            }
        };if(!smoke)pulse.Start();Closed+=(_,_)=>pulse.Stop();
        var frame = new DockPanel {Margin=new Thickness(20),LastChildFill=true};
        DockPanel.SetDock(header,Dock.Top); DockPanel.SetDock(footer,Dock.Bottom);
        frame.Children.Add(header);frame.Children.Add(footer);frame.Children.Add(tabs);Content=frame;
        targets.ItemTemplate = new FuncDataTemplate<Volume>((v,_)=> new TextBlock {Text=v==null?"":$"{v.Root}  ·  {v.Format}"});
        targets.SelectionChanged += async (_,_)=>{library.ItemsSource=null;details.Text="";
            if(!busy && targets.SelectedItem!=null && File.Exists(RememberedKeys.Current.Location))await Run(RefreshLibrary);
        };
        tabs.ItemsSource=new[]{
            Nav("USB library","M3,3 L17,3 17,21 3,21 Z M8,8 L13,12 8,16 Z M20,6 L22,6 22,18 20,18","#72C7FF",LibraryPage()),
            Nav("Install games","M12,2 L12,15 M6,10 L12,16 18,10 M3,16 L3,21 21,21 21,16","#8BA2FF",QueuePage(false)),
            Nav("Direct Play","M4,3 L21,12 4,21 Z","#96D6FF",QueuePage(true)),
            Nav("Connected Switch","M2,3 L18,3 18,15 2,15 Z M7,19 L13,19 M10,15 L10,19 M16,10 L22,10 22,21 16,21 Z","#86D5E3",ConnectedPage()),
            Nav("HATS installer","M2,8 L12,2 22,8 12,14 Z M3,13 L12,18 21,13 M3,17 L12,22 21,17","#B997FF",HatsPage()),
            Nav("USB Formatter","M8,9 L8,2 16,2 16,9 M5,9 L19,9 19,21 5,21 Z M9,17 L15,17","#86D5E3",ToolsPage())};
        keysLabel.Text=File.Exists(RememberedKeys.Current.Location) ? "Keys selected" : "No keys selected";
        Closing += (_,e)=>{ if(busy){ e.Cancel=true;status.Text="Wait for the current operation to finish before closing."; } };
        Closed += (_,_)=>{ lifetime.Cancel(); autoScan?.Cancel();logo.Dispose(); };
        if (!smoke) Opened+=async (_,_)=>await Run(async ()=>{
            await ReleaseChanges(true);
            await FindVolumes();
            if (targets.SelectedItem!=null && File.Exists(RememberedKeys.Current.Location)) await RefreshLibrary();
            try { await Updates(false); } catch(HttpRequestException) { }
            if (WifiTrust.Load()!=null) await Connect();
        });
    }

    internal int CheckWindow()
    {
        if(!IsVisible || Bounds.Width<780 || tabs.ItemCount!=6)return 1;
        for(int i=0;i<tabs.ItemCount;i++){
            tabs.SelectedIndex=i;UpdateLayout();
            if(tabs.SelectedContent is not Control view || view.Bounds.Width<=0)return 1;
        }
        tabs.SelectedIndex=0;UpdateLayout();return 0;
    }

    static StackPanel Row(params Control[] controls)
    {
        var row = new StackPanel {Orientation=Orientation.Horizontal,Spacing=8};
        foreach(var c in controls) row.Children.Add(c);
        return row;
    }
    static StackPanel Stack(params Control[] controls)
    {
        var panel=new StackPanel {Spacing=10,Margin=new Thickness(0,5)};
        foreach(var c in controls) panel.Children.Add(c);
        return panel;
    }
    static TextBlock Hint(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Foreground=Accent};
    
    static DockPanel Page(Control top,Control body)
    {
        var p=new DockPanel {Margin=new Thickness(0,10)};
        DockPanel.SetDock(top,Dock.Top);p.Children.Add(top);p.Children.Add(body);return p;
    }
    Button Button(string label,Func<Task> action)
    {
        var b=new Button {Content=label,Padding=new Thickness(12,6)};
        b.Click+=async (_,_)=>await Run(action);
        return b;
    }
    async Task Run(Func<Task> action)
    {
        if(busy)return;
        busy=true; canCancel=true; tabs.IsEnabled=false; targets.IsEnabled=false;
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);job=ct;
        try { await StopSavings();await action(); }
        catch(OperationCanceledException) { status.Text="Cancelled."; }
        catch(Exception e) { status.Text=e.GetBaseException().Message; }
        finally {job=null;busy=false;tabs.IsEnabled=true;targets.IsEnabled=true;bar.Value=0;}
    }
    async Task<string?> Folder(string title) => (await StorageProvider.OpenFolderPickerAsync(new(){Title=title})).FirstOrDefault()?.TryGetLocalPath();
    async Task<string[]> Files(string title,string[] patterns,bool multi=true) =>
        (await StorageProvider.OpenFilePickerAsync(new(){Title=title,AllowMultiple=multi,FileTypeFilter=[new(title){Patterns=patterns}]})).Select(f=>f.TryGetLocalPath()).OfType<string>().ToArray();

    async Task<bool> Confirm(string title,string message,string accept)
    {
        var dialog=new Window {Title=title,Width=500,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false};
        var yes=new Button{Content=accept};var no=new Button{Content="Cancel"};
        yes.Click+=(_,_)=>dialog.Close(true);no.Click+=(_,_)=>dialog.Close(false);
        var panel=Stack(new TextBlock {Text=message,TextWrapping=TextWrapping.Wrap},Row(no,yes));panel.Margin=new Thickness(20);dialog.Content=panel;
        return await dialog.ShowDialog<bool>(this);
    }
    Task FindVolumes()
    {
        mounted=MountedPaths();
        var previous=(targets.SelectedItem as Volume)?.Root;
        var found=new List<Volume>();
        foreach(var drive in DriveInfo.GetDrives()) {
            if(!(drive.Name.StartsWith("/Volumes/",StringComparison.Ordinal) || drive.Name.StartsWith("/media/",StringComparison.Ordinal) || drive.Name.StartsWith("/run/media/",StringComparison.Ordinal) || drive.Name.StartsWith("/mnt/",StringComparison.Ordinal)))continue;
            try {found.Add(Volume.Select(drive.Name));} catch(IOException){} catch(UnauthorizedAccessException){}
        }
        targets.ItemsSource=found;
        targets.SelectedItem=found.Find(v=>v.Root==previous) ?? (found.Count==1?found[0]:null);
        status.Text=found.Count==0?"Connect a FAT32 or exFAT drive, or choose its mount point.":$"{found.Count} mounted volume(s) found.";
        return Task.CompletedTask;
    }
    async Task ChooseVolume()
    {
        if(await Folder("Choose the mounted USB drive or SD card") is not string path)return;
        var selected=Volume.Select(path);
        var volumes=(targets.ItemsSource as IEnumerable<Volume> ?? []).Where(v=>v.Root!=selected.Root).Append(selected).ToList();
        targets.ItemsSource=volumes;targets.SelectedItem=selected;
        if(File.Exists(RememberedKeys.Current.Location))await RefreshLibrary();
    }
    async Task ChooseKeys()
    {
        if((await Files("Choose your prod.keys",["*.keys"],false)).FirstOrDefault() is not string path)return;
        if(Packages.OpenKeys(path).HeaderKey.IsZeros())throw new IOException("The selected file is missing the NCA header key.");
        try{await Task.Run(()=>KeyVault.Save(path));}
        catch(Exception e)when(e is IOException or System.ComponentModel.Win32Exception or System.Security.Cryptography.CryptographicException){
            if(!await Confirm("Desktop keyring unavailable","Remember the location of this file instead? Keep the original file on this computer.","Remember location"))return;
            Preferences.Forget("prod-keys.v1");
        }
        Preferences.Write("key-location",path);keysLabel.Text="Keys selected";
        if(targets.SelectedItem!=null)await RefreshLibrary();
    }
    IProgress<Activity> ActivityMeter()=>new Progress<Activity>(a=>{
        bar.Value=a.Total>0?Math.Clamp(100d*a.Done/a.Total,0,100):0;
        status.Text=$"{a.Stage}  ·  {Path.GetFileName(a.Package)}  ·  {a.MiBPerSecond:0.0} MiB/s";
    });
    static string Size(long n)=>n<1024L*1024*1024?$"{n/1048576d:0.0} MiB":$"{n/1073741824d:0.00} GiB";
    Control LibraryPage()
    {
        library.ItemTemplate=new FuncDataTemplate<Family>((f,_)=>{
            if(f==null)return null;
            var art=new Image {Width=42,Height=42}; AttachArtwork(art,f.Icon);
            return Row(art,Stack(new TextBlock{Text=f.Name,FontWeight=FontWeight.Bold},Hint($"{f.Id:X16}  ·  {Size(f.Bytes)}  ·  {(f.DirectFolder==null?"Installed":"Direct Play")}")));
        });
        library.SelectionChanged+=(_,_)=>LibraryDetails();
        var body=new DockPanel();DockPanel.SetDock(details,Dock.Bottom);body.Children.Add(details);body.Children.Add(library);
        return Page(Stack(Row(Button("Refresh",RefreshLibrary),Button("Create Switch import",MakeImport),Button("Scan savings",()=>Compress(false)),Button("Compress",()=>Compress(true)),Button("Delete…",Delete))),body);
    }
    Family Selected=>library.SelectedItem as Family ?? throw new IOException("Select a game from the USB library.");
    async Task RefreshLibrary()
    {
        var v=Target;var key=KeyFile;status.Text="Reading the USB library…";
        var games=await Task.Run(()=>{
            v.Check();var k=RememberedKeys.Current.Open(key);var inventory=Library.Scan(v.Root,k,Token);
            var folders=new GameFolderWriter(v.Root,p=>GameFolderMetadata.Read(p,k,Token,artwork:true),Token,v.Check);
            inventory.IncludeGameFolders(folders.ReadLibrary());return inventory.Games.OrderBy(g=>g.Name).ToList();
        });
        library.ItemsSource=games;StartSavings(games,v,key);status.Text=$"{games.Count} games on {v.Root}";
    }
    async Task MakeImport()
    {
        var v=Target;var selected=library.SelectedItems!.Cast<Family>().ToList();if(selected.Count==0)throw new IOException("Select one or more games.");var k=RememberedKeys.Current.Open(KeyFile);
        if(selected.Where(g=>g.DirectFolder!=null).GroupBy(g=>g.Id).Any(g=>g.Count()>1))
            throw new IOException("Select one Direct Play folder per game.");
        var report=await Task.Run(()=>Library.CreateImports(v.Root,selected,k,Token,v.Check));
        status.Text=report.Errors.Count>0?string.Join("\n",report.Errors):$"{report.Ready} imports ready. Open Manager on your Switch with the drive connected.";
    }
    async Task Delete()
    {
        var games=library.SelectedItems!.Cast<Family>().ToList();var v=Target;var k=RememberedKeys.Current.Open(KeyFile);
        if(games.Count==0)throw new IOException("Select one or more installed games.");
        string direct=games.Any(g=>g.DirectFolder!=null)?" Direct Play will delete package files in the selected Games folders, including compressed originals.":"";
        if(!await Confirm("Delete selected games",$"Remove {games.Count} selected game(s) and their unshared files from {v.Root}?{direct} Your Switch saves are kept.\n\n"+string.Join("\n",games.Select(g=>g.Name)),"Delete selected"))return;
        long total=0;foreach(var game in games){var result=await Task.Run(()=>Library.Delete(v.Root,k,game,Token,v.Check));total+=result.Bytes;}
        await RefreshLibrary();status.Text=$"Freed {Size(total)}. Switch sync is ready.";
    }
    async Task Install()
    {
        var v=Target;var keyFile=KeyFile;var k=RememberedKeys.Current.Open(keyFile);var files=normalFiles.Select(f=>f.Path).ToArray(); bool compress=compressInstall.IsChecked==true;
        if(files.Length==0)return;
        var note=new Progress<string>(s=>status.Text=s);var meter=ActivityMeter();var queue=new PackageInstallQueue(files);status.Text="Reading packages…";
        await Task.Run(async ()=>{
            var packages=queue.Inspect(p=>Packages.Inspect(p,k,Token),Token);
            await queue.InstallAsync(PackageInstallQueue.Groups(packages,compress),async (g,_)=>{
                using var conversion=compress?new CompressionJob():null;
                var prepared=conversion!=null?await conversion.Convert(g.Packages,keyFile,note,Token):g.Packages;
                Installer.Write(v.Root,prepared,meter,Token,v.Check,updateKeys:k);
            },v.Check,Token);
        });
        foreach(var f in normalFiles.Where(f=>queue.Installed.Contains(f.Path)).ToArray())normalFiles.Remove(f);
        var report=queue.Report(null);StoreReport(report);await RefreshLibrary();status.Text=report;
    }
    Task Direct() => DirectTo(null);
    async Task DirectTo(string? exportRoot)
    {
        var v=exportRoot==null?Target:null;
        string keyFile=KeyFile;
        var k=RememberedKeys.Current.Open(keyFile);var files=directFiles.Select(f=>f.Path).ToArray();
        if(files.Length==0)return;
        bool compress=exportRoot!=null||compressDirect.IsChecked==true;
        if(compress && !await Confirm(DirectPlayCompression.Label,DirectPlayCompression.Help,"Continue"))return;
        var meter=ActivityMeter();var failures=new List<string>();
        var stage=new Progress<string>(s=>status.Text=s);
        var result=await Task.Run(async ()=>{
            GameFolderPackage Inspect(string path)=>GameFolderMetadata.Read(path,k,Token);
            List<GameFolderPackage> picked=[];
            foreach(var p in files)try{picked.Add(Inspect(p));}catch(Exception e)when(PackageInstallQueue.CanReport(e)){failures.Add(Path.GetFileName(p)+" — "+e.Message);}
            var result=new GameFolderCopyResult();
            if(exportRoot!=null) {
                await DirectPlayCompression.CopyFamilies(picked,k,keyFile,stage,Token,result,
                    game=>DirectPlayCompression.Export(exportRoot,game,stage,Token));
            } else {
                var writer=new GameFolderWriter(v!.Root,Inspect,Token,v.Check,(p,s,t)=>GameFolderPreparation.Open(p,s,k,t),singleCompressedCopy:compress);
                if(!compress)return writer.Copy(picked,meter);
                await DirectPlayCompression.CopyFamilies(picked,k,keyFile,stage,Token,result,
                    game=>Task.FromResult(writer.Copy([game],meter)));
            }
            return result;
        });
        foreach(var f in directFiles.Where(f=>result.Copied.Contains(f.Path)||result.Reused.Contains(f.Path)).ToArray())directFiles.Remove(f);
        if(exportRoot==null)await RefreshLibrary();failures.AddRange(result.Failures.Select(f=>Path.GetFileName(f.Path)+" — "+f.Reason));
        status.Text=$"{result.Copied.Count} copied · {result.Reused.Count} reused. "+string.Join("\n",failures.Concat(result.CleanupNotes));
    }
}

