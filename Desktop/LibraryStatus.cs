using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

using Avalonia.Threading;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class MainWindow
{
    readonly Dictionary<Family,string> savings=[];
    CancellationTokenSource? autoScan;
    Task savingsWork=Task.CompletedTask;
    string[] mounted=[];

    static TabItem Nav(string label,string geometry,string color,Control content)
    {
        var icon=new Avalonia.Controls.Shapes.Path{Data=Geometry.Parse(geometry),Stroke=Brush.Parse(color),StrokeThickness=1.6,Width=20,Height=20,Stretch=Stretch.Uniform};
        var header=Row(icon,new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
        var item=new TabItem{Header=header,Content=content,Padding=new Thickness(10,7)};
        AutomationProperties.SetName(item,label);
        return item;
    }
    static void AttachArtwork(Image image,byte[]? data)
    {
        if(data is not {Length:>0})return;
        image.AttachedToVisualTree+=(_,_)=>{
            try{using var stream=new MemoryStream(data,false);image.Source=Bitmap.DecodeToWidth(stream,84);}
            catch(Exception e)when(e is ArgumentException or InvalidOperationException or IOException){image.Source=null;}
        };
        image.DetachedFromVisualTree+=(_,_)=>{var old=image.Source as Bitmap;image.Source=null;old?.Dispose();};
    }
    void LibraryDetails()
    {
        if(library.SelectedItem is not Family f){details.Text="";return;}
        string version=f.Members.OrderByDescending(m=>m.Metadata.Game.Version).Select(m=>m.DisplayVersion).FirstOrDefault(v=>!string.IsNullOrWhiteSpace(v))??"";
        string check=f.Complete?"Files present":"Review game files";
        details.Text=$"{f.Name}   {version}   ·   {f.Id:X16}   ·   {Size(f.Bytes)}   ·   {check}\n"+
          string.Join("    ",f.Members.Select(m=>$"{m.Metadata.Game.Kind} · v{m.Metadata.Game.Version} · {Size(m.Bytes)}"))+
          "\nCompression: "+f.Compression+"   ·   "+savings.GetValueOrDefault(f,"Savings not scanned")+
          "\n"+(GameCatalog.Get(f.Id)?.ElementAtOrDefault(1)??"");
    }
    async Task StopSavings()
    {
        autoScan?.Cancel();
        await savingsWork;
    }
    void StartSavings(List<Family> games,Volume target,string keyPath)
    {
        autoScan?.Cancel();
        var scan=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);autoScan=scan;savings.Clear();
        savingsWork=Scan();
        async Task Scan(){
            try{
                var keys=await Task.Run(()=>RememberedKeys.Current.Open(keyPath),scan.Token);
                foreach(var game in games.Where(g=>g.DirectFolder==null && g.Complete)){
                    scan.Token.ThrowIfCancellationRequested();target.Check();
                    try{
                        var preview=await Task.Run(()=>Compression.ReadPreviewEntries(target.Root,game,keys,scan.Token,target.Check),scan.Token);
                        using var task=new CompressionJob();
                        var result=await task.Estimate([],keyPath,new Progress<string>(),scan.Token,preview.Entries);
                        var estimate=result.Single(r=>r.GameId==game.Id);
                        savings[game]=(preview.BaseOnly?"Base only · ":"")+estimate.Savings;
                    }catch(Exception e)when(PackageInstallQueue.CanReport(e)){savings[game]="Savings unavailable";}
                    if(Equals(library.SelectedItem,game))LibraryDetails();
                }
            }catch(Exception e)when(e is OperationCanceledException or IOException or UnauthorizedAccessException){}
            finally{if(ReferenceEquals(autoScan,scan))autoScan=null;scan.Dispose();}
        }
    }
    static string[] MountedPaths()=>DriveInfo.GetDrives().Select(d=>d.Name).Where(n=>n.StartsWith("/Volumes/")||n.StartsWith("/media/")||n.StartsWith("/run/media/")||n.StartsWith("/mnt/")).Order().ToArray();

    async Task ReleaseChanges(bool automatic)
    {
        var version=typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
        string? previous=Preferences.Read("seen-release");
        if(automatic && (previous==version || previous==null)){if(previous==null)Preferences.Write("seen-release",version);return;}
        var dialog=new Window{Title=$"What’s new in Nexus Manager {version}",Width=510,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var ok=new Button{Content="Done"};ok.Click+=(_,_)=>dialog.Close();
        var panel=Stack(Hint("You can delete a healthy USB game even if another game has a damaged file, when Manager can tell which game owns it. Shared files stay on the drive. If Manager cannot check ownership, it tells you which file needs attention."),ok);
        panel.Margin=new Thickness(20);dialog.Content=panel;await dialog.ShowDialog(this);Preferences.Write("seen-release",version);
    }
}
