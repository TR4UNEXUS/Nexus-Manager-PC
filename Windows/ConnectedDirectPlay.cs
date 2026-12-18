using System.Net.Sockets;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class ConnectedSwitchPane
{
    readonly List<(string Name,string Status)> directResults=[];
    async Task DirectUpload()
    {
        using var pick=new OpenFileDialog{Title="Upload Direct Play games",Filter="Direct Play packages|*.nsp;*.xci;*.nsz;*.xcz",Multiselect=true};
        if(pick.ShowDialog(this)==DialogResult.OK)await DirectUpload(pick.FileNames);
    }
    async Task DirectUpload(string[] paths)
    {
        if(connection is not PairedSwitch link||catalog?.DirectUploads!=true)return;
        var token=lifetime.Token;
        message.Text="Looking for Direct Play games...";
        var scan=await Task.Run(()=>PackageDiscovery.Scan(paths,[],token,directPlay:true),token);
        if(scan.Files.Count==0){
            message.Text="No readable NSP, NSZ, XCI or XCZ files found. Drop game files or a folder containing them.";
            return;
        }
        var store=RememberedKeys.Current;
        var keyFile=store.Restore();
        if(keyFile==null){
            using var choose=new OpenFileDialog{Title="Choose your prod.keys to read game details",Filter="Switch keys|*.keys|All files|*.*"};
            if(choose.ShowDialog(this)!=DialogResult.OK)return;
            store.Save(choose.FileName);
            keyFile=store.Store;
        }
        var keys=store.Open(keyFile);
        var selected=new List<GameFolderPackage>();
        var failures=new List<string>();
        var success=0;directResults.Clear();
        if(scan.Unreadable>0)failures.Add($"{scan.Unreadable} paths could not be read.");
        foreach(var file in scan.Files){
            var path=file.Path;
            message.Text="Reading "+Path.GetFileName(path)+"â€¦";
            try{selected.Add(await Task.Run(()=>GameFolderMetadata.Read(path,keys,token),token));}
            catch(Exception e)when(PackageInstallQueue.CanReport(e)){failures.Add(Path.GetFileName(path)+" â€” "+e.GetBaseException().Message);}
        }
        if(selected.Count==0){
            ShowRows();message.Text="No Direct Play games could be read.";
            MessageBox.Show(this,string.Join("\n",failures),"Direct Play results");return;
        }
        bool beta = directCompression.Checked;
        if(beta && MessageBox.Show(this, DirectPlayCompression.Help, DirectPlayCompression.Label,
            MessageBoxButtons.OKCancel, MessageBoxIcon.Information)!=DialogResult.OK)return;
        var stage = new Progress<string>(s => message.Text = s);
        var root=await link.Browse([]);
        var folders=root.Any(f=>f.Folder&&f.Name.Equals("Games",StringComparison.OrdinalIgnoreCase))?
            await link.Browse(["Games"]):new List<RemoteFile>();
        if(!beta && selected.GroupBy(p=>p.FamilyId).Any(g=>g.Count()>256) &&
            MessageBox.Show(this, GameFolderWriter.CapacityHelp+"\n\nContinue uploading?", "Large Direct Play game",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Information)!=DialogResult.OK)return;
        int familyCount=selected.Select(p=>p.FamilyId).Distinct().Count();
        int nextFile=1;
        foreach(var group in selected.GroupBy(p=>p.FamilyId)){
            int fileIndex=nextFile;
            nextFile+=beta ? 1 : group.Count();
            string title=GameFolderWriter.SuggestedName(group);
            try{
                string family=group.Key.ToString("X16"),suffix=" ["+family+"]";
                var matches=folders.Where(f=>f.Folder&&f.Name.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)).ToList();
                if(matches.Count>1)throw new IOException("More than one Direct Play folder matches this game.");
                string folder=matches.Count==1?matches[0].Name:title+suffix;
                using var job = beta ? new CompressionJob() : null;
                if (!beta && group.Count()>GameFolderWriter.MaxPackages)
                    throw new IOException($"Select up to {GameFolderWriter.MaxPackages:N0} packages per game, including the base, update and DLC.");
                IReadOnlyList<GameFolderPackage> parts = group.ToArray();
                if (job != null) {
                    parts = [await DirectPlayCompression.Prepare(job, parts, keys, keyFile, stage, token)];
                    if (matches.Count == 1) {
                        var existing = await link.Browse(["Games", folder]);
                        var game = parts[0].Games.OrderBy(g=>g.Id).First();
                        var filename = $"{game.Id:X16} [v{game.Version}].nsp";
                        if (existing.Any(f => f.Folder || !f.Name.Equals(filename,StringComparison.OrdinalIgnoreCase)))
                            throw new IOException("This game folder contains other files. Use a fresh destination for the compressed copy.");
                    }
                }
                foreach(var part in parts){
                    var game=part.Games.OrderBy(g=>g.Id).First();
                    var compressed=Path.GetExtension(part.SourcePath).ToLowerInvariant() is ".nsz" or ".xcz";
                    message.Text=(compressed?"Converting on this PC · ":"Checking on this PC · ")+title;
                    using var package=await Task.Run(()=>DirectUploadPackage.Prepare(part,keys,token),token);
                    var outputName=$"{game.Id:X16} [v{game.Version}]{package.Extension}";
                    long size=package.Content.Length;
                    uploadBar.Visible=true;uploadBar.Value=0;message.Text="Waiting for the Switch · "+title;
                    bool active=true;
                    var progress=new Progress<UploadSample>(s=>{
                        if(!active)return;
                        uploadBar.Value=(int)(1000*Math.Clamp(s.Bytes/(double)size,0,1));
                        message.Text=s.DirectPlayStatus(title,size);
                    });
                    try{
                        await link.SendDirect(folder,family,outputName,package.Content,package.Digest,progress,token,
                            ()=>message.Text="Checking the existing file on Switch USB · "+title,fileIndex++,beta ? familyCount : selected.Count);
                    }finally{active=false;uploadBar.Visible=false;}
                }
                message.Text="Adding "+title+" to HOMEâ€¦";await link.LinkDirect(family,folder,token);
                directResults.Add((title,"Ready on HOME"));success++;
            }catch(Exception e)when(!token.IsCancellationRequested && (PackageInstallQueue.CanReport(e)||e is SocketException or OperationCanceledException)){
                failures.Add(title+" â€” "+e.GetBaseException().Message);directResults.Add((title,"Needs attention"));
            }
        }
        try{catalog=await ReadLibrary(link);BindArtwork();}
        catch(Exception e)when(e is IOException or SocketException){failures.Add("Reconnect to refresh the Switch library.");}
        ShowRows();message.Text=$"{success} game(s) ready on HOME.";
        if(failures.Count>0)MessageBox.Show(this,string.Join("\n",failures),"Direct Play results");
    }
}
