using LibHac.Common.Keys;
using Nexus.Pc;

internal static class GameFolderMetadataTests
{
    static List<(string name,byte[] data)> Entries(string path)
    {
        using var input=File.OpenRead(path);
        return Packages.Directory(input).Select(part=>{
            input.Position=part.Offset;
            var bytes=new byte[checked((int)part.Size)];
            input.ReadExactly(bytes);
            return (part.Name,bytes);
        }).ToList();
    }

    static void Require(bool ok,string message)
    {
        if(!ok)throw new Exception(message);
    }

    static void Rejected(Action inspect,string reason)
    {
        try{inspect();}catch(InvalidDataException e) when(e.Message.Contains(reason,StringComparison.OrdinalIgnoreCase)){return;}
        throw new Exception("Game folder metadata accepted invalid input: "+reason);
    }

    public static void CopyEditedFixture(string scratch,string fixture,string drive)
    {
        var keys=Packages.OpenKeys(Path.Combine(Path.GetDirectoryName(fixture)!,"fixture.keys"));
        var entries=Entries(fixture);
        entries.RemoveAll(e=>e.name.EndsWith(".cert"));
        entries.First(e=>e.name.EndsWith(".cnmt.nca")).data[0]^=0x77;
        entries.First(e=>e.name.EndsWith(".nca") && !e.name.EndsWith(".cnmt.nca")).data[^1]^=0x55;
        var source=Path.Combine(scratch,"Pokémon™ @ Home® Café.nsp");
        File.WriteAllBytes(source,FormatTests.Container(false,entries));
        GameFolderPackage Read(string path)=>GameFolderMetadata.Read(path,keys,default);
        var result=new GameFolderWriter(drive,Read,default).Copy([Read(source)]);
        Require(result.Copied.Count==1 && result.Failures.Count==0,"Edited NSP copy");
        var target=Directory.GetFiles(result.Folders.Single(),"*.nsp").Single();
        Require(File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(target)),"Copied edited NSP changed");
        Console.WriteLine("Edited synthetic NSP copied with its import request.");
    }

    public static void Run(string root,string fixture,KeySet keys)
    {
        var expected=Packages.Inspect(fixture,keys,default).Games;
        var family=expected.Select(g=>g.FamilyId).Distinct().Single();
        void Matches(string path)
        {
            var info=GameFolderMetadata.Read(path,keys,default);
            Require(info.FamilyId==family && expected.SequenceEqual(info.Games),"Wrong package family or versions");
            Require(info.SourceLength==new FileInfo(path).Length && info.LastWriteUtc==File.GetLastWriteTimeUtc(path),"Source identity stamp");
        }
        Matches(fixture);
        Matches(Path.Combine(root,"cart.xci"));
        var nsz=Path.Combine(root,"solid.nsz");
        if(File.Exists(nsz)){
            Matches(nsz);
            Matches(Path.Combine(root,"blocks.nsz"));
            var compressed=Entries(nsz);
            var secure=FormatTests.Container(true,compressed);
            var cart=FormatTests.Container(true,[("secure",secure)]);
            var image=new byte[0xf000+cart.Length];
            cart.CopyTo(image,0xf000);
            var xcz=Path.Combine(root,"metadata-solid.xcz");
            File.WriteAllBytes(xcz,image);
            Matches(xcz);

            // Inspection can name/group this package without reading or expanding its program body.
            // This deliberately broken payload would fail any attempt to actually decode it.
            var compressedProgram=compressed.First(p=>p.name.EndsWith(".ncz")&&!p.name.EndsWith(".cnmt.ncz"));
            compressedProgram.data.AsSpan(0x4000).Fill(0x55);
            var metadataOnly=Path.Combine(root,"metadata-only.nsz");
            File.WriteAllBytes(metadataOnly,FormatTests.Container(false,compressed));
            Matches(metadataOnly);
        }
        var input=Entries(fixture);
        var meta=input.FindIndex(p=>p.name.EndsWith(".cnmt.nca"));
        var original=input[meta];
        string wrong=(original.name[0]=='0'?'1':'0')+original.name[1..];
        input[meta]=(wrong,original.data);
        var renamed=Path.Combine(root,"wrong-meta-id.nsp");
        File.WriteAllBytes(renamed,FormatTests.Container(false,input));
        Matches(renamed); // The parsed manifest identifies the game in Direct Play.
        input[meta]=("invalid.cnmt.nca",original.data);
        File.WriteAllBytes(renamed,FormatTests.Container(false,input));
        Rejected(()=>GameFolderMetadata.Read(renamed,keys,default),"NCA ID");

        var other=Path.Combine(Path.GetDirectoryName(fixture)!,"shared.nsp");
        if(File.Exists(other)){
            input[meta]=original;
            var joined=input.Concat(Entries(other)).DistinctBy(p=>p.name).ToList();
            var mixed=Path.Combine(root,"two-families.nsp");
            File.WriteAllBytes(mixed,FormatTests.Container(false,joined));
            Rejected(()=>GameFolderMetadata.Read(mixed,keys,default),"more than one game");
        }
        var extras=Path.Combine(Path.GetDirectoryName(fixture)!,"extras.nsp");
        if(File.Exists(extras)){
            var addOns=GameFolderMetadata.Read(extras,keys,default);
            Require(addOns.FamilyId==family && addOns.Games.Any(g=>g.Kind=="Update") &&
                addOns.Games.Count(g=>g.Kind=="DLC")==2 && addOns.Title==null,"Add-on family metadata without a base or control");
        }
        Rejected(()=>GameFolderMetadata.Read(Path.ChangeExtension(fixture,".nsx"),keys,default),"NSX");
        try{GameFolderMetadata.Read(fixture,keys,new CancellationToken(true));}
        catch(OperationCanceledException){return;}
        throw new Exception("Game folder identification ignored cancellation");
    }
}
