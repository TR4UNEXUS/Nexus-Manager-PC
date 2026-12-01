using System.Net;
using System.Text;
using System.Runtime.InteropServices;
using LibHac.Common.Keys;
using Nexus.Pc;

namespace Nexus.Desktop;

internal static class Preferences
{
    static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusManagerPC");
    public static string? Read(string name)
    {
        var path = Path.Combine(DirectoryPath, name);
        return File.Exists(path) && new FileInfo(path).Length < 8192 ? File.ReadAllText(path) : null;
    }

    public static void Write(string name, string value)
    {
        Directory.CreateDirectory(DirectoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string path = Path.Combine(DirectoryPath, name);
        string temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var file = new FileStream(temporary, new FileStreamOptions {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            {
                file.Write(Encoding.UTF8.GetBytes(value));
                file.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
    public static void Forget(string name) => File.Delete(Path.Combine(DirectoryPath, name));
}

internal sealed class RememberedKeys
{
    public static RememberedKeys Current { get; } = new();
    public string? Location => Preferences.Read("key-location");
    public KeySet Open(string path) => Packages.OpenKeys(path);
    public byte[] ReadForCompression(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > 4198400) throw new InvalidDataException("Choose a valid prod.keys file.");
        byte[] data = new byte[(int)file.Length];
        file.ReadExactly(data);
        return data;
    }
}

internal sealed record WifiTrust(string Fingerprint, string Token, IPAddress Address)
{
    public static WifiTrust? Load()
    {
        var parts = Preferences.Read("switch-pairing")?.Split('\n');
        return parts is [var id,var token,var ip] && PairedSwitch.Hex(id,64) && PairedSwitch.Hex(token,64)
            && IPAddress.TryParse(ip,out var address) ? new(id,token,address) : null;
    }
    public void Save() => Preferences.Write("switch-pairing", string.Join("\n",Fingerprint,Token,Address));
}

internal sealed record Volume(string Root, string Format, long Capacity, uint Device)
{
    [StructLayout(LayoutKind.Explicit, Size = 512)]
    struct FileStatus { [FieldOffset(0)] internal uint Device; }
    [DllImport("libc", EntryPoint="stat", SetLastError=true)]
    static extern int Stat(string path, out FileStatus status);
    [DllImport("libc", EntryPoint="stat$INODE64", SetLastError=true)]
    static extern int DarwinIntelStat(string path, out FileStatus status);

    static uint DeviceOf(string path)
    {
        FileStatus value;
        int result = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? DarwinIntelStat(path,out value) : Stat(path,out value);
        if (result != 0) throw new IOException("The selected volume is unavailable.");
        return value.Device;
    }

    public static Volume Select(string path)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var drive = DriveInfo.GetDrives().FirstOrDefault(d => Path.TrimEndingDirectorySeparator(d.Name) == root);
        if (root == "/" || drive == null || !drive.IsReady || Directory.ResolveLinkTarget(root,false) != null)
            throw new IOException("Choose the mounted USB drive or SD card itself.");
        string format = drive.DriveFormat.ToLowerInvariant();
        if (format is not ("exfat" or "msdos" or "msdosfs" or "fat" or "fat32" or "vfat" or "fuseblk"))
            throw new IOException("Choose a FAT32 or exFAT Switch volume.");
        // fuseblk covers several filesystems. Require Linux to identify the actual filesystem.
        if (format == "fuseblk") {
            var start = new System.Diagnostics.ProcessStartInfo("findmnt") { RedirectStandardOutput=true, UseShellExecute=false };
            foreach (var arg in new[]{"-n","-o","FSTYPE","--evaluate","--mountpoint",root}) start.ArgumentList.Add(arg);
            using var proc = System.Diagnostics.Process.Start(start) ?? throw new IOException("Could not identify this volume.");
            var type = proc.StandardOutput.ReadToEnd().Trim(); proc.WaitForExit();
            if (proc.ExitCode != 0 || type != "exfat") throw new IOException("Use a volume mounted with the system exFAT or FAT driver.");
        }
        return new(root,format,drive.TotalSize,DeviceOf(root));
    }

    public void Check()
    {
        if (DeviceOf(Root) != Device) throw new InstallDestinationException("The selected drive was removed or replaced. Select it again.");
    }
}

