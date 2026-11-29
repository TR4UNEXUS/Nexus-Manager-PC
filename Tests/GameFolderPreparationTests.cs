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
        }
        foreach (var name in new[]{"solid.nsz","solid-sample.xcz","blocks.nsz"})
        {
            using var source = File.OpenRead(Path.Combine(root,name));
            var prep = GameFolderPreparation.Open(name,source,keys,default) ?? throw new Exception("Expected conversion for " + name);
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
        Console.WriteLine("Verified solid NSZ, block NSZ and XCZ conversion to NSP, original members, tickets, reuse and corrupt readback detection.");
    }
}
