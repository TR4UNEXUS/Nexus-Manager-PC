using System.Net.Sockets;
using System.Security.Cryptography;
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
            message.Text="Reading "+Path.GetFileName(path)+"…";
            try{selected.Add(await Task.Run(()=>GameFolderMetadata.Read(path,keys,token),token));}
            catch(Exception e)when(PackageInstallQueue.CanReport(e)){failures.Add(Path.GetFileName(path)+" — "+e.GetBaseException().Message);}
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
                    string ext=Path.GetExtension(part.SourcePath).ToLowerInvariant();
                    var game=part.Games.OrderBy(g=>g.Id).First();
                    using var source=new FileStream(part.SourcePath,FileMode.Open,FileAccess.Read,FileShare.Read,256*1024);
                    if(source.Length!=part.SourceLength || File.GetLastWriteTimeUtc(part.SourcePath)!=part.LastWriteUtc)
                        throw new IOException("The source file changed after selection.");
                    FileStream? temp=null;
                    string? digest=null;
                    try{
                        if(ext is ".nsz" or ".xcz"){
                            ext=ext==".xcz"?".xci":".nsp";
                            var tmp=Path.Combine(Path.GetTempPath(),"nexus-direct-"+Guid.NewGuid().ToString("N")+ext);
                            temp=new FileStream(tmp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,256*1024,FileOptions.DeleteOnClose);
                            message.Text=$"Converting {title} to {ext[1..].ToUpperInvariant()}…";
                            digest=await Task.Run(()=>{
                                var converter=GameFolderPreparation.Open(part.SourcePath,source,keys,token,cartridgeOutput:true)
                                    ?? throw new InvalidDataException("Could not read this compressed package.");
                                converter.Write(source,temp,token,_=>{});
                                temp.Flush();return converter.VerifyAndGetDigest(temp,token);
                            },token);
                        }
                        var input=temp??source;input.Position=0;
                        message.Text="Checking "+title+" before upload…";
                        digest??=Convert.ToHexString(await SHA256.HashDataAsync(input,token)).ToLowerInvariant();
                        input.Position=0;
                        var outputName=$"{game.Id:X16} [v{game.Version}]{ext}";
                        uploadBar.Visible=true;uploadBar.Value=0;message.Text="Sending "+title+" to USB…";
                        bool active=true;
                        var progress=new Progress<UploadSample>(s=>{
                            if(!active)return;
                            uploadBar.Value=(int)(1000*Math.Clamp(s.Bytes/(double)input.Length,0,1));
                            message.Text=s.BytesPerSecond>0?$"{title} · {s.Bytes/(double)input.Length:P0} · {s.BytesPerSecond/1048576:F1} MiB/s":"Finishing USB upload…";
                        });
                        try{await link.SendDirect(folder,family,outputName,input,digest,progress,token);}
                        finally{active=false;uploadBar.Visible=false;}
                    }finally{temp?.Dispose();}
                }
                message.Text="Adding "+title+" to HOME…";await link.LinkDirect(family,folder,token);
                directResults.Add((title,"Ready on HOME"));success++;
            }catch(Exception e)when(!token.IsCancellationRequested && (PackageInstallQueue.CanReport(e)||e is SocketException or OperationCanceledException)){
                failures.Add(title+" — "+e.GetBaseException().Message);directResults.Add((title,"Needs attention"));
            }
        }
        try{catalog=await ReadLibrary(link);BindArtwork();}
        catch(Exception e)when(e is IOException or SocketException){failures.Add("Reconnect to refresh the Switch library.");}
        ShowRows();message.Text=$"{success} game(s) ready on HOME.";
        if(failures.Count>0)MessageBox.Show(this,string.Join("\n",failures),"Direct Play results");
    }
}
