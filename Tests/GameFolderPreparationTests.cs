using LibHac.Common.Keys;
using Nexus.Pc;

internal static class GameFolderPreparationTests
{
    public static void Run(string root, List<(string name, byte[] data)> original, KeySet keys,
        Func<List<(string name, byte[] data)>,byte[]> cartridge)
    {
        void Check(bool ok) { if (!ok) throw new Exception("Game folder preparation regression"); }
        var solid = Path.Combine(root, "solid.nsz");
        using (var package = File.OpenRead(solid))
        {
            var secure = Packages.Directory(package).Select(part => {
                package.Position = part.Offset;
                var bytes = new byte[checked((int)part.Size)];
                package.ReadExactly(bytes);
                return (part.Name,bytes);
            }).ToList();
            File.WriteAllBytes(Path.Combine(root,"solid-sample.xcz"),cartridge(secure));
            var renamed=secure.Select(p=>(p.Name.Contains(".cnmt.")?new string('a',32)+p.Name[32..]:p.Name,p.bytes)).ToList();
            string editedPath=Path.Combine(root,"edited-metadata.nsz");
            File.WriteAllBytes(editedPath,FormatTests.Container(false,renamed));
            using var edited=File.OpenRead(editedPath);using var prepared=new MemoryStream();
            Check(GameFolderMetadata.Read(editedPath,keys,default).Games.Count>0);
            var converter=GameFolderPreparation.Open(editedPath,edited,keys,default)!;
            converter.Write(edited,prepared,default,_=>{});Check(converter.Matches(edited,prepared,default));
            var meta=Packages.Directory(prepared).Single(entry=>entry.Name.EndsWith(".cnmt.nca"));
            prepared.Position=meta.Offset;int first=prepared.ReadByte();prepared.Position=meta.Offset;prepared.WriteByte((byte)(first^1));
            Check(!converter.Matches(edited,prepared,default));
            // Some cartridge secure partitions use only content IDs, even for metadata.
            var xcz=cartridge(secure.Select(p=>(p.Name.Replace(".cnmt.","."),p.bytes)).ToList());
            // NSZ's rebuilt HFS0 remains at 0xf000 even with a copied HEAD.
            BitConverter.GetBytes(0x17000L).CopyTo(xcz,0x130);
            BitConverter.GetBytes(16L).CopyTo(xcz,0x138);
            CheckCartridgeFolder(root,"plain-meta.xcz",xcz,keys,original);
        }
        CheckCartridgeFolder(root,"plain-meta.xci",cartridge(original.Select(p=>(p.name.Replace(".cnmt.","."),p.data)).ToList()),keys,original);
        foreach (var name in new[]{"solid.nsz","solid-sample.xcz","blocks.nsz"})
        {
            using var source = File.OpenRead(Path.Combine(root,name));
            var prep = GameFolderPreparation.Open(name,source,keys,default,cartridgeOutput:false) ?? throw new Exception("Expected conversion for " + name);
            using var output = new MemoryStream();
            long written = 0;
            prep.Write(source,output,default,bytes => { Check(bytes >= written); written = bytes; });
            Check(written == prep.Length && written == output.Length);
            prep.VerifyWritten(output,default);
            Check(prep.Matches(source,output,default));
            using var reordered=new MemoryStream(FormatTests.Container(false,original.AsEnumerable().Reverse().ToList()));
            Check(prep.Matches(source,reordered,default));
            var parts = Packages.Directory(output);
            foreach (var member in original)
            {
                var part = parts.Single(p => p.Name == member.name);
                Check(output.ToArray().AsSpan((int)part.Offset,(int)part.Size).SequenceEqual(member.data));
            }
            output.Position = output.Length-1;
            int last = output.ReadByte();
            output.Position--;
            output.WriteByte((byte)(last ^ 1));
            Check(!prep.Matches(source,output,default));
            try { prep.VerifyWritten(output,default); throw new Exception("Corrupt USB readback accepted"); }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("Verified XCZ to XCI, solid and block NSZ to NSP, original members, tickets, reuse and corrupt readback detection.");
    }

    static void CheckCartridgeFolder(string root,string name,byte[] image,KeySet keys,List<(string name,byte[] data)> expected)
    {
        string source=Path.Combine(root,name);
        File.WriteAllBytes(source,image);
        string drive=Directory.CreateDirectory(Path.Combine(root,name+"-direct")).FullName;
        GameFolderPackage Read(string file)=>GameFolderMetadata.Read(file,keys,default);
        var writer=new GameFolderWriter(drive,Read,default,prepare:(p,s,t)=>GameFolderPreparation.Open(p,s,keys,t));
        var game=Read(source);
        var result=writer.Copy([game]);
        if(result.Failures.Count!=0)throw new Exception(string.Join("; ",result.Failures.Select(f=>f.Reason)));
        var output=Directory.GetFiles(result.Folders.Single()).Single();
        if(Path.GetExtension(name)==".xci"){
            if(Path.GetExtension(output)!=".xci" || !File.ReadAllBytes(output).SequenceEqual(image))
                throw new Exception("Direct Play changed the original XCI.");
        }else{
            if(Path.GetExtension(output)!=".xci")throw new Exception("XCZ did not produce an XCI.");
            using var nsp=File.OpenRead(output);
            var entries=Packages.PackageDirectory(output,nsp);
            foreach(var member in expected){
                var part=entries.Single(p=>p.Name==member.name);
                nsp.Position=part.Offset;var bytes=new byte[checked((int)part.Size)];nsp.ReadExactly(bytes);
                if(!bytes.SequenceEqual(member.data))throw new Exception("Converted NSP differs from source member.");
            }
        }
        if(!Read(output).Games.SequenceEqual(game.Games) || !File.ReadAllBytes(source).SequenceEqual(image) ||
           writer.Copy([game]).Reused.Count!=1)
            throw new Exception("Direct Play failed to recognize or reuse the cartridge.");
    }
}
