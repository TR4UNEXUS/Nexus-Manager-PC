namespace Nexus.IO;

internal static class VolumeSpace
{
    public static DriveInfo ForPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return new DriveInfo(Path.GetPathRoot(full)!);
        return DriveInfo.GetDrives()
            .Where(d => full == d.Name || full.StartsWith(Path.TrimEndingDirectorySeparator(d.Name).TrimEnd('/') + "/", StringComparison.Ordinal))
            .MaxBy(d => d.Name.Length) ?? throw new IOException("The selected volume is unavailable.");
    }

    public static bool IsFat32(DriveInfo volume) => volume.DriveFormat.ToLowerInvariant() is "fat" or "fat32" or "vfat" or "msdos" or "msdosfs";
}
