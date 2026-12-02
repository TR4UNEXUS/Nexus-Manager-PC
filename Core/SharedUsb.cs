using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Nexus.Pc;

public static class SharedUsb
{
    public static bool Title(string value) => value.Length==16 &&
        ulong.TryParse(value,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var n) &&
        n is >=0x0100000000010000UL and <0x0600000000000000UL;
    public static byte[] Index(ConsoleLibrary lib)
    {
        var games=lib.Rows.Where(r=>(r.Kind is "game" or "registeredGame" or "mapped") && !lib.IsNroShortcut(r) && Title(r.Detail))
            .GroupBy(r=>r.Detail,StringComparer.OrdinalIgnoreCase).OrderBy(g=>g.Key,StringComparer.OrdinalIgnoreCase).ToList();
        if(games.Count==0)throw new InvalidDataException("No installed games were found to export.");
        var text=new StringBuilder("NXLIB1\n");
        foreach(var g in games){
            foreach(var r in g){
                var storage=r.Location switch{"SD"=>"0","Internal"=>"1","USB"=>"2",_=>"?"};
                string name=string.Concat(r.Name.Select(c=>char.IsControl(c)?' ':c));
                text.Append($"G\t{g.Key}\t{storage}\t{name}\n");
            }
            if(lib.LinkedFiles.TryGetValue(g.Key,out var paths))
                foreach(var path in paths)text.Append($"P\t{g.Key}\t{path}\n");
        }
        foreach(var r in lib.Rows.Where(r=>r.Kind=="ticket"))text.Append($"T\t{r.Detail}\n");
        var bytes=Encoding.UTF8.GetBytes(text.ToString());
        if(bytes.Length>2*1024*1024)throw new InvalidDataException("The library exceeds the index size limit.");
        return bytes;
    }
    public sealed record ModFile(string Local,string Relative,long Size,string Hash);
    public sealed record Mod(string TitleId,string Bundle,List<ModFile> Files);
    public static List<Mod> ReadMods(string folder,CancellationToken token,Func<FileSystemInfo,bool>? include=null)
    {
        var root=new DirectoryInfo(folder);
        static void Check(FileSystemInfo entry){
            if((entry.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Choose a mod folder without links: "+entry.Name);
        }
        Check(root);
        foreach(var name in new[]{"atmosphere","contents"}){
            var child=new DirectoryInfo(Path.Combine(root.FullName,name));
            if(child.Exists){Check(child);root=child;}
        }
        var titles=Title(root.Name)?new[]{root}:root.GetDirectories().Where(d=>Title(d.Name)).ToArray();
        var result=new List<Mod>();
        foreach(var dir in titles){
            Check(dir);List<ModFile> files=[];var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int rootBytes=Encoding.UTF8.GetByteCount("/NexusMods/"+new string('0',32)+"/atmosphere/contents/"+dir.Name+"/");
            void Visit(DirectoryInfo d,string prefix,int depth){
                Check(d);
                if(depth>24)throw new InvalidDataException("Mod folders are nested too deeply.");
                foreach(var e in d.EnumerateFileSystemInfos()){
                    token.ThrowIfCancellationRequested();if(include!=null&&!include(e))continue;Check(e);
                    if(e is FileInfo && (e.Name==".DS_Store" || e.Name.StartsWith("._",StringComparison.Ordinal) ||
                       e.Name.Equals("Thumbs.db",StringComparison.OrdinalIgnoreCase) || e.Name.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase)))continue;
                    if(e.Name.StartsWith('.')||e.Name.EndsWith('.')||e.Name.EndsWith(' ')||e.Name.Any(c=>char.IsControl(c)||"\\/:*?\"<>|".Contains(c)))
                        throw new InvalidDataException("Unsupported mod filename: "+e.Name);
                    var rel=prefix+"/"+e.Name;
                    if(!names.Add(rel)||rootBytes+Encoding.UTF8.GetByteCount(rel)>255)throw new InvalidDataException("Duplicate or oversized mod path: "+rel);
                    if(e is DirectoryInfo sub){Visit(sub,rel,depth+1);continue;}
                    using var f=File.OpenRead(e.FullName);
                    var hash=Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
                    files.Add(new(e.FullName,rel,f.Length,hash));
                }
            }
            foreach(var area in new[]{"romfs","exefs"}){
                var child=new DirectoryInfo(Path.Combine(dir.FullName,area));if(child.Exists)Visit(child,area,0);
            }
            if(files.Count==0)continue;
            result.Add(Bundle(dir.Name,files));
        }
        return result.Count==0?throw new InvalidDataException("Choose atmosphere, contents, or a game title-ID folder containing romfs or exefs."):result;
    }
    // Mirrors the two on-SD RomFS index layouts. Only paths and sizes go in the index.
    public static void CheckModIndex(Mod mod,bool largeIndexAvailable){
        const int header=640, metadataHeader=104, rootEntry=24, budget=1024*1024;
        static int Align4(int bytes)=>(bytes+3)&~3;
        long metadata=metadataHeader+rootEntry, records=0;
        int count=0;
        var directories=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in mod.Files){
            if(!file.Relative.StartsWith("romfs/",StringComparison.Ordinal))continue;
            string path=file.Relative[6..];
            int slash=path.LastIndexOf('/');
            metadata+=32+Align4(Encoding.UTF8.GetByteCount(path[(slash+1)..]));
            records+=4+Align4(25+Encoding.UTF8.GetByteCount(path));
            ++count;
            while(slash>=0){
                string parent=path[..slash];
                if(!directories.Add(parent))break;
                path=parent;
                slash=path.LastIndexOf('/');
                metadata+=24+Align4(Encoding.UTF8.GetByteCount(path[(slash+1)..]));
            }
        }
        bool needsCompact=count>1536 || directories.Count+1>2048 || header+544L*count+metadata>budget;
        if(!needsCompact)return;
        if(header+records+metadata>budget)
            throw new InvalidDataException("The list of file and folder names for this USB mod is too large for the firmware index (1 MiB).");
        if(!largeIndexAvailable)
            throw new InvalidDataException("Update Switch Manager and Nexus USB firmware for large USB mods, then reconnect and send the folder again.");
    }
    static Mod Bundle(string id,List<ModFile> files){
        files.Sort((a,b)=>StringComparer.Ordinal.Compare(a.Relative,b.Relative));
        var signature=string.Concat(files.Select(f=>f.Hash+"\t"+f.Relative+"\n"));
        var bundle=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature)))[..32].ToLowerInvariant();
        return new(id.ToLowerInvariant(),bundle,files);
    }
    public static List<Mod> DroppedMods(IEnumerable<string> inputs,CancellationToken token){
        List<Mod> selected=[];
        foreach(var input in inputs){
            string full=Path.GetFullPath(input);
            var dir=new DirectoryInfo(Directory.Exists(full)?full:Path.GetDirectoryName(full)!);
            bool added=false;
            for(var area=dir;area!=null;area=area.Parent){
                if(!(area.Name.Equals("romfs",StringComparison.OrdinalIgnoreCase)||area.Name.Equals("exefs",StringComparison.OrdinalIgnoreCase))||
                  area.Parent==null||!Title(area.Parent.Name))continue;
                bool Include(FileSystemInfo e){
                    var r=Path.GetRelativePath(full,e.FullName);
                    var ancestor=Path.GetRelativePath(e.FullName,full);
                    static bool Inside(string p)=>p!=".."&&!p.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)&&!Path.IsPathRooted(p);
                    return Inside(r)||Inside(ancestor);
                }
                selected.AddRange(ReadMods(area.Parent.FullName,token,Include));added=true;break;
            }
            if(added)continue;
            if(!Directory.Exists(full))throw new InvalidDataException("Drop a mod folder or files inside a game title-ID’s romfs or exefs folder.");
            selected.AddRange(ReadMods(full,token));
        }
        var output=new List<Mod>();
        foreach(var title in selected.GroupBy(x=>x.TitleId)){
            var files=new Dictionary<string,ModFile>(StringComparer.OrdinalIgnoreCase);
            foreach(var f in title.SelectMany(x=>x.Files)){
                if(files.TryGetValue(f.Relative,out var old)&&old.Hash!=f.Hash)throw new InvalidDataException("Two selected mods provide different versions of "+f.Relative);
                files.TryAdd(f.Relative,f);
            }
            output.Add(Bundle(title.Key,files.Values.ToList()));
        }
        return output;
    }

}

