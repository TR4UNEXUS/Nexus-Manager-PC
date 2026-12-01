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
    readonly TextBlock details = new() { TextWrapping=TextWrapping.Wrap };
    Volume Target => targets.SelectedItem is Volume item ? item : throw new IOException("Select your USB drive or SD card first.");
    string KeyFile => RememberedKeys.Current.Location is string f && File.Exists(f) ? f : throw new IOException("Choose your prod.keys file first.");
    CancellationToken Token => job?.Token ?? lifetime.Token;
    static readonly IBrush Accent = Brush.Parse("#96D6FF");

    internal MainWindow(bool smoke)
    {
        Title="Nexus Manager"; Width=1060; Height=725; MinWidth=780; MinHeight=520;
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
            if(!smoke && !busy && link==null && WifiTrust.Load()!=null && DateTime.UtcNow>=nextReconnect){
                nextReconnect=DateTime.UtcNow.AddSeconds(15);await Run(Connect);
            }
        };if(!smoke)pulse.Start();Closed+=(_,_)=>pulse.Stop();
        var frame = new DockPanel {Margin=new Thickness(20),LastChildFill=true};
        DockPanel.SetDock(header,Dock.Top); DockPanel.SetDock(footer,Dock.Bottom);
        frame.Children.Add(header);frame.Children.Add(footer);frame.Children.Add(tabs);Content=frame;
        targets.ItemTemplate = new FuncDataTemplate<Volume>((v,_)=> new TextBlock {Text=v==null?"":$"{v.Root}  ·  {v.Format}"});
        targets.SelectionChanged += (_,_)=>{ library.ItemsSource=null; details.Text=""; };
        tabs.ItemsSource=new[]{Tab("USB library",LibraryPage()),Tab("Install games",QueuePage(false)),Tab("Direct Play",QueuePage(true)),Tab("Connected Switch",ConnectedPage()),Tab("HATS installer",HatsPage()),Tab("Drive tools",ToolsPage())};
        keysLabel.Text=File.Exists(RememberedKeys.Current.Location) ? "Keys selected" : "No keys selected";
        Closing += (_,e)=>{ if(busy){ e.Cancel=true;status.Text="Wait for the current operation to finish before closing."; } };
        Closed += (_,_)=>{ lifetime.Cancel(); logo.Dispose(); };
        if (!smoke) Opened+=async (_,_)=>await Run(async ()=>{
            await FindVolumes();
            if (targets.SelectedItem!=null && File.Exists(RememberedKeys.Current.Location)) await RefreshLibrary();
            try { await Updates(false); } catch(HttpRequestException) { }
            if (WifiTrust.Load()!=null) await Connect();
        });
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
    static TabItem Tab(string name,Control content)=>new(){Header=name,Content=content};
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
        try { await action(); }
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
        _=Packages.OpenKeys(path);Preferences.Write("key-location",path);keysLabel.Text="Keys selected";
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
            var art=new Image {Width=42,Height=42}; if(f.Icon is {Length:>0} data)try{using var s=new MemoryStream(data);var b=new Bitmap(s);art.Source=b;art.DetachedFromVisualTree+=(_,_)=>{art.Source=null;b.Dispose();};} catch(ArgumentException){}
            return Row(art,Stack(new TextBlock{Text=f.Name,FontWeight=FontWeight.Bold},Hint($"{f.Id:X16}  ·  {Size(f.Bytes)}  ·  {(f.DirectFolder==null?"Installed":"Direct Play")}")));
        });
        library.SelectionChanged+=(_,_)=>{details.Text=library.SelectedItem is Family f?string.Join("\n",f.Members.Select(m=>$"{m.Metadata.Game.Kind}  ·  {m.DisplayVersion??("v"+m.Metadata.Game.Version)}  ·  {Size(m.Bytes)}"))+"\n"+(GameCatalog.Get(f.Id)?.ElementAtOrDefault(1)??""):"";};
        var body=new DockPanel();DockPanel.SetDock(details,Dock.Bottom);body.Children.Add(details);body.Children.Add(library);
        return Page(Stack(Row(Button("Refresh",RefreshLibrary),Button("Create Switch import",MakeImport),Button("Scan savings",()=>Compress(false)),Button("Compress",()=>Compress(true)),Button("Delete…",Delete))),body);
    }
    Family Selected=>library.SelectedItem as Family ?? throw new IOException("Select a game from the USB library.");
    async Task RefreshLibrary()
    {
        var v=Target;var key=KeyFile;status.Text="Reading the USB library…";
        var games=await Task.Run(()=>{
            v.Check();var k=Packages.OpenKeys(key);var list=Library.Scan(v.Root,k,Token).Games;
            var folders=new GameFolderWriter(v.Root,p=>GameFolderMetadata.Read(p,k,Token,artwork:true),Token,v.Check);
            list.AddRange(folders.ReadLibrary());return list.OrderBy(g=>g.Name).ToList();
        });
        library.ItemsSource=games;status.Text=$"{games.Count} games on {v.Root}";
    }
    async Task MakeImport()
    {
        var v=Target;var selected=library.SelectedItems!.Cast<Family>().ToList();if(selected.Count==0)throw new IOException("Select one or more games.");var k=Packages.OpenKeys(KeyFile);
        var report=await Task.Run(()=>Library.CreateImports(v.Root,selected,k,Token,v.Check));
        status.Text=report.Errors.Count>0?string.Join("\n",report.Errors):$"{report.Ready} imports ready. Open Manager on your Switch with the drive connected.";
    }
    async Task Delete()
    {
        var games=library.SelectedItems!.Cast<Family>().ToList();var v=Target;var k=Packages.OpenKeys(KeyFile);
        if(games.Count==0)throw new IOException("Select one or more installed games.");
        if(games.Any(g=>g.DirectFolder!=null))throw new IOException("Use Switch Manager to unlink a Direct Play folder.");
        if(!await Confirm("Delete selected games",$"Remove {games.Count} selected game(s) and their unshared files from {v.Root}? Your Switch saves are kept.\n\n"+string.Join("\n",games.Select(g=>g.Name)),"Delete selected"))return;
        long total=0;foreach(var game in games){var result=await Task.Run(()=>Library.Delete(v.Root,k,game,Token,v.Check));total+=result.Bytes;}
        await RefreshLibrary();status.Text=$"Freed {Size(total)}. Switch sync is ready.";
    }
    async Task Install()
    {
        var v=Target;var keyFile=KeyFile;var k=Packages.OpenKeys(keyFile);var files=normalFiles.Select(f=>f.Path).ToArray(); bool compress=compressInstall.IsChecked==true;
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
    async Task Direct()
    {
        var v=Target;var k=Packages.OpenKeys(KeyFile);var files=directFiles.Select(f=>f.Path).ToArray();
        if(files.Length==0)return;
        var meter=ActivityMeter();var failures=new List<string>();
        var result=await Task.Run(()=>{
            GameFolderPackage Inspect(string path)=>GameFolderMetadata.Read(path,k,Token);
            List<GameFolderPackage> picked=[];
            foreach(var p in files)try{picked.Add(Inspect(p));}catch(Exception e)when(PackageInstallQueue.CanReport(e)){failures.Add(Path.GetFileName(p)+" — "+e.Message);}
            return new GameFolderWriter(v.Root,Inspect,Token,v.Check,(p,s,t)=>GameFolderPreparation.Open(p,s,k,t)).Copy(picked,meter);
        });
        foreach(var f in directFiles.Where(f=>result.Copied.Contains(f.Path)||result.Reused.Contains(f.Path)).ToArray())directFiles.Remove(f);
        await RefreshLibrary();failures.AddRange(result.Failures.Select(f=>Path.GetFileName(f.Path)+" — "+f.Reason));
        status.Text=$"{result.Copied.Count} copied · {result.Reused.Count} reused. "+string.Join("\n",failures.Concat(result.CleanupNotes));
    }
}

