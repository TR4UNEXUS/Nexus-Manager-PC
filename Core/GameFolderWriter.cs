using Nexus.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Nexus.Pc;

public sealed class GameFolderCopyResult
{
    public List<string> Copied { get; } = [];
    public List<string> Reused { get; } = [];
    public List<string> Folders { get; } = [];
    public List<InstallFailure> Failures { get; } = [];
    public int OldUpdatesRemoved { get; internal set; }
    public List<string> CleanupNotes { get; } = [];
    public int IndexesBuilt { get; internal set; }
    public int IndexesReused { get; internal set; }
}

// A folder is identified by the application IDs in its packages. This also finds
// hand-made folders and survives a user renaming one or moving to a different PC.
public sealed class GameFolderWriter(string root, Func<string, GameFolderPackage> inspect,
    CancellationToken token, Action? checkVolume = null,
    Func<string,Stream,CancellationToken,GameFolderPreparation?>? prepare = null,
    Func<string,Stream,CancellationToken,Action<long,long>,GameFolderIndexFiles>? index = null,
    bool singleCompressedCopy = false)
{
    // Matches Switch direct_play_limits.hpp. Count final paths, not compressed originals.
    public const int MaxPackages = 1024;
    const int MaxPathBytes = 255, BufferSize = 1024 * 1024;
    public const string CapacityHelp = "For more than 256 packages per game, use Switch Manager 0.2.91 or later.";
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<string> Parts = new(["base","game","update","updates","dlc","add-ons","addons"], Names);
    static readonly HashSet<string> SystemNames = new(["System Volume Information","Nintendo","emuMMC","atmosphere","bootloader",
        "registered","placehld","private","config","switch","nexusmanager","nexus-pc","nexus-usb"], Names);
    static readonly HashSet<string> CollectionNames = new(["games","library","packages","downloads","nsps","xcis","nsp","xci","nsz","xcz"], Names);
    sealed record Folder(string Path, ulong? Family, List<string> Files)
    {
        public HashSet<string> LinkPaths { get; init; } = new(Names);
        public int EntryCount { get; set; }
    }
    sealed record Plan(GameFolderPackage Package, long InputBytes, DateTime LastWriteUtc, GameFolderPreparation? Preparation);
    readonly Dictionary<string,GameFolderPackage> known = new(Names);

    internal static bool Supported(string path) => Path.GetExtension(path).ToLowerInvariant() is ".nsp" or ".nsz" or ".xci" or ".xcz";
    static string LinkPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch { ".nsz"=>Path.ChangeExtension(path,".nsp"), ".xcz"=>Path.ChangeExtension(path,".xci"), _=>path };
    static bool Excluded(string leaf) => leaf.StartsWith('.') || leaf.StartsWith('$') || SystemNames.Contains(leaf);
    static bool ReservedFolder(string name) => Excluded(name) || Parts.Contains(name) || CollectionNames.Contains(name);
    static string Clean(string name, int limit)
    {
        var result = new StringBuilder();
        int used = 0;
        foreach (var character in name.EnumerateRunes())
        {
            var value = Rune.IsControl(character) || "<>:\"/\\|?*".Contains(character.ToString(),StringComparison.Ordinal) ? new Rune(' ') : character;
            if (used + value.Utf8SequenceLength > limit) break;
            if (Rune.IsWhiteSpace(value) && (result.Length == 0 || result[^1] == ' ')) continue;
            result.Append(value.ToString());
            used += value.Utf8SequenceLength;
        }
        var answer = result.ToString().Trim(' ','.','$');
        var stem = answer.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length==4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "123456789Â¹Â²Â³".Contains(stem[3])))
            answer = Clean("_"+answer,limit);
        return answer;
    }

    void Check()
    {
        token.ThrowIfCancellationRequested();
        checkVolume?.Invoke();
    }

    string Safe(string path) => Installer.LocalPath(root,Path.GetRelativePath(root,path));
    string StagePath() => Installer.LocalPath(root,"nexus/pc-import/v1/game-folders/transfer.partial");
    bool Fits(string path) => Encoding.UTF8.GetByteCount("/"+Path.GetRelativePath(root,path).Replace('\\','/')) <= MaxPathBytes;

    // Match the Switch scanner's directory rules and limits. Never append to a
    // folder the Switch cannot read as a single game.
    Folder ReadFolder(string path)
    {
        List<string> files = [];
        HashSet<string> linkPaths = new(Names);
        ulong? family = null;
        Queue<(string Path,int Depth)> dirs = new();
        dirs.Enqueue((path,0));
        int visited = 1, entries = 0;
        while (dirs.TryDequeue(out var current))
        {
            foreach (var child in Directory.EnumerateFileSystemEntries(current.Path))
            {
                Check();
                if (++entries > 8192) throw new InvalidDataException("Too many entries in the game folder.");
                var leaf = Path.GetFileName(child);
                if (Excluded(leaf)) continue;
                var attributes = File.GetAttributes(child);
                bool directory = attributes.HasFlag(FileAttributes.Directory);
                if (directory ? current.Depth == 0 && !Parts.Contains(leaf) : !Supported(child)) continue;
                if (attributes.HasFlag(FileAttributes.ReparsePoint) || !Fits(child))
                    throw new IOException("A game folder contains a link or a path too long for Switch.");
                if (directory)
                {
                    if (++visited > 128 || current.Depth >= 6) throw new IOException("Too many nested game folders.");
                    dirs.Enqueue((child,current.Depth+1));
                }
                else
                {
                    if (files.Count >= 3 * MaxPackages || (linkPaths.Add(LinkPath(child)) && linkPaths.Count > MaxPackages))
                        throw new IOException($"Direct Play supports up to {MaxPackages:N0} packages per game, including the base, update and DLC.");
                    var package = inspect(child);
                    if (family.HasValue && family != package.FamilyId) throw new InvalidDataException("Mixed game folder.");
                    family = package.FamilyId;
                    files.Add(child);
                    known[child] = package;
                }
            }
        }
        return new(path,family,files){EntryCount=entries,LinkPaths=linkPaths};
    }

    HashSet<string> ReadLinkedPaths()
    {
        var linked=new HashSet<string>(Names);
        var registered=Safe(Path.Combine(root,"registered"));
        if(!Directory.Exists(registered))return linked;
        foreach(var shard in Directory.EnumerateDirectories(registered)) {
            Check();
            if(Path.GetFileName(shard).Length!=8 || !Path.GetFileName(shard).All(Uri.IsHexDigit))continue;
            foreach(var file in Directory.EnumerateFiles(Safe(shard),"*.nca")) {
                Check();
                if(new FileInfo(Safe(file)).Length!=512)continue;
                var data=File.ReadAllBytes(file);
                if(data.Length!=512 || !data.AsSpan(0,8).SequenceEqual("NXPKREF1"u8))continue;
                int end=Array.IndexOf(data,(byte)0,56);
                if(end<=56 || end>311)throw new IOException("A USB game link could not be identified.");
                linked.Add(new UTF8Encoding(false,true).GetString(data,56,end-56));
            }
        }
        return linked;
    }

    public static string SuggestedName(IEnumerable<GameFolderPackage> packages)
    {
        var ordered = packages.OrderByDescending(p=>p.Games.Any(g=>g.Kind=="Base game")).ToList();
        if (ordered.Count==0) throw new ArgumentException("Select at least one package.",nameof(packages));
        var id = ordered[0].FamilyId;
        if (ordered.Any(p=>p.FamilyId!=id)) throw new ArgumentException("Select packages for a single game.",nameof(packages));
        var title = ordered.Select(p=>p.Title).FirstOrDefault(t=>!string.IsNullOrWhiteSpace(t));
        if (string.IsNullOrWhiteSpace(title))
        {
            string stem = Path.GetFileNameWithoutExtension(ordered.First().SourcePath);
            int tag = stem.IndexOf('[');
            title = (tag >= 0 ? stem[..tag] : stem).Trim();
        }
        string name = Clean(title,100);
        if (name.Length == 0) return $"Game {id:X16}";
        return ReservedFolder(name) ? $"{name} [{id:X16}]" : name;
    }

    static bool Overlap(GameFolderPackage a, GameFolderPackage b) =>
        a.Games.Select(g=>(g.Id,g.Kind,g.Version)).Intersect(b.Games.Select(g=>(g.Id,g.Kind,g.Version))).Any();

    Folder ChooseFolder(string games,List<Folder> folders,ulong id,string name)
    {
        var candidates = folders.Where(f=>f.Family==id).ToList();
        // Older PC builds could leave an update-only [PC Ready] folder beside
        // the actual game. Put future parts with the base whenever it is present.
        var matching = candidates.OrderByDescending(f=>f.Files.Any(path=>known[path].Games.Any(g=>g.Kind=="Base game")))
            .ThenByDescending(f=>f.Files.SelectMany(path=>known[path].Games).Select(game=>game.Id).Distinct().Count())
            .ThenByDescending(f=>Path.GetFileName(f.Path).EndsWith(" [PC Ready]",StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f=>Names.Equals(Path.GetFileName(f.Path),name)).ThenBy(f=>f.Path,Names).ToList();
        if (matching.Count>0) return matching[0];
        for (int n=0; n<1000; n++)
        {
            var leaf = n switch { 0=>name, 1=>$"{name} [{id:X16}]", _=>$"{name} [{id:X16}] ({n})" };
            var path = Path.Combine(games,leaf);
            if (!Path.Exists(path) && !folders.Any(f=>Names.Equals(f.Path,path)))
            {
                var folder = new Folder(Safe(path),id,[]);
                folders.Add(folder);
                return folder;
            }
            var empty = folders.Find(f=>f.Family==null && Names.Equals(path,f.Path));
            if (empty!=null)
            {
                var folder = empty with {Family = id};
                folders.Remove(empty);
                folders.Add(folder);
                return folder;
            }
        }
        throw new IOException("Could not choose an available game folder name.");
    }

    string Destination(Folder folder,GameFolderPackage package, string extension,string suffix)
    {
        int limit = MaxPathBytes - Encoding.UTF8.GetByteCount("/"+Path.GetRelativePath(root,folder.Path).Replace('\\','/')+"/"+suffix+extension);
        if (limit < 1) throw new IOException("The game folder path is too long for Switch.");
        var title = Clean(Path.GetFileNameWithoutExtension(package.SourcePath),limit);
        if (title.Length == 0) title = Clean("Game",limit);
        var path = Safe(Path.Combine(folder.Path,title+suffix+extension));
        if (!Fits(path)) throw new IOException("The game package path is too long for Switch.");
        return path;
    }

    // Exact comparison distinguishes different packages that share a filename
    // and size. Short-circuit mismatches and honour cancellation on large games.
    bool SameBytes(FileStream input,string path)
    {
        using var other = File.OpenRead(Safe(path));
        if (input.Length != other.Length) return false;
        var a = new byte[BufferSize]; var b = new byte[BufferSize];
        input.Position = 0;
        for (long left=input.Length; left>0;)
        {
            Check();
            int count = (int)Math.Min(left,BufferSize);
            input.ReadExactly(a,0,count);
            other.ReadExactly(b,0,count);
            if (!a.AsSpan(0,count).SequenceEqual(b.AsSpan(0,count))) return false;
            left -= count;
        }
        return true;
    }

    IEnumerable<Folder> ExistingFolders(string? only)
    {
        string games=Safe(Path.Combine(root,"Games"));
        if(!Directory.Exists(games))yield break;
        foreach(string path in Directory.EnumerateDirectories(games)) {
            Check();
            if(only!=null && path!=only)continue;
            if(ReservedFolder(Path.GetFileName(path)) || !Fits(path))continue;
            Folder folder;
            try {folder=ReadFolder(Safe(path));}
            catch(Exception error) when(PackageInstallQueue.CanReport(error)){Check();continue;}
            if(folder.Family.HasValue)yield return folder;
        }
    }

    public List<Family> ReadLibrary()=>ReadLibrary(null);
    internal List<Family> ReadLibrary(string? only)
    {
        var games=new List<Family>();
        foreach(var folder in ExistingFolders(only)) {
            var packages=folder.Files.Select(f=>known[f]).ToList();
            var parts=packages.SelectMany(p=>p.Games.Select(g=>(Package:p,Game:g)))
                .GroupBy(x=>(x.Game.Kind,x.Game.Id,x.Game.Version))
                .Select(g=>g.First()).ToList();
            var art=packages.OrderByDescending(p=>p.Games.Any(g=>g.Kind=="Update"))
                .ThenByDescending(p=>p.Games.Max(g=>g.Version)).ToList();
            var members=parts.Select(x=>new Member("",new Manifest(x.Game,x.Game.FamilyId,x.Game.Kind switch
                {"Base game"=>0x80,"Update"=>0x81,"DLC"=>0x82,_=>0x84},[])){
                    DisplayVersion=x.Package.Control?.DisplayVersion,Bytes=new FileInfo(x.Package.SourcePath).Length
                }).ToList();
            games.Add(new Family(folder.Family!.Value,art.Select(p=>p.Title).FirstOrDefault(t=>!string.IsNullOrEmpty(t))
                ??Path.GetFileName(folder.Path),members,folder.Files.Sum(f=>new FileInfo(f).Length),true) {
                    DirectFolder=folder.Path,Icon=art.Select(p=>p.Control?.Icon).FirstOrDefault(i=>i!=null),
                    DirectSnapshot=folder.Files.ToDictionary(Path.GetFullPath,f=>{
                        var info=new FileInfo(f);return (info.Length,info.LastWriteTimeUtc.Ticks);
                    },StringComparer.Ordinal),
                    DirectPackages=folder.Files.Select(Path.GetFullPath).ToHashSet(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal)
                });
        }
        return games;
    }

    // Re-read the selected directory before writing a request; an older library
    // display or a replaced USB drive must not publish a different family.
    internal void ImportExisting(Family selected)
    {
        var folder=ReadFolder(Safe(selected.DirectFolder!));
        if(folder.Family!=selected.Id)throw new IOException("This game folder changed. Refresh the library.");
        if(!folder.Files.Any(Playable))throw new IOException("Use Copy to USB to prepare these compressed packages first.");
        PublishImport(folder,selected.Id,Superseded(folder));
    }
    static bool Playable(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".nsp" or ".xci";

    HashSet<string> Superseded(Folder folder)
    {
        var playable=folder.Files.Where(Playable).ToList();
        var latest=playable.SelectMany(path=>known[path].Games).Where(g=>g.Kind=="Update")
            .GroupBy(g=>g.Id).ToDictionary(group=>group.Key,group=>group.Max(g=>g.Version));
        return playable.Where(path=>known[path].Games.Count>0 && known[path].Games.All(g=>
            g.Kind=="Update" && latest[g.Id]>g.Version)).ToHashSet(Names);
    }

    void PublishImport(Folder folder, ulong family, IReadOnlySet<string>? excluded=null)
    {
        var files = folder.Files.Where(f => Playable(f) && excluded?.Contains(f)!=true)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) return;
        string UsbPath(string file) => "/" + Path.GetRelativePath(root, Safe(file)).Replace('\\', '/');
        string folderPath = UsbPath(folder.Path);
        var body = new StringBuilder().Append("NXDP1\n").Append(family.ToString("X16")).Append('\n')
            .Append(Guid.NewGuid().ToString("N")).Append('\n').Append(folderPath).Append('\n');
        foreach (var file in files)
        {
            string path = UsbPath(file);
            if (path.Any(char.IsControl) || path.Length == 0 || !Fits(file))
                throw new InvalidDataException("This USB package path cannot be imported by Switch Manager.");
            body.Append(new FileInfo(file).Length.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append('\t').Append(path).Append('\n');
        }
        string target = Installer.LocalPath(root, $"nexus/pc-import/v1/direct-play/{family:X16}.link");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string stage = Safe(target + ".partial");
        Check();
        using (var output = new FileStream(stage, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            output.Write(Encoding.UTF8.GetBytes(body.ToString()));
            output.Flush(true);
        }
        Check();
        File.Move(stage, target, true);
    }

    bool CopyOne(Folder folder,Plan plan,DriveInfo drive,Action<long> progress,Action<long> checking,
                 Action<long,long,bool> indexing,GameFolderCopyResult result)
    {
        var package=plan.Package;
        string source = Path.GetFullPath(package.SourcePath);
        using var input = new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,BufferSize,FileOptions.SequentialScan);
        if (input.Length!=plan.InputBytes || File.GetLastWriteTimeUtc(source)!=plan.LastWriteUtc)
            throw new IOException("This package changed after selection. Add it again.");
        // The source may have changed since the queue preview. Recheck while
        // holding the read handle that excludes modifications until publication.
        var current = inspect(source);
        if (current.FamilyId!=package.FamilyId || !current.Games.SequenceEqual(package.Games))
            throw new IOException("This package changed after selection. Add it again.");
        long length=plan.Preparation?.Length ?? input.Length;
        var extension=plan.Preparation?.OutputExtension ?? Path.GetExtension(source).ToLowerInvariant();
        // The Switch recognises a converted NSP beside its compressed original
        // by the original's exact stem, including in Base, Updates and DLC.
        string? sibling=null;
        if (plan.Preparation!=null)
        {
            var originals=folder.Files.Where(path=>(Path.GetExtension(path).ToLowerInvariant() is ".nsz" or ".xcz") &&
                Overlap(known[path],package)).ToList();
            var original=originals.Find(path=>Names.Equals(path,source)) ?? originals.Find(path=>SameBytes(input,path));
            if (original!=null) sibling=Safe(Path.ChangeExtension(original,extension));
            else if (originals.Count>0)
                throw new IOException("This USB folder already contains a different compressed copy of the same game part. Select the copy in the USB folder to convert it.");
        }
        string destination = sibling ?? Destination(folder,package,extension,"");
        bool Matches(string path)
        {
            if (plan.Preparation==null) return SameBytes(input,path);
            using var existing=File.OpenRead(Safe(path));
            Check();
            return plan.Preparation.Matches(input,existing,token);
        }
        bool reuse=plan.Preparation==null && folder.Files.Any(f=>Names.Equals(f,source));
        if(plan.Preparation?.OutputExtension==".xci")
            reuse=folder.Files.Any(f=>Path.GetExtension(f).Equals(".nsp",StringComparison.OrdinalIgnoreCase)
                &&Overlap(known[f],package)&&Matches(f)); // Recognise verified conversions made by older Managers.
        foreach (string other in folder.Files)
        {
            if (reuse || sibling!=null) break;
            if (Names.Equals(other,destination) || !Names.Equals(Path.GetExtension(other),extension)) continue;
            if (plan.Preparation!=null && !Overlap(known[other],package)) continue;
            reuse = Matches(other);
        }
        if (!reuse && File.Exists(destination))
        {
            reuse=Matches(destination);
            if (!reuse)
            {
                if (sibling!=null)
                    throw new IOException("A package with different contents already uses the required name. Review both files before converting: "+destination);
                var present=inspect(destination);
                if (Overlap(present,package))
                    throw new IOException("Different data for the same game part and version already uses that filename in "+folder.Path);
                var game = package.Games.OrderBy(g=>g.Id).First();
                destination = Destination(folder,package,extension,$" [{game.Id:X16} v{game.Version}]");
                if (File.Exists(destination))
                {
                    reuse=Matches(destination);
                    if (!reuse) throw new IOException("A different package already uses this title, version and filename. Review the files in "+folder.Path);
                }
            }
        }
        if (singleCompressedCopy && folder.Files.Count > 0 && !(reuse && folder.Files.Count == 1))
            throw new IOException("The game folder already contains other packages. Choose a fresh destination for the compressed copy.");
        void CheckFreeSpace()
        {
            if (drive.AvailableFreeSpace < length) throw new IOException($"The USB drive needs {length/1073741824d:0.##} GiB free for this package.");
        }
        if (!reuse)
        {
            if (folder.Files.Count >= 3 * MaxPackages || (folder.LinkPaths.Count >= MaxPackages && !folder.LinkPaths.Contains(LinkPath(destination))))
                throw new IOException($"Direct Play supports up to {MaxPackages:N0} packages per game, including the base, update and DLC.");
            if (folder.EntryCount>=8192) throw new IOException("Adding another file would exceed the Switch game folder entry limit.");
            if (VolumeSpace.IsFat32(drive) && length > uint.MaxValue)
                throw new IOException("This package exceeds the FAT32 file size limit. Use an exFAT drive for this game.");
            CheckFreeSpace();
        }
        input.Position=0;
        Check();
        using var indexes=index?.Invoke(source,input,token,(bytes,total)=>indexing(bytes,total,reuse));
        void CountIndexes()
        {
            if (indexes==null) return;
            result.IndexesBuilt+=indexes.BuiltCount;
            result.IndexesReused+=indexes.ReusedCount;
        }
        if (reuse)
        {
            Check();
            indexes?.Publish();
            CountIndexes();
            return false;
        }
        if (indexes!=null) CheckFreeSpace();
        Directory.CreateDirectory(Safe(folder.Path));
        // File.Move cannot expose partial data to the Switch scanner. Never
        // overwrite a package or follow a replacement drive during cleanup.
        string temp = StagePath();
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        bool created = false;
        try
        {
            using (var output = new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,BufferSize,FileOptions.SequentialScan))
            {
                created = true;
                input.Position = 0;
                if(plan.Preparation!=null)
                {
                    plan.Preparation.Write(input,output,token,completed=>{Check();progress(completed);});
                    if (output.Length!=length) throw new InvalidDataException("Prepared package size does not match the plan.");
                    Check();
                    output.Flush(true);
                    checking(0);
                    plan.Preparation.VerifyWritten(output,token,bytes=>{Check();checking(bytes);});
                }
                else
                {
                    using var copiedHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[BufferSize];
                    while (input.Position < input.Length)
                    {
                        Check();
                        int count = input.Read(buffer);
                        if (count == 0) throw new EndOfStreamException();
                        copiedHash.AppendData(buffer,0,count);
                        output.Write(buffer,0,count);
                        progress(input.Position);
                    }
                    Check();
                    output.Flush(true);
                    output.Position=0;
                    using var readback=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    checking(0);
                    while(output.Position<output.Length) {
                        Check();
                        int count=output.Read(buffer);
                        if(count==0)throw new EndOfStreamException();
                        readback.AppendData(buffer,0,count);
                        checking(output.Position);
                    }
                    if(output.Length!=length || !copiedHash.GetHashAndReset().AsSpan().SequenceEqual(readback.GetHashAndReset()))
                        throw new IOException("The USB copy differs from the selected file. Check the drive and retry.");
                }
            }
            Check();
            indexes?.Publish();
            Check();
            File.Move(Safe(temp),Safe(destination),false);
            created = false;
            CountIndexes();
            folder.Files.Add(destination);
            folder.LinkPaths.Add(LinkPath(destination));
            folder.EntryCount++;
            known[destination]=package;
            return true;
        }
        catch(Exception failure)
        {
            if (created)
            {
                try
                {
                    checkVolume?.Invoke();
                    indexes?.RollbackPublished();
                    File.Delete(Safe(temp));
                }
                catch(Exception cleanup) when(cleanup is IOException or UnauthorizedAccessException)
                {
                    // A removed or replaced volume cannot safely be cleaned up.
                    // Preserve the actual cancellation or transfer failure.
                    failure.Data["GameFolderCleanup"] = cleanup.Message;
                }
            }
            throw;
        }
    }

    public GameFolderCopyResult Copy(IReadOnlyList<GameFolderPackage> packages,IProgress<Activity>? progress = null,
                                     GameFolderCopyResult? result = null)
    {
        result ??= new();
        Check();
        root = Path.GetFullPath(root);
        if (packages.Count==0) return result;
        if (index!=null && prepare!=null)
            throw new ArgumentException("Choose either indexing the original or preparing an expanded package.");
        known.Clear();
        var games = Safe(Path.Combine(root,"Games"));
        Directory.CreateDirectory(games);
        // Prevent another PC Manager on this PC from choosing an empty folder
        // for a different family while the first queue is still being copied.
        string sessionPath=Installer.LocalPath(root,"nexus/pc-import/v1/session.lock");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        using var session = new FileStream(sessionPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        string abandoned=StagePath();
        if (File.Exists(abandoned))
        {
            Check();
            File.Delete(abandoned);
        }
        List<Folder> folders=[];
        foreach (var path in Directory.EnumerateDirectories(games))
        {
            Check();
            if (ReservedFolder(Path.GetFileName(path)) || !Fits(path)) continue;
            progress?.Report(new(Path.GetFileName(path),"Finding existing game folders",0,0,0));
            try { folders.Add(ReadFolder(Safe(path))); }
            catch (Exception error) when (PackageInstallQueue.CanReport(error)) { checkVolume?.Invoke(); }
        }
        var drive = VolumeSpace.ForPath(root);
        List<Plan> plans=[];
        foreach(var package in packages)
        {
            Check();
            try
            {
                if (!Supported(package.SourcePath) || package.Games.Count==0 || package.FamilyId==0)
                    throw new InvalidDataException("Link game folder supports complete NSP, NSZ, XCI and XCZ packages for one game.");
                using var input=File.OpenRead(package.SourcePath);
                if (input.Length==0) throw new InvalidDataException("The game package is empty.");
                var changed=File.GetLastWriteTimeUtc(package.SourcePath);
                if ((package.SourceLength.HasValue && package.SourceLength!=input.Length) ||
                    (package.LastWriteUtc.HasValue && package.LastWriteUtc!=changed))
                    throw new IOException("This package changed after selection. Add it again.");
                progress?.Report(new(Path.GetFileName(package.SourcePath),"Reading package layout",0,0,0));
                plans.Add(new(package,input.Length,changed,prepare?.Invoke(package.SourcePath,input,token)));
            }
            catch(Exception error) when(PackageInstallQueue.CanReport(error))
            {
                Check();
                result.Failures.Add(new(package.SourcePath,"Checking package layout",PackageInstallQueue.Reason(error)));
            }
        }
        var groups=plans.GroupBy(p=>p.Package.FamilyId).ToDictionary(g=>g.Key,g=>g.ToList());
        Dictionary<ulong,Folder> destinations=[];
        long total=plans.Sum(p=>p.InputBytes), done=0;
        foreach(var plan in plans)
        {
            Check();
            var package=plan.Package;
            string name = Path.GetFileName(package.SourcePath);
            var clock = Stopwatch.StartNew();
            var lastUpdate = TimeSpan.Zero;
            try
            {
                if (!destinations.TryGetValue(package.FamilyId,out var folder))
                {
                    var group=groups[package.FamilyId];
                    folder=ChooseFolder(games,folders,package.FamilyId,SuggestedName(group.Select(p=>p.Package)));
                    destinations.Add(package.FamilyId,folder);
                }
                progress?.Report(new(name,"Checking game folder",done,total,0));
                double indexWeight=0;
                bool copied = CopyOne(folder,plan,drive,bytes=>{
                    long outputLength=plan.Preparation?.Length ?? plan.InputBytes;
                    if (clock.Elapsed-lastUpdate<TimeSpan.FromMilliseconds(150) && bytes<outputLength) return;
                    lastUpdate=clock.Elapsed;
                    double writeWeight=.9;
                    long weighted=(long)((indexWeight+Math.Clamp(bytes/(double)outputLength,0,1)*(writeWeight-indexWeight))*plan.InputBytes);
                    var stage=plan.Preparation==null ? "Copying to " : $"Converting to {plan.Preparation.OutputExtension[1..].ToUpperInvariant()} in ";
                    progress?.Report(new(name,stage+Path.GetFileName(folder.Path),done+weighted,total,
                        bytes/1048576d/Math.Max(.001,clock.Elapsed.TotalSeconds)));
                },bytes=>{
                    long length=plan.Preparation?.Length ?? plan.InputBytes;
                    if (bytes>0 && bytes<length && clock.Elapsed-lastUpdate<TimeSpan.FromMilliseconds(150)) return;
                    lastUpdate=clock.Elapsed;
                    double verified=Math.Clamp(bytes/(double)length,0,1);
                    progress?.Report(new(name,plan.Preparation==null ? "Checking the USB copy" : "Checking the converted package on USB",done+(long)((.9+.1*verified)*plan.InputBytes),total,0));
                },(bytes,length,inPlace)=>{
                    if(length<=0) return;
                    indexWeight=inPlace?1:.65;
                    if (bytes>0 && bytes<length && clock.Elapsed-lastUpdate<TimeSpan.FromMilliseconds(150)) return;
                    lastUpdate=clock.Elapsed;
                    double indexed=Math.Clamp(bytes/(double)length,0,1);
                    progress?.Report(new(name,"Indexing the original compressed game",done+(long)(indexWeight*indexed*plan.InputBytes),total,0));
                },result);
                var superseded=Superseded(folder);
                // Publish the replacement request first. A retry after interruption
                // can finish removing the obsolete, update-only packages.
                PublishImport(folder,package.FamilyId,superseded);
                if(superseded.Count>0 && package.Games.Any(g=>g.Kind=="Update") && (plan.Preparation!=null || Playable(package.SourcePath))) {
                    var inUse=ReadLinkedPaths();
                    foreach(var path in superseded) {
                        if(!known[path].Games.All(old=>package.Games.Any(fresh=>fresh.Kind=="Update" &&
                            fresh.Id==old.Id && fresh.Version>old.Version)))continue;
                        var relative="/"+Path.GetRelativePath(root,path).Replace('\\','/');
                        if(inUse.Contains(relative)){
                            result.CleanupNotes.Add("Kept a package still linked on Switch: "+relative);
                            continue;
                        }
                        Check();
                        try {
                            var previous=known[path];
                            var checkedFile=inspect(Safe(path));
                            if(previous.FamilyId!=checkedFile.FamilyId || !previous.Games.SequenceEqual(checkedFile.Games))
                                throw new IOException("The package changed during cleanup.");
                            File.Delete(Safe(path));folder.Files.Remove(path);folder.EntryCount--;known.Remove(path);
                            if(!folder.Files.Any(f=>Names.Equals(LinkPath(f),LinkPath(path))))folder.LinkPaths.Remove(LinkPath(path));
                            result.OldUpdatesRemoved++;
                        } catch(Exception e) when(PackageInstallQueue.CanReport(e)){Check();result.CleanupNotes.Add(path+" Â· "+e.Message);}
                    }
                }
                (copied ? result.Copied : result.Reused).Add(package.SourcePath);
                if (!result.Folders.Contains(folder.Path,Names)) result.Folders.Add(folder.Path);
            }
            catch(Exception error) when(PackageInstallQueue.CanReport(error))
            {
                Check();
                result.Failures.Add(new(package.SourcePath,"Adding to game folder",PackageInstallQueue.Reason(error)));
            }
            done+=plan.InputBytes;
            progress?.Report(new(name,"Game folder queue",done,total,0));
        }
        return result;
    }
}
