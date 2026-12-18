using System.Security.Cryptography;
using System.Text.Json;

namespace Hats.Core;

internal static class NexusUpgrade
{
    // Some HOME services are started on demand and do not have boot2 flags.
    public static bool PackService(string id) => id is "0100000000001000" or "4200000000484d59"
        or "420000004e585250" or "0000000000534c56" or "00ff0000a53bb665"
        or "00ff0000b378d640" or "420000000007e51a" or "420000000007e51b";

    public static bool KeepExisting(string path) =>
        Paths.Under(path, "atmosphere/hosts") || path == "atmosphere/config/override_config.ini" ||
        (path.StartsWith("config/", StringComparison.Ordinal) && path.EndsWith(".ini", StringComparison.Ordinal)
            && !Paths.Under(path, "config/ultrahand/themes") && !path.EndsWith("/readme.ini", StringComparison.Ordinal));

    public static void CheckRequired(JsonElement identity, string source, HashSet<string> scheduled)
    {
        if (!identity.TryGetProperty("version", out var version) || version.GetString() is not string name ||
            (name != "NX5" && !name.StartsWith("NX5.", StringComparison.Ordinal))) return;
        void Need(string file)
        {
            if (!scheduled.Contains(file) || (!file.EndsWith(".flag",StringComparison.OrdinalIgnoreCase) &&
                new FileInfo(Paths.Checked(source, file)).Length == 0))
                throw new InvalidDataException($"The update needs {file}. Check your exclusions or download the complete pack again.");
        }
        foreach (var file in new[] { "bootloader/hekate_ipl.ini", "atmosphere/stratosphere.romfs",
            "atmosphere/config/system_settings.ini", "atmosphere/kips/nexus-loader.kip", "manifest.json",
            "switch/.overlays/ovlmenu.ovl",
            "atmosphere/contents/420000000007E51B/exefs.nsp" }) Need(file);
        void Module(string id) { Need($"atmosphere/contents/{id}/exefs.nsp"); Need($"atmosphere/contents/{id}/flags/boot2.flag"); }
        foreach (var id in new[] { "420000004E585250", "420000000007E51A", "420000000000000B" }) Module(id);
        var fields = identity.GetProperty("components");
        if (fields.TryGetProperty("nx_fancontrol", out _)) {
            Module("00FF0000B378D640");
            Need("switch/.overlays/NX-FanControl.ovl");
        }
        if (fields.TryGetProperty("horizon_oc", out _)) { Module("00FF0000636C6BFF"); Need("atmosphere/kips/hoc.kip"); Need("atmosphere/exosphere.bin"); }
        if (fields.TryGetProperty("xenosphere", out _))
            foreach (var file in new[] { "package3", "nexus-loader.kip", "hoc.kip" }) Need("bootloader/nexus-standard/" + file);
        if (fields.TryGetProperty("cardsnx", out _))
            foreach (var id in new[] { "0100000000001000", "4200000000484D59" }) Need($"atmosphere/contents/{id}/exefs.nsp");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Paths.Checked(source, "manifest.json")));
        foreach (var component in manifest.RootElement.GetProperty("components").EnumerateObject())
            foreach (var item in component.Value.GetProperty("files").EnumerateArray())
            {
                var file = item.GetString() ?? throw new InvalidDataException("Invalid component path.");
                Paths.ValidateRelative(file);
                if (file.EndsWith(".nsp", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".ovl", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith(".flag", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".elf", StringComparison.OrdinalIgnoreCase)) Need(file);
            }
    }

    public static IEnumerable<string> Retired(string source, string sd, HashSet<string> keep)
    {
        if (!File.Exists(Paths.Checked(sd,"atmosphere/nexus-pack.json"))) yield break;
        var eligible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, _, versions) in RetiredFiles.Known)
        {
            if (keep.Any(p => Paths.Under(file,p) || Paths.Under(p,file)) ||
                Paths.Exists(Paths.Checked(source,file))) continue;
            string path = Paths.Checked(sd,file);
            if (!File.Exists(path)) continue;
            using var stream = File.OpenRead(path);
            if (!versions.Any(v => v.Size == stream.Length)) continue;
            string digest = Convert.ToHexString(SHA256.HashData(stream));
            if (versions.Any(v => v.Digest == digest)) eligible.Add(file);
        }
        foreach (var (file, anchor, _) in RetiredFiles.Known)
            if (eligible.Contains(file) && (anchor == null || eligible.Contains(anchor))) yield return file;
    }

    // Run only after all incoming files have copied. A changed file is never retired.
    public static void Retire(string sd, string backup, string relative, Action<string>? log)
    {
        var path = Paths.Checked(sd, relative);
        var saved = Paths.Checked(backup, relative);
        using (var current = File.OpenRead(path))
        using (var old = File.OpenRead(saved))
        {
            var digest = Convert.ToHexString(SHA256.HashData(current));
            if (digest != Convert.ToHexString(SHA256.HashData(old)) ||
                !RetiredFiles.Known.Any(entry => entry.File == relative && entry.Versions.Any(v => v.Digest == digest)))
                throw new IOException($"File changed during the update. Kept {relative}.");
        }
        log?.Invoke($"Moving old HATS file to the backup: {relative}");
        VerifiedFiles.RemoveFile(sd, relative);
    }
}
