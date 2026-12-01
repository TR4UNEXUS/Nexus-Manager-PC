using Avalonia.Controls;
using Nexus.Pc;
using System.Diagnostics;
using Hats.Core;

namespace Nexus.Desktop;

internal sealed partial class MainWindow
{
    readonly ComboBox packs=new(){MinWidth=360};
    HatsRelease? hatsRelease;
    Control HatsPage()=>Stack(Hint("Install a Nexus HATS pack on your Switch microSD. Replaced files are backed up on this computer."),
        Row(Button("Find latest packs",FindPacks),Button("Open local ZIP…",LocalZip)),packs,Button("Install selected pack…",InstallHats));
    async Task FindPacks()
    {
        using var service=new ReleaseService();hatsRelease=await service.LatestAsync(Token);packs.ItemsSource=hatsRelease.Assets;packs.SelectedIndex=0;
        status.Text=hatsRelease.Title;
    }
    async Task LocalZip()
    {
        if((await Files("Choose HATS ZIP",["*.zip"],false)).FirstOrDefault() is not string p)return;
        var pack=await LocalPack.OpenAsync(p,Token);packs.ItemsSource=new[]{pack};packs.SelectedIndex=0;status.Text=pack.Restriction??pack.Label;
    }
    async Task InstallHats()
    {
        var volume=Target;var selected=packs.SelectedItem??throw new IOException("Choose a HATS pack.");
        if(await Folder("Choose a backup folder on this computer") is not string parent)return;
        string backup=Path.Combine(parent,"Nexus-HATS-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]);
        if(Paths.Overlap(volume.Root,parent))throw new IOException("Choose a backup folder outside the SD card.");
        if(!await Confirm("Install HATS",$"Install {selected} at {volume.Root}?\n\nBackup: {backup}","Install pack"))return;
        var engine=new Hats.Core.Installer();IProgress<JobProgress> meter=new Progress<JobProgress>(p=>{status.Text=p.Phase;bar.Value=p.Percent;canCancel=p.CanCancel;});
        await Task.Run(async()=>{
            if(selected is LocalPack local)await engine.RunLocalAsync(local,volume.Root,backup,[],_=>{},meter.Report,Token,volume.Check);
            else await engine.RunAsync(hatsRelease!,(PackAsset)selected,volume.Root,backup,[],_=>{},meter.Report,Token,volume.Check);
        });status.Text="HATS installed. Backup saved in "+backup;
    }
    async Task Compress(bool write)
    {
        var target=Target;var game=Selected;var path=KeyFile;var keys=RememberedKeys.Current.Open(path);
        if(game.DirectFolder!=null)throw new IOException("Choose an installed game to scan or compress.");
        using var task=new CompressionJob();var note=new Progress<string>(s=>status.Text=s);
        var meter=new Progress<CompressionUpdate>(p=>{status.Text=p.Stage;if(p.Fraction!=null)bar.Value=100*p.Fraction.Value;});
        if(!write){
            var preview=await Task.Run(()=>Compression.ReadPreviewEntries(target.Root,game,keys,Token,target.Check));
            var estimates=await task.Estimate([],path,note,Token,preview.Entries,meter);
            var estimate=estimates.Single(e=>e.GameId==game.Id);
            status.Text=$"{game.Name} · {(preview.BaseOnly?"Base game · ":"")}{estimate.Savings}";return;
        }
        if(!await Confirm("Compress game",$"Compress {game.Name} and replace its verified content on {target.Root}?","Compress"))return;
        var permissions=new Dictionary<string,Permission>(StringComparer.OrdinalIgnoreCase);
        while(true)try{
            if(File.Exists(task.Source))File.Delete(task.Source);
            await Task.Run(()=>Compression.Snapshot(target.Root,game,keys,task.Source,Token,target.Check,permissions));break;
        }catch(CompressionPermissionNeeded e){
            var requested=await Files("Choose the original package for "+game.Name,["*.nsp","*.nsz","*.xci","*.xcz"],false);
            if(requested.Length==0)return;
            var original=await Task.Run(()=>Packages.Inspect(requested[0],keys,Token));
            var match=original.Tickets.FirstOrDefault(p=>p.Id.Equals(e.RightsId,StringComparison.OrdinalIgnoreCase))??throw new IOException("This package does not contain the requested original permission.");
            permissions[match.Id]=match;
        }
        var source=await Task.Run(()=>Packages.Inspect(task.Source,keys,Token));
        var output=await task.Convert([source],path,note,Token,meter);
        if(output.Count!=1)throw new IOException("Expected one compressed package for this selection.");
        var progress=ActivityMeter();var saved=await Task.Run(()=>CompressedReplacement.Install(target.Root,game,keys,output[0],progress,Token,target.Check));
        await RefreshLibrary();status.Text=$"Freed {Size(saved)}. Open Switch Manager to sync the game.";
    }
    Control ToolsPage()=>Stack(Hint("Inspect your USB drive, recover an interrupted install, or check for a desktop update."),
        Row(Button("Drive details",InspectDrive),Button("Recover library",Recover),Button("USB Formatter…",OpenFormatter)),
        Row(Button("Check for updates",()=>Updates(true)),Button("What’s new",()=>ReleaseChanges(false)),Button("Buy me a coffee",()=>OpenUrl("https://www.buymeacoffee.com/TechRepairs4u"))));
    Task InspectDrive()
    {
        var d=Target;d.Check();var volume=new DriveInfo(d.Root);status.Text=$"{d.Root} · {d.Format} · {Size(d.Capacity)} total · {Size(volume.AvailableFreeSpace)} available";return Task.CompletedTask;
    }
    async Task Recover()
    {
        var v=Target;if(!await Confirm("Recover library","Finish or roll back interrupted Nexus operations on "+v.Root+"?","Recover"))return;
        await Task.Run(()=>{Library.RecoverInstallIfNeeded(v.Root,v.Check);if(Library.NeedsRecovery(v.Root)) Library.RecoverInterrupted(v.Root,v.Check);});await RefreshLibrary();
    }
    static Task OpenUrl(string url) {Process.Start(new ProcessStartInfo(url){UseShellExecute=true});return Task.CompletedTask;}
}
