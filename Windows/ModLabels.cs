using Hats.Core;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed record ModLabel(string Name,string Kind,string Description,string TitleId,string Evidence)
{
    internal static ModLabel Identify(ModEntry entry,IReadOnlyDictionary<string,string> installed)
    {
        var folder=entry.Path[ModFolders.Root.Length..].Split('/')[0];
        var id=folder.Length==16&&folder.All(char.IsAsciiHexDigit)?folder.ToUpperInvariant():"";
        var key=id.ToLowerInvariant();
        bool root=entry.Path.Length==ModFolders.Root.Length+folder.Length;
        const string prefix="Sysmodule: ";
        var declared=entry.Kind.StartsWith(prefix,StringComparison.Ordinal)?entry.Kind[prefix.Length..].Trim():"";
        if(declared.Length>96 || declared.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))declared="";
        // The distributed SysFanControl toolbox file misspells the module's name.
        if(key=="00ff0000b378d640" && declared.Equals("SysFanContol",StringComparison.OrdinalIgnoreCase))
            declared="SysFanControl";
        var modules=Catalog.Current;
        var known=modules.Modules.GetValueOrDefault(key);
        if(root && id.Length!=0 && entry.Kind!="File" && (declared!=""||known!=null||entry.Kind=="Sysmodule")){
            bool shared=key=="4200000000000000";
            var name=declared!=""?declared:shared?"Shared sysmodule ID":known??"Unknown sysmodule";
            bool same=declared=="" || (known??"").Split(" / ").Contains(declared,StringComparer.OrdinalIgnoreCase) ||
                (shared && declared.Equals("sys-audioplayer",StringComparison.OrdinalIgnoreCase));
            var description=same?modules.ModuleDescriptions.GetValueOrDefault(key):null;
            if(shared&&declared=="")description="Several tools use this ID, including sys-tune and sys-audioplayer. The folder alone cannot identify which one is installed.";
            return new(name,declared!=""||entry.Kind=="Sysmodule"?"Sysmodule":"Sysmodule folder",
                description??"Background service for the Switch. Its purpose is unknown.",
                id,declared!=""?"Named by the module’s toolbox.json on this drive.":known!=null?"Matched by folder title ID.":"Identified from its system content files.");
        }
        string? title=null;
        bool fromConsole=id.Length!=0 && installed.TryGetValue(id,out title) && !string.IsNullOrWhiteSpace(title);
        if(!fromConsole && id.Length!=0 && GameCatalog.Get(Convert.ToUInt64(id,16)) is {Length:>0} game)title=game[0];
        bool named=!string.IsNullOrWhiteSpace(title);
        var details=entry.Kind switch {
            "Cheats"=>"Cheat files for this title.",
            "RomFS" or "RomFS image"=>"Replaces game assets such as textures or audio.",
            "ExeFS"=>"Changes the executable files for this title.",
            "USB mod link" or "USB ExeFS marker"=>"Connects this title to mod files on USB.",
            "Unreadable folder"=>"The Switch could not read this folder.",
            _ when named=>"Atmosphère content folder for this game or app.",
            _=>"No matching game, app or sysmodule name was found."
        };
        return new(named?title!:id.Length!=0?"Unidentified title folder":folder,
            named&&entry.Kind=="Folder"?"Game / app folder":entry.Kind,details,id,
            fromConsole?"Matched to the Switch library.":named?"Matched to the offline game catalogue.":"");
    }
}
