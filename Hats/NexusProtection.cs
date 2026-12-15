using System.Security.Cryptography;
using System.Text;

namespace Hats.Core;

public static class NexusProtection
{
    public static readonly string[] MandatoryPaths = [
        "Nintendo", "emuMMC", "sdbackup", "config/nx-fancontrol", "atmosphere/config/usb_slot_preferences.bin", "saltysd/exceptions.txt", "saltysd/plugins", "backup", "backups", "atmosphere/usb_content", "atmosphere/usb_badges",
        "atmosphere/usb_content-repair.pending", "config/nexusmanager", "config/nexus-manager",
        "atmosphere/automatic_backups", "atmosphere/crash_reports", "atmosphere/erpt_reports",
        "atmosphere/fatal_reports", "atmosphere/dumps", "atmosphere/logs",
        "config/sys-ftpd", "config/sys-ftpd-light", "config/sys-ftpd-10k", "config/ftpsrv",
        "switch/ftpsrv/config.ini", "switch/ftpd/config.ini",
        "switch/nexusmanager/nexus.log", "switch/nexusmanager/startup-debug", "switch/nexusmanager/problem-reports",
        "switch/nexusmanager/recovery-reports", "switch/nexusmanager/updates"
    ];

    internal static bool IsConsoleKeyOrTicket(string path) =>
        path.EndsWith(".keys", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tik", StringComparison.OrdinalIgnoreCase);

    internal static bool IsCardData(string path) =>
        IsConsoleKeyOrTicket(path) || IsUsbLibraryData(path) || MandatoryPaths.Any(root => Paths.Under(path, root));
    // Repair/recovery snapshots are siblings of the live index directory. These
    // namespaces belong to the current card, including incomplete transactions.
    public static bool IsUsbLibraryData(string path)
    {
        var key = Paths.Key(path);
        return Paths.Under(key, "atmosphere/usb_content") || Paths.Under(key, "atmosphere/usb_badges") ||
            Paths.Under(key, "atmosphere/usb_content-repair.pending") ||
            key.StartsWith("atmosphere/usb_content-repair-", StringComparison.Ordinal) ||
            key.StartsWith("atmosphere/usb_content-recovery-", StringComparison.Ordinal);
    }
    public static ExclusionSnapshot BundledSnapshot()
    {
        using var stream = typeof(NexusProtection).Assembly.GetManifestResourceStream("Hats.Core.hats-exclusions.json")
            ?? throw new IOException("The included Nexus protection list is missing. Reinstall the desktop app.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        var json = reader.ReadToEnd();
        var paths = ExclusionService.Parse(json).Concat(MandatoryPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        return new(ReleaseService.Repository, ExclusionService.FileName, "bundled:" + digest, digest, DateTime.UtcNow, paths, json);
    }
    public static bool IsPackAsset(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.StartsWith("nexus-", StringComparison.Ordinal) &&
            !lower.StartsWith("nexus-hats-desktop") && !lower.StartsWith("nexus-hats-installer") &&
            !lower.StartsWith("nexus-usb-formatter") && !lower.StartsWith("nexus-manager") &&
            !lower.StartsWith("source.") && !lower.Contains("-source.") && !lower.Contains("-source-") &&
            !lower.EndsWith(".symbols.zip");
    }
}
