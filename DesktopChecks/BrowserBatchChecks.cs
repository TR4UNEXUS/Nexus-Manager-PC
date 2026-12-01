using Nexus.Desktop;
using Nexus.Pc;

internal static class BrowserBatchChecks
{
    static readonly RemoteFile a = new("one.bin", false, 8), b = new("recvx", true, 0), c = new("café.nro", false, 2);
    static RemoteDirectory Source => new("SD", 11, "/switch", [a, b, c, new("keep", true, 0)]);
    static RemoteDirectory Target => new("USB", 22, "/switch", []);
    static void Check(bool ok) { if (!ok) throw new Exception("Storage browser regression."); }

    sealed class Storage : IBrowserStorage
    {
        public RemoteDirectory SourceListing=Source, Destination=Target;
        public List<string> Reviewed=[], Applied=[];
        public string? StopReview, StopApply;
        public Task<RemoteDirectory> BrowseStorage(string volume,IEnumerable<string> parts,CancellationToken token)
            => Task.FromResult(volume=="SD"?SourceListing:Destination);
        public Task<BrowserDeleteReview> ReviewDeletion(RemoteDirectory parent,RemoteFile item,CancellationToken token)
        {
            Reviewed.Add(item.Name);
            if(item.Name==StopReview)throw new IOException("Protected item.");
            string reply=$"NXDEL1\t{new string('a',64)}\t1\t{(item.Folder?1:0)}\t{item.Size}";
            return Task.FromResult(BrowserDeleteReview.Parse(parent,item,reply));
        }
        public Task DeleteReviewed(BrowserDeleteReview review,CancellationToken token)=>Apply(review.Address);
        public Task PasteItem(RemoteDirectory src,RemoteFile item,bool cut,RemoteDirectory dest,CancellationToken token)
            =>Apply(dest.Volume+":"+dest.Child(item.Name));
        Task Apply(string path)
        {
            Applied.Add(path);
            if(path==StopApply)throw new IOException("Disconnected.");
            return Task.CompletedTask;
        }
    }
    public static async Task Run()
    {
        var batch=new BrowserBatch();
        var storage=new Storage();
        string[] paths=[];
        bool consent=false;
        int prompts=0, refreshed=0;
        string status="";
        var ui=new BrowserFeedback((title,text,items,action)=>{prompts++;paths=items;return Task.FromResult(consent);},
            s=>status=s,()=>{refreshed++;return Task.CompletedTask;});
        async Task Error(Func<Task> call,string text)
        {
            try{await call();}catch(IOException ex)when(ex.Message.Contains(text)){return;}
            throw new Exception("Expected "+text);
        }

        await batch.Delete(storage,Source,[a,b],ui,default);
        Check(prompts==1 && paths.SequenceEqual(["SD:/switch/one.bin","SD:/switch/recvx"]) && storage.Applied.Count==0);
        storage.StopReview=b.Name;
        await Error(()=>batch.Delete(storage,Source,[a,b],ui,default),"Nothing was deleted");
        Check(prompts==1 && storage.Applied.Count==0);
        storage.StopReview=null;consent=true;
        batch.Stage(Source,[a,b,c],true);
        await batch.Delete(storage,Source,[a,b],ui,default);
        Check(prompts==2 && refreshed==1 && storage.Applied.SequenceEqual(paths) && batch.Clipboard!.Items.SequenceEqual([c]));
        storage.Applied.Clear();
        storage.StopApply="SD:/switch/recvx";
        await Error(()=>batch.Delete(storage,Source,[a,b,c],ui,default),"1 of 3 confirmed");
        Check(storage.Applied.Count==2 && status.Contains("1 later items"));
        storage.Applied.Clear();storage.StopApply=null;
        batch.Stage(Source,[a,b,c],true);
        storage.Destination=Target with { Items=[c] };
        await Error(()=>batch.Paste(storage,Target,ui,default),"already exists");
        Check(storage.Applied.Count==0 && batch.Clipboard!.Items.Length==3);
        storage.Destination=Target;
        storage.SourceListing=Source with{Generation=88};
        await Error(()=>batch.Paste(storage,Target,ui,default),"drive changed");
        storage.SourceListing=Source with{Items=[a,b]};
        await Error(()=>batch.Paste(storage,Target,ui,default),"changed");
        Check(storage.Applied.Count==0);
        storage.SourceListing=Source;consent=false;
        await batch.Paste(storage,Target,ui,default);
        Check(storage.Applied.Count==0 && batch.Clipboard!.Items.Length==3);
        consent=true;storage.StopApply="USB:/switch/recvx";
        await Error(()=>batch.Paste(storage,Target,ui,default),"1 of 3 confirmed");
        Check(storage.Applied.SequenceEqual(["USB:/switch/one.bin","USB:/switch/recvx"]) && batch.Clipboard!.Items.SequenceEqual([c]));
        storage.StopApply=null;
        await batch.Paste(storage,Target,ui,default);
        Check(batch.Clipboard==null && storage.Applied.Last()=="USB:/switch/café.nro");
        batch.Stage(Source,[a,c],false);
        await batch.Paste(storage,Target,ui,default);
        Check(batch.Clipboard?.Items.Length==2 && status.Contains("all 2"));
        var root=Source with{Path="/"};
        await Error(()=>Task.FromResult(batch.Stage(root,[a,new("switch",true,0)],true)),"cannot be moved");

        var temp=Directory.CreateTempSubdirectory("nexus-browser-qa-");
        try{
            var app=temp.CreateSubdirectory("switch/recvx");
            var assets=app.CreateSubdirectory("data");
            File.WriteAllText(Path.Combine(app.FullName,"ReCvX.NRO"),"entry");
            File.WriteAllText(Path.Combine(assets.FullName,"levels.dat"),"data");
            var tree=SwitchFolders.NroUploadTree(app.FullName);
            Check(tree.Count==4 && tree[0].FullName==app.FullName && tree[^1].Name=="ReCvX.NRO");
            await Error(()=>Task.FromResult(SwitchFolders.NroUploadTree(app.Parent!.FullName)),"own folder");
            var library=ConsoleLibrary.Parse($"NXREMOTE1\t{new string('a',32)}\nport\t-\trecvx\t2\t/switch/recvx/recvx.nro\nport\t-\tRoot\t2\t/switch/root.nro\nnotice\tNRO removal options: 22\n");
            Check(library.Rows[0].Kind=="nro" && library.Rows[0].NroFolder && !library.Rows[1].NroFolder);
        }finally{temp.Delete(true);}
        Console.WriteLine("Multi-select review, cancel, protected folders, partial operations, cross-drive cut, clipboard and NRO folder checks passed.");
    }
}
