namespace Nexus.Desktop;

internal static class RecentLocalPack
{
    static readonly string Setting = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NexusManagerPC", "hats-last-local-zip.txt");

    public static string? Read()
    {
        try {
            if (!File.Exists(Setting) || new FileInfo(Setting).Length > 131072) return null;
            var path = File.ReadAllText(Setting).TrimEnd('\r','\n');
            return Path.IsPathFullyQualified(path) && Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase) ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public static void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Setting)!);
        var temporary = Setting + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(temporary, path);
            File.Move(temporary, Setting, true);
        }
        finally { File.Delete(temporary); }
    }
}
