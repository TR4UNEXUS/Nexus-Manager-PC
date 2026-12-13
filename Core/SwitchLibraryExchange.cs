using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexus.Pc;

public sealed record ConsoleLibraryRow(string Kind,string Key,string Name,string Location,string Detail,long Bytes=0)
{
    public bool NroFolder {get;init;}
    public string ArtworkKey => Kind switch{
        "game" or "registeredGame"=>"g:"+Detail,
        "nro"=>"n:"+(Location=="USB"?"2":"0")+":"+Detail,
        _=>""
    };
    public bool CanRequest => (Kind=="game"&&!Key.EndsWith(":05004e584d470000",StringComparison.Ordinal)) || (Kind=="nro"&&Key.Length>0) || (Kind=="ticket"&&Location=="unused");
}
public sealed record ConsoleLibrary(string Session,List<ConsoleLibraryRow> Rows,List<string> Notices)
{
    public string InstallVolume {get;private set;}="2 - Install to USB";
    public Dictionary<string,string> NroShortcuts {get;}=new(StringComparer.Ordinal);
    public bool IsNroShortcut(ConsoleLibraryRow r)=>(r.Kind is "game" or "registeredGame")&&NroShortcuts.ContainsKey(r.Detail);
    public bool PairedCleanup {get;private set;}
    public bool BrowserDeletion {get;private set;}
    public static readonly string[] GameLocations=["All storage","SD card","USB drive","Internal storage","Location unknown"];
    public static readonly string[] GameSorts=["Name (A–Z)","Size (largest first)","Size (smallest first)","Location"];
    public static bool MatchesDrive(string location,int selection)=>selection switch{1=>location=="SD",2=>location=="USB",_=>true};
    public IEnumerable<ConsoleLibraryRow> InstalledGames(int location=0,int sort=0){
        static int Storage(ConsoleLibraryRow row)=>row.Location switch{"SD"=>1,"USB"=>2,"Internal"=>3,_=>4};
        var games=Rows.Where(row=>(row.Kind is "game" or "registeredGame" or "mapped")&&!IsNroShortcut(row)
            &&(location==0||Storage(row)==location));
        var names=StringComparer.CurrentCultureIgnoreCase;
        var ordered=sort switch{
            1=>games.OrderBy(row=>row.Bytes<=0).ThenByDescending(row=>row.Bytes).ThenBy(row=>row.Name,names),
            2=>games.OrderBy(row=>row.Bytes<=0).ThenBy(row=>row.Bytes).ThenBy(row=>row.Name,names),
            3=>games.OrderBy(Storage).ThenBy(row=>row.Name,names),
            _=>games.OrderBy(row=>row.Name,names)
        };
        return ordered.ThenBy(Storage).ThenBy(row=>row.Detail,StringComparer.Ordinal);
    }
    public bool PairedBrowsers {get;private set;}
    public bool ModFoldersAvailable {get;private set;}
    public bool LargeUsbMods {get;private set;}
    public bool SharedUsbAvailable {get;private set;}
    public HashSet<string> RegisteredMods {get;}=new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string,SortedSet<string>> LinkedFiles {get;}=new(StringComparer.OrdinalIgnoreCase);
    public bool WifiStorageDestinations {get;private set;}
    public const string SdCard = "SD card", SystemMemory = "System memory (NAND)", UsbDrive = "USB drive";
    public string InstallTarget(string choice) => choice switch {
        UsbDrive => InstallVolume,
        SdCard or SystemMemory when WifiStorageDestinations => choice,
        _ => throw new InvalidOperationException("Reconnect using Switch Manager 0.2.64 or later to use this storage.")
    };
    public bool DirectUploads {get;private set;}
    public bool HasArtworkIndex {get;private set;}
    public bool HasSaveFiles {get;private set;}
    public bool HasGameSaves {get;private set;}
    public int ArtworkPages {get;private set;}
    public Dictionary<string,byte[]> Artwork {get;}=new(StringComparer.Ordinal);
    public void ReadArtworkPage(string text,HashSet<string> libraryKeys){
        if(text.Length>512*1024)throw new InvalidDataException("Artwork page too large.");
        using var input=new StringReader(text);
        if(input.ReadLine()!="NXICONS1\t"+Session)throw new InvalidDataException("The artwork belongs to a different library scan.");
        while(input.ReadLine() is {} line){
            int tab=line.IndexOf('\t');if(tab<=0)continue;
            string key=line[..tab];if(!libraryKeys.Contains(key)||Artwork.ContainsKey(key))continue;
            var image=line.AsSpan(tab+1);
            if(image.Length is < 8 or > 32768 || image.Length%2!=0)continue;
            try{Artwork.Add(key,Convert.FromHexString(image));}catch(FormatException){}
        }
    }
    public const int Limit=8*1024*1024;
    static bool Hex(string s,int length)=>s.Length==length&&s.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    public static ConsoleLibrary Parse(string text){
        if(text.Length>Limit)throw new InvalidDataException("The library is too large.");
        using var src=new StringReader(text);
        var header=src.ReadLine()?.Split('\t');
        if(header is not ["NXREMOTE1",var token]||!Hex(token,32))throw new InvalidDataException("Open PC transfer in Switch Manager 0.2.57 or later.");
        var result=new ConsoleLibrary(token,[],[]);
        var keys=new HashSet<string>(StringComparer.Ordinal);
        var portRows=new List<int>();
        string? choices=null;
        while(src.ReadLine() is {} line){
            var f=line.Split('\t');
            if(f is ["volume","install-usb",var volume]&&volume.StartsWith("2 - ",StringComparison.Ordinal)&&volume.Length<=128&&!volume.Any(c=>c<32||c is '/' or '\\' or ':')){result.InstallVolume=volume;continue;}
            if(f is ["notice",var reason]){
                const string mod="USB mod registered ", source="Direct Play source ";
                if(reason=="Artwork page checksums available"){result.HasArtworkIndex=true;continue;}
                if(reason=="Save file listings available"){result.HasSaveFiles=true;continue;}
                if(reason=="Paired game saves available"){result.HasGameSaves=true;continue;}
                if(reason=="Paired cleanup available"){result.PairedCleanup=true;continue;}
                if(reason=="Browser deletion available"){result.BrowserDeletion=true;continue;}
                if(reason=="Paired SD and USB browsers available"){result.PairedBrowsers=true;continue;}
                if(reason=="Mods contents listing available"){result.ModFoldersAvailable=true;continue;}
                if(reason=="Large USB mod indexes available"){result.LargeUsbMods=true;continue;}
                if(reason=="Shared USB libraries and game mods available"){result.SharedUsbAvailable=true;continue;}
                if(reason.StartsWith(mod,StringComparison.Ordinal)&&SharedUsb.Title(reason[mod.Length..])){
                    result.RegisteredMods.Add(reason[mod.Length..]);continue;
                }
                // Switch Manager reports missing links with the same prefix as an actual path.
                const string incompleteSource="Direct Play source list incomplete for ";
                if(reason.StartsWith(incompleteSource,StringComparison.Ordinal)&&Hex(reason[incompleteSource.Length..],16)){
                    result.Notices.Add(reason);continue;
                }
                if(reason.StartsWith(source,StringComparison.Ordinal)){
                    var fields=reason[source.Length..].Split(' ',2);
                    if(fields.Length!=2 || !SharedUsb.Title(fields[0]) || !fields[1].StartsWith("/Games/",StringComparison.Ordinal) ||
                       fields[1].Any(char.IsControl))throw new InvalidDataException("Invalid Direct Play source record.");
                    if(!result.LinkedFiles.TryGetValue(fields[0],out var paths))result.LinkedFiles.Add(fields[0],paths=new(StringComparer.Ordinal));
                    paths.Add(fields[1]);continue;
                }
                if(reason=="Wi-Fi installs to SD card and system memory available"){result.WifiStorageDestinations=true;continue;}
                if(reason=="Direct Play uploads available"){result.DirectUploads=true;continue;}
                const string permissions="NRO removal options: ";
                if(reason.StartsWith(permissions,StringComparison.Ordinal)){
                    if(choices!=null)throw new InvalidDataException("Duplicate NRO removal options.");
                    choices=reason[permissions.Length..];continue;
                }
                const string artPrefix="Game and NRO artwork pages: ";
                if(reason.StartsWith(artPrefix,StringComparison.Ordinal)&&
                   int.TryParse(reason.AsSpan(artPrefix.Length),out int pages)&&pages is >=0 and <=1000){
                    result.ArtworkPages=pages;continue;
                }
                // Older clients can display this same record as a plain notice.
                const string homePrefix="Registered on HOME: ";
                var entry=reason.StartsWith(homePrefix,StringComparison.Ordinal)?reason[homePrefix.Length..]:"";
                if(entry.Length>17 && entry[16]==' ' && Hex(entry[..16],16)){
                    if(keys.Add("home:"+entry[..16]))
                        result.Rows.Add(new("registeredGame","",entry[17..],"HOME",entry[..16]));
                }else result.Notices.Add(reason);
                continue;
            }
            if(f.Length!=5||f[2].Length==0)throw new InvalidDataException("Invalid library entry.");
            var storage=f[3] switch{"0"=>"SD","1"=>"Internal","2"=>"USB",_=>""};
            if(f[0]=="port"&&storage.Length>0){
                // Older Switch Managers use the same wire tag for NRO files and folder-based ports.
                string kind=f[4].EndsWith(".nro",StringComparison.OrdinalIgnoreCase)?"nro":"port";
                portRows.Add(result.Rows.Count);
                var row=new ConsoleLibraryRow(kind,"",f[2],storage,f[4]);result.Rows.Add(row);
                if(kind=="nro"&&Hex(f[1],16))result.NroShortcuts.TryAdd(f[1],row.ArtworkKey);
                continue;
            }
            var key=f[1].Split(':');
            if(!keys.Add(f[1]))throw new InvalidDataException("Duplicate library entry.");
            if(f[0]=="game"&&key.Length==3&&key[0]=="game"&&key[1]==f[3]&&Hex(key[2],16)&&storage.Length>0&&long.TryParse(f[4],out var size)&&size>=0){
                result.Rows.Add(new("game",f[1],f[2],storage,key[2],size));continue;
            }
            if(f[0]=="ticket"&&key.Length==2&&key[0]=="ticket"&&Hex(key[1],32)&&f[3] is "unused" or "used" or "uncertain"){
                var status=f[3]=="uncertain"&&f[4]=="registered"?"registered":f[3];
                result.Rows.Add(new("ticket",f[1],f[2],status,key[1]));continue;
            }
            throw new InvalidDataException("Unrecognized library entry.");
        }
        if(choices!=null && choices.Length==portRows.Count && choices.All(c=>c is '0' or '1' or '2')){
            for(int i=0;i<portRows.Count;i++){
                var slot=portRows[i];var row=result.Rows[slot];
                if(choices[i]=='0'||row.Kind!="nro"||row.Location is not ("SD" or "USB"))continue;
                if(!row.Detail.StartsWith("/switch/",StringComparison.OrdinalIgnoreCase)||
                   row.Detail.Split('/').Skip(1).Any(part=>part.Length==0||part is "." or ".."||part.EndsWith('.')||part.EndsWith(' ')||part.Any(c=>char.IsControl(c)||"\\:*?\"<>|".Contains(c))))continue;
                var parent=row.Detail[..row.Detail.LastIndexOf('/')];
                result.Rows[slot]=row with {Key=FormattableString.Invariant($"nro:{i}:file"),
                    NroFolder=choices[i]=='2' && parent.StartsWith("/switch/",StringComparison.OrdinalIgnoreCase)
                              && !parent.Equals("/switch/PC Ports",StringComparison.OrdinalIgnoreCase)};
            }
        }
        return result;
    }
    public byte[] Request(ConsoleLibraryRow row,bool folder=false){
        if(!row.CanRequest||!Rows.Contains(row))throw new InvalidOperationException("This item cannot be removed.");
        if(folder && (row.Kind!="nro"||!row.NroFolder))throw new InvalidOperationException("Choose a dedicated app folder.");
        var key=folder?row.Key[..^4]+"folder":row.Key;
        return Encoding.ASCII.GetBytes(Session+"\t"+key+"\n");
    }
    public static List<ConsoleLibraryRow> MountedMap(string root){
        (ulong Serial,byte[] Data) best=(0,[]);
        foreach(char slot in "ab"){
            string path=Path.Combine(root,"nexus",$"library-{slot}.map");
            if(!File.Exists(path))continue;
            using var stream=File.OpenRead(path);var header=new byte[56];
            if(stream.Length<header.Length)continue;stream.ReadExactly(header);
            ulong serial=BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(8)),size=BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(16));
            if(!header.AsSpan(0,8).SequenceEqual("NXMAP001"u8)||serial<=best.Serial||size==0||size>Limit||(long)size>stream.Length-header.Length)continue;
            var data=new byte[(int)size];stream.ReadExactly(data);
            if(SHA256.HashData(data).AsSpan().SequenceEqual(header.AsSpan(24))) best=(serial,data);
        }
        if(best.Serial==0)throw new InvalidDataException("No complete Switch library map was found on this drive. Open Switch Manager once with the drive attached.");
        var lines=SwitchLibraryText.DecodeMap(best.Data).Split('\n',StringSplitOptions.RemoveEmptyEntries);
        if(lines.Length==0||lines[0]!="NXUSB1")throw new InvalidDataException("Unsupported USB library map.");
        var rows=new List<ConsoleLibraryRow>();
        foreach(var line in lines.Skip(1)){
            var f=line.Split('\t');
            if(f.Length!=7||f[0]!="title"||!Hex(f[1],16)||!Hex(f[2],16)||!long.TryParse(f[5],out var bytes)||bytes<0)throw new InvalidDataException("Invalid title in USB map.");
            rows.Add(new("mapped","",f[6],"USB",$"{f[2]} · v{f[4]}",bytes));
        }
        return rows;
    }
}
