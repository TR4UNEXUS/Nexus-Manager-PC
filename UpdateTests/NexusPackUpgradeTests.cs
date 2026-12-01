using System.IO.Compression;
using System.Security.Cryptography;
using Hats.Core;

internal static class NexusPackUpgradeTests
{
    internal static void Run(string? archive = null)
    {
        var temp = Directory.CreateTempSubdirectory("nexus-upgrade-");
        try
        {
            string Sub(string path) => Path.Combine(temp.FullName, path);
            var extracted = Sub("extracted");
            var sd = Directory.CreateDirectory(Sub("card")).FullName;
            if (archive != null) ArchiveService.Extract(archive, extracted);
            else
            {
                Write(extracted, "atmosphere/package3", "new core");
                Write(extracted, "atmosphere/nexus-pack.json", "{\"product\":\"Nexus HATS\"}");
                Write(extracted, "bootloader/hekate_ipl.ini", "new boot entries");
                Write(extracted, "switch/NewUtility/NewUtility.nro", "new executable");
                Write(extracted, "switch/NewUtility/theme/file.bin", "new resource");
            }
            var pack = InstallPolicy.FindPack(extracted);
            var files = Directory.GetFiles(pack, "*", SearchOption.AllDirectories)
                .Select(f => Paths.Relative(pack, f)).ToArray();
            // Make every pack member an upgrade, including newly introduced utility names.
            foreach (var path in files) Write(sd, path, "old");
            string[] userFiles = ["atmosphere/usb_content/title_map.bin", "atmosphere/usb_content/nested/custom.bin",
                "atmosphere/usb_badges/badge.bin", "atmosphere/usb_content-repair.pending",
                "atmosphere/usb_content-recovery-1234/before/map.bin"];
            foreach (var path in userFiles) { Write(sd, path, "console data"); Write(pack, path, "foreign map"); }
            Write(sd, "switch/MyPort/save.dat", "saved game");
            var policy = NexusProtection.BundledSnapshot().PreservePaths;
            var handles = userFiles.Select(path => File.Open(Path.Combine(sd, path), FileMode.Open, FileAccess.Read, FileShare.None)).ToArray();
            try
            {
                new Installer().Install(pack, sd, Sub("backup"), policy);
                foreach (var file in files)
                {
                    using var a = File.OpenRead(Path.Combine(pack, file));
                    using var b = File.OpenRead(Path.Combine(sd, file));
                    if (!SHA256.HashData(a).SequenceEqual(SHA256.HashData(b)))
                        throw new Exception("Partial Nexus upgrade: " + file);
                }
                if (archive == null)
                {
                    bool blocked = false;
                    try { new Installer().Install(pack, sd, Sub("blocked"), ["bootloader"]); }
                    catch (InvalidDataException) { blocked = true; }
                    if (!blocked || Directory.Exists(Sub("blocked"))) throw new Exception("Boot file exclusion was missed.");
                    var installer = new Installer { CopyFile = (from, to) => { VerifiedFiles.Copy(from, to); throw new IOException("simulated failure"); } };
                    try { installer.Install(pack, sd, Sub("rollback"), policy); throw new Exception("Missing write failure"); }
                    catch (IOException e) when (e.Message.Contains("previous files were restored")) { }
                }
            }
            finally { foreach (var handle in handles) handle.Dispose(); }
            foreach (var path in userFiles)
                if (File.ReadAllText(Path.Combine(sd, path)) != "console data" || File.Exists(Path.Combine(Sub("backup"), path)))
                    throw new Exception("Touched protected USB library: " + path);
            if (File.ReadAllText(Path.Combine(sd, "switch/MyPort/save.dat")) != "saved game") throw new Exception("Unrelated port changed.");
            Console.WriteLine($"Verified {files.Length} pack files and protected USB library: {Path.GetFileName(archive) ?? "upgrade fixture"}");
        }
        finally { temp.Delete(true); }
    }

    static void Write(string root, string relative, string data)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, data);
    }
}
