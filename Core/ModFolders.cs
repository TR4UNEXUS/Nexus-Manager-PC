using System.Globalization;

namespace Nexus.Pc;

public sealed record ModEntry(string Storage,string Kind,long? Size,string TitleId,string Path,string Review)
{
    public bool CanRemove=>Review.Length==64;
    public string Address=>Storage+":"+Path;
    public string Confirmation=>"Delete "+Kind+" from "+Storage+"?\n\n"+Address+"\n"+
        (Size??0).ToString("N0",CultureInfo.CurrentCulture)+" bytes"+
        (Kind=="USB mod link"?"\nOnly this SD link will be removed. The mod files on USB stay on the drive.":"");
}

public sealed class ModFolders
{
    public const string Root="/atmosphere/contents/";
    public List<ModEntry> Entries {get;}=[];
    readonly Dictionary<string,string> states=new();
    public string Summary=>string.Join("   ·   ",new[]{"SD","USB"}.Select(s=>s+" "+(states[s] switch {
        "ok"=>"checked","offline"=>"disconnected","missing"=>"folder missing",var code=>"scan failed (0x"+code+")"
    })));
    public static ModFolders Parse(string data){
        const string invalid="The Switch returned an incomplete mod folder listing. Refresh Mods.";
        using var input=new StringReader(data);
        if(data.Length>ConsoleLibrary.Limit||input.ReadLine()!="NXMOD1")throw new InvalidDataException(invalid);
        var result=new ModFolders();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while(input.ReadLine() is {} line){
            var fields=line.Split('\t');
            if(fields is ["S","SD" or "USB",var state] &&
               (state is "ok" or "missing" or "offline" || (state.Length==8&&state.All(char.IsAsciiHexDigit))) &&
               result.states.TryAdd(fields[1],state))continue;
            if(fields is not ["E","SD" or "USB",var kind,var size,var title,var review,var path] ||
               !path.StartsWith(Root,StringComparison.Ordinal)||path.Any(char.IsControl)||path.Contains('\\')||
               !seen.Add(fields[1]+":"+path)||result.Entries.Count>=16384)throw new InvalidDataException(invalid);
            var parts=path[Root.Length..].Split('/');
            if(parts.Length>2||parts.Any(s=>s is "" or "." or ".." || s.EndsWith(' ')||s.EndsWith('.')))throw new InvalidDataException(invalid);
            if(title!="" && (!SharedUsb.Title(title)||!parts[0].Equals(title,StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException(invalid);
            long? bytes=null;
            if(size!="-"){
                if(!long.TryParse(size,NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n<0)throw new InvalidDataException(invalid);bytes=n;
            }
            if(review!="-" && (bytes==null||parts.Length!=2||title==""||review.Length!=64||!review.All(char.IsAsciiHexDigit)))throw new InvalidDataException(invalid);
            result.Entries.Add(new(fields[1],kind,bytes,title,path,review=="-"?"":review));
        }
        if(result.states.Count!=2||result.Entries.Any(r=>result.states[r.Storage]!="ok"))throw new InvalidDataException(invalid);
        return result;
    }
}

