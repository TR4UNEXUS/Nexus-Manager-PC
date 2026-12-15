using Nexus.Pc;

static class DirectFolderRowsTests
{
    public static void Run(string root)
    {
        const ulong title=0x01009B500007C000;
        var dir=Directory.CreateDirectory(Path.Combine(root,"rows","Games","Example")).FullName;
        string source=Path.Combine(dir,"base.nsp");
        File.WriteAllBytes(source,[1,2,3]);
        var game=new Game(title,0,"Base game"){FamilyId=title};
        var writer=new GameFolderWriter(Path.Combine(root,"rows"),p=>new(p,title,"Example",[game]),default);
        var folder=writer.ReadLibrary().Single();
        var meta=new Member("meta",new(game,title,0x80,[new Reference("payload",10,[],1)]));
        var registered=new Family(title,"Example",[meta],10,true);
        Inventory Display(Family copy,string? manifest,string? payload)
        {
            var inv=new Inventory([copy],0,[]){DeletionBlocker="other metadata needs checking"};
            if(manifest!=null)inv.LinkedPackages.Add("meta",manifest);
            if(payload!=null)inv.LinkedPackages.Add("payload",payload);
            inv.IncludeGameFolders([folder]);
            if(inv.DeletionWarning==null)throw new Exception("Lost deletion guard");
            return inv;
        }
        if(Display(registered,source,source).Games.Single()!=folder)throw new Exception("Duplicate Direct Play row");
        var update=registered with {Members=[meta with {Metadata=meta.Metadata with {Game=game with {Version=1}}}]};
        if(Display(registered,null,null).Games.Count!=2 ||
           Display(registered,source,null).Games.Count!=2 ||
           Display(registered,source,source+".other").Games.Count!=2 ||
           Display(registered with {Complete=false},source,source).Games.Count!=2 ||
           Display(update,source,source).Games.Count!=2)
            throw new Exception("Hidden physical, mixed, damaged or different version");
        Console.WriteLine("Direct Play library deduplication and independent copy checks passed.");
    }
}
