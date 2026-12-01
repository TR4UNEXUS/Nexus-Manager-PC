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
            // Some XCZ writers round only the outer secure partition length.
            // Its final bytes are physical game data, followed by unwritten alignment.
            long secureSize=BitConverter.ToInt64(xcz,0xf000+24);
            long padded=(secureSize+511)&~511L;
            Check(padded>secureSize);
            BitConverter.GetBytes(padded).CopyTo(xcz,0xf000+24);
            CheckCartridgeFolder(root,"trimmed.xcz",xcz,keys,original);
            using(var intact=new MemoryStream(xcz))Check(Packages.PackageDirectory("trimmed.xcz",intact).Count==original.Count);
            using(var truncated=new MemoryStream(xcz[..^1])){
                try{Packages.PackageDirectory("truncated.xcz",truncated);throw new Exception("Missing game data was accepted.");}
                catch(InvalidDataException){}
            }
            var prefixed=new byte[0x1000+xcz.Length];xcz.CopyTo(prefixed,0x1000);
            CheckCartridgeFolder(root,"prefixed-trimmed.xcz",prefixed,keys,original);

            // The NSZ writer rounds an already aligned partition up by a full sector.
            const string extra = "control.xml";
            var alignedMembers = secure.Append((extra, Array.Empty<byte>())).ToList();
            int end = FormatTests.Container(true, alignedMembers).Length;
            var trailer = new byte[512 - end % 512];
            alignedMembers[^1] = (extra, trailer);
            var aligned = cartridge(alignedMembers);
            long physical = BitConverter.ToInt64(aligned, 0xf000 + 24);
            Check(physical % 512 == 0);
            BitConverter.GetBytes(physical + 512).CopyTo(aligned, 0xf000 + 24);
            string alignedName = "full-sector.xcz";
            CheckCartridgeFolder(root, alignedName, aligned, keys, original.Append((extra, trailer)).ToList());
            var installed = Packages.Inspect(Path.Combine(root, alignedName), keys, default);
            var drive = Directory.CreateDirectory(Path.Combine(root, "full-sector-install")).FullName;
            Installer.Write(drive, [installed], new Watch(), default);
            foreach (var content in installed.Files) {
                var expected = original.Single(f => f.name.StartsWith(content.Id, StringComparison.Ordinal)).data;
                Check(File.ReadAllBytes(Path.Combine(drive, Installer.RelativeContentPath(content.Id))).SequenceEqual(expected));
            }
            foreach (var sample in new[] { ("strict.xci", aligned), ("missing-member-byte.xcz", aligned[..^1]) }) {
                using var input = new MemoryStream(sample.Item2);
                try { Packages.PackageDirectory(sample.Item1, input); throw new Exception("Invalid cartridge accepted."); }
                catch (InvalidDataException) { }
            }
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
