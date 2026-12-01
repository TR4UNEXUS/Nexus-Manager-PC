using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class MainWindow
{
    readonly ObservableCollection<QueuedFile> normalFiles=[], directFiles=[];
    readonly CheckBox compressInstall=new(){Content="Compress during install"};
    Control QueuePage(bool direct)
    {
        var files=direct?directFiles:normalFiles;
        var list=new ListBox{ItemsSource=files,SelectionMode=SelectionMode.Multiple};
        list.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<QueuedFile>((f,_)=>f==null?null:Stack(
            new TextBlock{Text=Path.GetFileName(f.Path)},Hint($"{Size(f.Size)}   {f.Path}")));
        async Task Add(IEnumerable<string> paths)
        {
            var known=files.Select(f=>f.Path).ToArray();var scan=await Task.Run(()=>PackageDiscovery.Scan(paths,known,Token));
            foreach(var f in scan.Files)if(!direct||!f.Path.EndsWith(".nsx",StringComparison.OrdinalIgnoreCase))files.Add(f);
            status.Text=$"{files.Count} queued · {scan.Unreadable} unreadable · {scan.AlreadyQueued} duplicates";
        }
        var panel=Page(Stack(Hint(direct?"Drop packages or folders here. Copy to USB groups games, updates and DLC and prepares a Switch import.":"Drop packages or folders here. Review the queue, then install to the selected USB drive."),
            Row(Button("Add files…",async()=>await Add(await Files("Choose packages",["*.nsp","*.nsz","*.nsx","*.xci","*.xcz"]))),
                Button("Add folder…",async()=>{if(await Folder("Add a package folder") is string p) await Add([p]);}),
                Button("Remove selected",()=>{foreach(var f in list.SelectedItems!.Cast<QueuedFile>().ToList())files.Remove(f);return Task.CompletedTask;}),
                Button(direct?"Copy to USB":"Install to USB",direct?Direct:Install)),
            direct?new TextBlock{IsVisible=false}:compressInstall),list);
        DragDrop.SetAllowDrop(panel,true);
        panel.AddHandler(DragDrop.DropEvent,async (_,e)=>{
            var items=e.DataTransfer.TryGetFiles()?.Select(x=>x.TryGetLocalPath()).OfType<string>().ToArray();
            if(items!=null)await Run(()=>Add(items));
        });
        return panel;
    }
    static void StoreReport(string text)
    {
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NexusManagerPC","Logs");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"install-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]+".txt"),text);
    }
}
