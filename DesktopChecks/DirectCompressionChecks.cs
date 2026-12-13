using System.Security.Cryptography;
using Nexus.Desktop;
using Nexus.Pc;

internal static class DirectCompressionChecks
{
    public static async Task Run(string keyFile, string source)
    {
        var token = CancellationToken.None;
        var keys = Packages.OpenKeys(keyFile);
        GameFolderPackage Read(string path) => GameFolderMetadata.Read(path, keys, token);
        var original = Read(source);
        var root = Directory.CreateTempSubdirectory("nexus-direct-test-");
        var drive = root.CreateSubdirectory("usb").FullName;
        var share = root.CreateSubdirectory("share").FullName;
        var stage = new Progress<string>();
        var expected = Compression.ExpectedTitles(original.Games);
        var writer = new GameFolderWriter(drive, Read, token, singleCompressedCopy: true);
        var before = SHA256.HashData(File.ReadAllBytes(source));
        try {
            string extension = Path.GetExtension(source).ToLowerInvariant();
            string? intermediate = null;
            using (var conversion = new CompressionJob()) {
                var input = conversion.OpenDirectInput(original, keys, stage, token);
                string wanted = extension switch { ".xcz" => ".xci", ".nsz" => ".nsp", _ => extension };
                if (Path.GetExtension(input.Path) != wanted || input.Files.Any(n => n.Part.StoredSize > 0))
                    throw new Exception("The compressor was given the wrong input format.");
                if (extension != wanted) {
                    intermediate = input.Path;
                    if (intermediate == original.SourcePath || !File.Exists(intermediate))
                        throw new Exception("Missing expanded input.");
                } else if (input.Path != original.SourcePath) throw new Exception("Unexpected extra copy.");
            }
            if (intermediate != null && File.Exists(intermediate)) throw new Exception("Expanded input left behind.");
            var result = new GameFolderCopyResult();
            string? temporary = null;
            await DirectPlayCompression.CopyFamilies([original], keys, keyFile, stage, token, result, async game => {
                temporary = game.SourcePath;
                if (!game.Games.All(g => expected.TryGetValue(g.Id, out var version) && version == g.Version)
                    || game.Games.Count != expected.Count || game.FamilyId != original.FamilyId)
                    throw new Exception("Title metadata changed.");
                using var upload = DirectUploadPackage.Prepare(game, keys, token);
                if (upload.Extension != ".nsp" || upload.Content.Position != 0 ||
                    Convert.ToHexStringLower(SHA256.HashData(upload.Content)) != upload.Digest)
                    throw new Exception("Wi-Fi upload digest mismatch.");
                var exported = await DirectPlayCompression.Export(share, game, stage, token);
                var file = Directory.GetFiles(exported.Folders.Single(), "*.nsp").Single();
                if (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))) != upload.Digest)
                    throw new Exception("Share export changed.");
                try { await DirectPlayCompression.Export(share, game, stage, token); throw new Exception("Overwrote an export."); }
                catch (IOException) { }
                var first = writer.Copy([game]);
                if (first.Failures.Count != 0 || writer.Copy([game]).Reused.Count != 1)
                    throw new Exception("USB copy or retry failed.");
                File.Copy(source, Path.Combine(first.Folders.Single(), Path.GetFileName(source)));
                if (writer.Copy([game]).Failures.Count != 1)
                    throw new Exception("Mixed an original game with the compressed copy.");
                return first;
            });
            if (result.Failures.Count != 0) throw new Exception(result.Failures[0].Reason);
            if (result.Copied.Single() != original.SourcePath || temporary is null || File.Exists(temporary))
                throw new Exception("Original queue mapping or temporary cleanup failed.");
            var receipt = File.ReadAllLines(Directory.GetFiles(drive, "*.link", SearchOption.AllDirectories).Single());
            if (receipt.Length != 5 || receipt[0] != "NXDP1" || receipt[1] != original.FamilyId.ToString("X16")
                || !File.Exists(Path.Combine(drive, receipt[4].Split('\t')[1].TrimStart('/'))))
                throw new Exception("Direct Play import does not point at the USB game.");
            if (!before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))))
                throw new Exception("Source package changed.");
            Console.WriteLine("Direct Play compression passed for " + Path.GetFileName(source));
        } finally { root.Delete(true); }
    }
}
