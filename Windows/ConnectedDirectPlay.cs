using System.Net.Sockets;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class ConnectedSwitchPane
{
    readonly List<(string Name,string Status)> directResults=[];
    async Task DirectUpload()
    {
        if(connection is not PairedSwitch link||catalog?.DirectUploads!=true)return;
        using var pick=new OpenFileDialog{Title="Upload Direct Play games",Filter="Direct Play packages|*.nsp;*.xci;*.nsz;*.xcz",Multiselect=true};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        var store=RememberedKeys.Current;
        var keyFile=store.Restore();
        if(keyFile==null){
            using var choose=new OpenFileDialog{Title="Choose your prod.keys to read game details",Filter="Switch keys|*.keys|All files|*.*"};
            if(choose.ShowDialog(this)!=DialogResult.OK)return;
            store.Save(choose.FileName);
            keyFile=store.Store;
        }
        var keys=store.Open(keyFile);
        var token=lifetime.Token;
        var selected=new List<GameFolderPackage>();
        var failures=new List<string>();
        var success=0;directResults.Clear();
        foreach(var path in pick.FileNames){
            message.Text="Reading "+Path.GetFileName(path)+"â€¦";
            try{selected.Add(await Task.Run(()=>GameFolderMetadata.Read(path,keys,token),token));}
            catch(Exception e)when(PackageInstallQueue.CanReport(e)){failures.Add(Path.GetFileName(path)+" â€” "+e.GetBaseException().Message);}
        }
        var root=await link.Browse([]);
        var folders=root.Any(f=>f.Folder&&f.Name.Equals("Games",StringComparison.OrdinalIgnoreCase))?
            await link.Browse(["Games"]):new List<RemoteFile>();
        foreach(var group in selected.GroupBy(p=>p.FamilyId)){
            string title=GameFolderWriter.SuggestedName(group);
            try{
                string family=group.Key.ToString("X16"),suffix=" ["+family+"]";
                var matches=folders.Where(f=>f.Folder&&f.Name.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)).ToList();
                if(matches.Count>1)throw new IOException("More than one Direct Play folder matches this game.");
                string folder=matches.Count==1?matches[0].Name:title+suffix;
                foreach(var part in group){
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
                            ()=>message.Text="Checking the existing file on Switch USB · "+title);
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
