using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LibHac.Common.Keys;

namespace Nexus.Pc;

// Only files selected and parsed locally can be checked. The Switch asks by
// index and exact range, never by PC path. No keys or tickets leave this class.
public sealed class NetworkPcScan
{
    const int Window=4096;
    internal sealed record Range(long Offset,long Length,byte[] Expected);
    internal sealed record Item(string Path,string Relative,long Size,DateTime Modified,
        string Fingerprint,IReadOnlyList<Range> Ranges,IReadOnlyList<Game> Games);
    public sealed class Selection
    {
        readonly string root;
        readonly Item[] items;
        public string Name {get;}
        public string TitleId {get;}
        public string Description {get;}
        internal Selection(string root,ulong family,string name,Item[] items,Game[] games)
        {
            this.root=root;this.items=items;
            Name=name;TitleId=family.ToString("X16",CultureInfo.InvariantCulture);
            var parts=new List<string>();
            if(games.Any(g=>g.Kind=="Base game"))parts.Add("Base");
            if(games.Any(g=>g.Kind=="Update"))parts.Add("latest update");
            int dlc=games.Count(g=>g.Kind=="DLC");
            if(dlc>0)parts.Add($"{dlc} DLC");
            if(games.Any(g=>g.Kind=="Data patch"))parts.Add("data patch");
            Description=string.Join(" + ",parts)+$" · {items.Length} file(s)";
        }
        public byte[] Plan(string profile,string folder,bool microSd,CancellationToken cancel)
        {
            if(profile.Length!=64 || !profile.All(Uri.IsHexDigit) || !folder.StartsWith('/') ||
                folder.Any(char.IsControl) || items.Length is <1 or >GameFolderWriter.MaxPackages)
                throw new IOException("Invalid network folder or too many packages for one game.");
            var text=new StringBuilder().Append(profile).Append('\t').Append(folder).Append('\t')
                .Append(TitleId).Append(microSd?"\tSD\n":"\tUSB\n");
            foreach(var item in items){
                cancel.ThrowIfCancellationRequested();
                CheckFile(root,item.Path,item.Size,item.Modified);
                text.Append(item.Size.ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(item.Fingerprint).Append('\t').Append(item.Relative).Append('\n');
            }
            var plan=new UTF8Encoding(false,true).GetBytes(text.ToString());
            if(plan.Length>384*1024)throw new IOException("This game's list of file names is too long. Shorten the folder names.");
            return plan;
        }

        public string Check(string request,IProgress<string> progress,CancellationToken cancel)
        {
            static bool Num(string value,out long n)=>long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out n);
            if(request.Split(' ') is not ["HASH",var challenge,var ix,var at,var len,var pos] ||
               challenge.Length!=16 || !challenge.All(Uri.IsHexDigit) || !Num(ix,out var index) || index>=items.Length ||
               !Num(at,out var offset) || !Num(len,out var length) || !Num(pos,out var middle) ||
               length<2*1024*1024 || middle<Window || middle>length-2*Window)
                throw new InvalidDataException("Invalid check request. Reconnect and scan again.");
            var item=items[(int)index];
            var range=item.Ranges.SingleOrDefault(r=>r.Offset==offset && r.Length==length)
                ?? throw new InvalidDataException("The PC and Switch found different game data. Check the server folder.");
            cancel.ThrowIfCancellationRequested();
            CheckFile(root,item.Path,item.Size,item.Modified);
            using var input=File.OpenRead(item.Path);
            if(input.Length!=item.Size || Fingerprint(input)!=item.Fingerprint)throw Changed();
            var answer=Hash(input,range,challenge,middle,progress,cancel);
            CheckFile(root,item.Path,item.Size,item.Modified);
            return answer;
        }
    }

    public IReadOnlyList<Selection> Games {get;}
    public IReadOnlyList<string> Skipped {get;}
    NetworkPcScan(List<Selection> games,List<string> skipped){Games=games;Skipped=skipped;}

    static IOException Changed()=>new("A package changed during the PC scan. Scan the same folder again.");
    static void CheckFile(string root,string path,long length,DateTime stamp)
    {
        var file=new FileInfo(path);
        if(!file.Exists || file.Length!=length || file.LastWriteTimeUtc!=stamp ||
            file.Attributes.HasFlag(FileAttributes.ReparsePoint))throw Changed();
        for(var dir=file.Directory;dir!=null;dir=dir.Parent){
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw Changed();
            if(dir.FullName==root)return;
        }
        throw Changed();
    }

    // Match netplay::Fingerprint on the console, including overlapping windows.
    static string Fingerprint(Stream file)
    {
        if(file.Length<Window)throw new InvalidDataException("Package is too short.");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> bytes=stackalloc byte[Window];
        foreach(long offset in new[]{0L,(file.Length-Window)/2,file.Length-Window}){
            file.Position=offset;file.ReadExactly(bytes);hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // Read the entire requested raw member once, including the three samples.
    // Independently match the PC's manifest before sending any digest.
    internal static string Hash(Stream file,Range range,string challenge,long middle,IProgress<string> progress,CancellationToken cancel)
    {
        using var full=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sample=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sample.AppendData(Encoding.ASCII.GetBytes(challenge));
        file.Position=range.Offset;
        long total=range.Length,done=0;
        long[] windows=[0,middle,total-Window];
        var clock=System.Diagnostics.Stopwatch.StartNew();
        long last=0;
        var buffer=ArrayPool<byte>.Shared.Rent(1024*1024);
        try{
            while(done<total){
                cancel.ThrowIfCancellationRequested();
                int n=(int)Math.Min(total-done,buffer.Length);
                file.ReadExactly(buffer,0,n);
                full.AppendData(buffer,0,n);
                foreach(long start in windows){
                    long left=Math.Max(done,start),right=Math.Min(done+n,start+Window);
                    if(right>left)sample.AppendData(buffer,(int)(left-done),(int)(right-left));
                }
                done+=n;
                if(clock.ElapsedMilliseconds-last>=250 || done==total){
                    last=clock.ElapsedMilliseconds;
                    progress.Report($"Checking on PC · {100d*done/total:0}% · {done/1048576d/Math.Max(.001,clock.Elapsed.TotalSeconds):0.0} MiB/s");
                }
            }
            cancel.ThrowIfCancellationRequested();
            byte[] digest=full.GetHashAndReset();
            if(!CryptographicOperations.FixedTimeEquals(digest,range.Expected))
                throw new InvalidDataException("The game data does not match its manifest. Check the original file.");
            return Convert.ToHexString(digest)+"|"+Convert.ToHexString(sample.GetHashAndReset());
        }finally{ArrayPool<byte>.Shared.Return(buffer);}
    }

    public static NetworkPcScan Read(string folder,KeySet keys,IProgress<string> progress,CancellationToken cancel)
    {
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if(!Directory.Exists(root))throw new IOException("Open this server folder on the PC first.");
        var files=new List<string>();var skipped=new List<string>();
        var pending=new Stack<DirectoryInfo>();pending.Push(new(root));
        int visited=0;
        while(pending.TryPop(out var dir)){
            cancel.ThrowIfCancellationRequested();
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
            foreach(var entry in dir.EnumerateFileSystemInfos()){
                cancel.ThrowIfCancellationRequested();
                if(++visited>131072)throw new IOException("Select a smaller game folder.");
                if(entry.Name.StartsWith('.') || entry.Name.StartsWith('$') || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                if(entry is DirectoryInfo child){pending.Push(child);continue;}
                var ext=entry.Extension.ToLowerInvariant();
                if(ext is ".nsp" or ".xci"){
                    if(files.Count>=8192)throw new IOException("Choose a folder with up to 8,192 NSP and XCI files.");
                    files.Add(entry.FullName);
                }
                else if(ext is ".nsz" or ".xcz")skipped.Add(entry.Name+" — Convert on NAS first.");
            }
        }
        var groups=new Dictionary<ulong,List<Item>>();
        var titles=new Dictionary<ulong,string>();int current=0;
        var timer=System.Diagnostics.Stopwatch.StartNew();
        foreach(var path in files.Order(StringComparer.Ordinal)){
            cancel.ThrowIfCancellationRequested();
            var relative=Path.GetRelativePath(root,path).Replace(Path.DirectorySeparatorChar,'/');
            current++;
            if(current==1 || current==files.Count || timer.ElapsedMilliseconds>=125){
                progress.Report($"Scanning on PC · {current}/{files.Count} · {Path.GetFileName(path)}");
                timer.Restart();
            }
            try{
                if(relative.Any(char.IsControl) || relative.Contains('\\') || relative.StartsWith("../",StringComparison.Ordinal) ||
                   Path.IsPathRooted(relative) || Encoding.UTF8.GetByteCount(relative)>254)
                    throw new IOException("Shorten the path or remove unsupported characters.");
                var info=new FileInfo(path);
                long size=info.Length;var stamp=info.LastWriteTimeUtc;
                CheckFile(root,path,size,stamp);
                using var input=File.OpenRead(path);
                var manifests=new List<Manifest>();
                var package=Packages.Inspect(path,input,keys,cancel,manifests,
                    allowEditedNsp:Path.GetExtension(path).Equals(".nsp",StringComparison.OrdinalIgnoreCase));
                var family=manifests.First().Family;
                if(family==0 || manifests.Any(m=>m.Family!=family))
                    throw new IOException("Select a separate package for each game.");
                var ranges=package.Files.Where(c=>!c.IsMeta && c.Part.StoredSize==0 && c.ExpectedHash?.Length==32)
                    .Select(c=>new Range(c.Part.Offset,c.Part.Size,c.ExpectedHash!)).ToArray();
                var item=new Item(path,relative,size,stamp,Fingerprint(input),ranges,package.Games);
                CheckFile(root,path,size,stamp);
                if(!groups.TryGetValue(family,out var group))groups[family]=group=[];
                group.Add(item);
                var title=manifests.Select(TitleCatalogue.GameName).FirstOrDefault(n=>!string.IsNullOrWhiteSpace(n));
                if(title!=null)titles.TryAdd(family,title);
            }catch(Exception e)when(PackageInstallQueue.CanReport(e)){skipped.Add(relative+" — "+e.Message);}
        }
        var selections=new List<Selection>();
        foreach(var (family,items) in groups){
            cancel.ThrowIfCancellationRequested();
            var currentVersions=items.SelectMany(i=>i.Games.Select(g=>(Item:i,Game:g)))
                .GroupBy(x=>(x.Game.Kind,x.Game.Id))
                .SelectMany(g=>{var version=g.Max(x=>x.Game.Version);return g.Where(x=>x.Game.Version==version);}).ToArray();
            var chosen=currentVersions.Select(x=>x.Item).Distinct().ToArray();
            var games=currentVersions.Select(x=>x.Game).Distinct().ToArray();
            var main=chosen.FirstOrDefault(i=>i.Games.Any(g=>g.Kind=="Base game"))??chosen[0];
            var name=titles.GetValueOrDefault(family)??Path.GetFileNameWithoutExtension(main.Path).Split(" [")[0];
            selections.Add(new(root,family,name,chosen,games));
        }
        return new(selections,skipped);
    }
}
