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
    readonly CheckBox compressDirect=new(){Content=DirectPlayCompression.Label};
    Control QueuePage(bool direct)
    {
        var files=direct?directFiles:normalFiles;
        var list=new ListBox{ItemsSource=files,SelectionMode=SelectionMode.Multiple};
        list.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<QueuedFile>((f,_)=>f==null?null:Stack(
            new TextBlock{Text=Path.GetFileName(f.Path)},Hint($"{Size(f.Size)}   {f.Path}")));
        async Task Add(IEnumerable<string> paths)
        {
            var known=files.Select(f=>f.Path).ToArray();var scan=await Task.Run(()=>PackageDiscovery.Scan(paths,known,Token,directPlay:direct));
            foreach(var f in scan.Files)files.Add(f);
            status.Text=$"{files.Count} queued · {scan.Unreadable} unreadable · {scan.AlreadyQueued} duplicates";
        }
        var panel=Page(Stack(Hint(direct?"Drop packages or folders here. Copy to USB groups games, updates and DLC and prepares a Switch import. " + GameFolderWriter.CapacityHelp:"Drop packages or folders here. Review the queue, then install to the selected USB drive."),
            Row(Button("Add files…",async()=>await Add(await Files("Choose packages",["*.nsp","*.nsz","*.nsx","*.xci","*.xcz"]))),
                Button("Add folder…",async()=>{if(await Folder("Add a package folder") is string p) await Add([p]);}),
                Button("Remove selected",()=>{foreach(var f in list.SelectedItems!.Cast<QueuedFile>().ToList())files.Remove(f);return Task.CompletedTask;}),
                Button(direct?"Copy to USB":"Install to USB",direct?Direct:Install)),
            direct?Row(compressDirect,Button("Save compressed folder… (beta)",async()=>{
                if(await Folder("Choose a folder on this PC or a mounted network share") is string path)await DirectTo(path);
            })):Row(compressInstall,Button("Scan savings",ScanQueue))),list);
        DragDrop.SetAllowDrop(panel,true);
        panel.AddHandler(DragDrop.DragOverEvent,(_,e)=>{
            e.DragEffects=!busy&&e.DataTransfer.TryGetFiles()!=null?DragDropEffects.Copy:DragDropEffects.None;
            e.Handled=true;
        });
        panel.AddHandler(DragDrop.DropEvent,async (_,e)=>{
            e.Handled=true;
            var items=e.DataTransfer.TryGetFiles()?.Select(x=>x.TryGetLocalPath()).OfType<string>().ToArray();
            if(items!=null)await Run(()=>Add(items));
        });
        return panel;
    }
    async Task ScanQueue()
    {
        if (normalFiles.Count == 0) throw new IOException("Add a game package to scan.");
        string path = KeyFile;
        var queue = new PackageInstallQueue(normalFiles.Select(f => f.Path).ToArray());
        var plans = await Task.Run(() => {
            var keys = RememberedKeys.Current.Open(path);
            return queue.Inspect(source => Packages.Inspect(source, keys, Token), Token);
        }, Token);
        var lines = new List<string>();
        var feedback = new Progress<string>(s => status.Text = s);
        var progress = new Progress<CompressionUpdate>(p => {
            status.Text = p.Stage;
            if (p.Fraction is double value) bar.Value = value * 100;
        });
        foreach (var group in PackageInstallQueue.Groups(plans, true))
        {
            using var scanner = new CompressionJob();
            try {
                var found = await scanner.Estimate(group.Packages.Select(p => p.Path), path, feedback, Token, meter: progress);
                lines.AddRange(found.Select(e => e.Name + "   ·   " + e.Savings));
            } catch (Exception e) when (PackageInstallQueue.CanReport(e)) {
                lines.Add(Path.GetFileName(group.Packages[0].Path) + "   ·   " + e.Message);
            }
        }
        lines.AddRange(queue.Failures.Select(f => Path.GetFileName(f.Path) + "   ·   " + f.Reason));
        var dialog = new Window { Title = "Estimated space savings", Width = 610, Height = 380, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var done = new Button { Content = "Done" };
        done.Click += (_, _) => dialog.Close();
        var panel = new DockPanel { Margin = new Avalonia.Thickness(16) };
        DockPanel.SetDock(done, Dock.Bottom);
        panel.Children.Add(done);
        panel.Children.Add(new ListBox { ItemsSource = lines });
        dialog.Content = panel;
        await dialog.ShowDialog(this);
        status.Text = $"Scan finished · {lines.Count} results";
    }
    static void StoreReport(string text)
    {
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NexusManagerPC","Logs");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"install-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]+".txt"),text);
    }
}
