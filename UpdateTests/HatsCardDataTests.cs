using System.IO.Compression;
using Hats.Core;

internal static class HatsCardDataTests
{
    internal static void Run()
    {
        string[] privatePaths = [
            "switch/PROD.KEYS", "switch/title.keys", "tickets/example.tik",
            "config/sys-ftpd-10k/config.ini", "config/nexusmanager/config.ini",
            "atmosphere/fatal_reports/dumps/example.bin", "atmosphere/automatic_backups/example.bin",
            "atmosphere/usb_content/index", "switch/nexusmanager/recovery-reports/example.txt"
        ];
        var root = Directory.CreateTempSubdirectory("nexus-card-data-");
        try
        {
            foreach (var prefix in new[] { "", "Full pack/" })
            {
                string name = prefix.Length == 0 ? "flat" : "wrapped";
                var file = Path.Combine(root.FullName, name + ".zip");
                using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
                {
                    foreach (var path in privatePaths.Concat(["atmosphere/package3", "switch/nexusmanager/NexusManager.nro", "bootloader/hekate_ipl.ini"]))
                    {
                        using var writer = new StreamWriter(zip.CreateEntry(prefix + path).Open());
                        writer.Write("synthetic fixture");
                    }
                    using var manifest = new StreamWriter(zip.CreateEntry(prefix + "atmosphere/nexus-pack.json").Open());
                    manifest.Write("{\"product\":\"Nexus HATS\"}");
                }
                var extracted = Path.Combine(root.FullName, name);
                ArchiveService.Extract(file, extracted);
                var source = InstallPolicy.FindPack(extracted);
                if (!File.Exists(Path.Combine(source, "switch/nexusmanager/NexusManager.nro")))
                    throw new Exception("The Manager application was excluded with its runtime data.");
                foreach (var path in privatePaths)
                {
                    if (File.Exists(Path.Combine(source, path)))
                        throw new Exception("Private data was extracted: " + path);
                    // Also cover the planner when presented with an already-extracted pack.
                    var input = Path.Combine(source, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(input)!);
                    File.WriteAllText(input, "synthetic fixture");
                }
                var sd = Directory.CreateDirectory(Path.Combine(root.FullName, name + "-card"));
                var plan = InstallPolicy.Plan(source, sd.FullName);
                if (privatePaths.Any(path => plan.Copy.Contains(path, StringComparer.OrdinalIgnoreCase)))
                    throw new Exception("Private data would be written to the card.");
            }
        }
        finally { root.Delete(recursive: true); }
        Console.WriteLine("Passed flat and wrapped HATS archive protection tests.");
    }
}
