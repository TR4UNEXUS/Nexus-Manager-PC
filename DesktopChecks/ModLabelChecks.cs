using Nexus.Desktop;
using Nexus.Pc;

internal static class ModLabelChecks
{
    public static void Run()
    {
        var games=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){["05004e584d470000"]="Nexus Manager"};
        ModLabel Read(string folder,string kind="Folder",string title=""){
            var entry=ModFolders.Parse($"NXMOD1\nS\tSD\tok\nS\tUSB\toffline\nE\tSD\t{kind}\t200\t{title}\t-\t{ModFolders.Root}{folder}\n").Entries.Single();
            if(entry.CanRemove)throw new Exception("A module folder was marked removable.");
            return ModLabel.Identify(entry,games);
        }
        foreach(var (id,name) in Hats.Core.Catalog.Current.Modules){
            var label=Read(id.ToUpperInvariant());
            if(label.TitleId!=id.ToUpperInvariant()||label.Kind!="Sysmodule folder"||
               !Hats.Core.Catalog.Current.ModuleDescriptions.ContainsKey(id)||
               (id!="4200000000000000" && label.Name!=name))throw new Exception("Missing sysmodule label: "+id);
        }
        if(Read("4200000000000000").Name!="Shared sysmodule ID" ||
           Read("00FF0000B378D640","Sysmodule: SysFanContol") is not {Name:"SysFanControl",Description:"Controls the Switch cooling fan."} ||
           Read("00FF0000636C6BFF","Sysmodule: hoc-clk").Name!="hoc-clk" ||
           Read("4200000000000000","Sysmodule: sys-tune").Name!="sys-tune" ||
           Read("4200000000000000","Sysmodule: Different service").Description.Contains("music") ||
           Read("420000000000BBBB","Sysmodule: Example service").Name!="Example service" ||
           Read("420000000000BBBB","Sysmodule").Name!="Unknown sysmodule" ||
           Read("420000000000BBBB").Name!="Unidentified title folder" ||
           Read("01005970258FE000").Name!="Bluey's Happy Snaps" ||
           Read("0100BEE017FC0000").Name!="Just Dance©" ||
           Read("05004e584d470000","Folder","05004e584d470000").Name!="Nexus Manager" ||
           Read("01005970258FE000/cheats","Cheats","01005970258fe000").Kind!="Cheats" ||
           Read("Other").Name!="Other")throw new Exception("Incorrect identification in Mods.");
        Console.WriteLine("Verified module descriptions, shared IDs, on-drive names, unknown entries and game names.");
    }
}
